package space.deytt.connect

import android.app.Activity
import android.graphics.Bitmap
import android.graphics.Color
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.LayerDrawable
import android.text.TextUtils
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.view.animation.DecelerateInterpolator
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.Space
import android.widget.TextView
import androidx.core.view.ViewCompat
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import space.deytt.connect.AppLanguage.uiCopy

internal class InterfaceStyleOverlay(
    private val host: Activity,
    private val globe: RouteGlobeView,
    private val previewData: HomePreviewData,
    private val onApply: (InterfaceStyle, Boolean) -> Unit,
    private val onRestoreGlobe: () -> Unit,
    private val onDismiss: () -> Unit,
) : FrameLayout(host) {

    internal data class HomePreviewData(
        val flag: String,
        val title: String,
        val subtitle: String,
        val phase: VpnPhase,
        val actionText: String,
        val pingText: String,
        val speedText: String,
        val avatar: Bitmap?,
    )

    private data class StyleCardViews(
        val root: LinearLayout,
        val title: TextView,
        val subtitle: TextView,
        val badge: View,
    )

    private val isEn = AppLanguage.current(host) == AppLanguage.EN
    private var previewStyle: InterfaceStyle = DeyttUi.style
    private var previewDark: Boolean = if (previewStyle == InterfaceStyle.MATERIAL) DeyttUi.materialDark else true
    private var dismissed = false
    private val originalLightBars = DeyttUi.materialLight

    private val density = resources.displayMetrics.density
    private val screenW = resources.displayMetrics.widthPixels.coerceAtLeast(1)
    private val screenH = resources.displayMetrics.heightPixels.coerceAtLeast(1)
    private fun dp(value: Int): Int = (value * density).toInt()
    private fun dpF(value: Float): Float = value * density

    private val headingFont by lazy { with(DeyttUi) { host.typeface(DeyttUi.FontFamily.UNBOUNDED, 700) } }
    private val bodyFont by lazy { with(DeyttUi) { host.typeface(DeyttUi.FontFamily.INTER_TIGHT, 500) } }
    private val bodyBoldFont by lazy { with(DeyttUi) { host.typeface(DeyttUi.FontFamily.INTER_TIGHT, 700) } }

    private val scrollContent: LinearLayout
    private val backButton: ImageView
    private val titleView: TextView
    private val directionLabel: TextView
    private val schemeLabel: TextView
    private val schemeNote: TextView
    private val applyButton: TextView
    private val phoneFrame: FrameLayout
    private val previewStage: FrameLayout
    private val previewUiContainer: FrameLayout
    private val styleCards = mutableMapOf<InterfaceStyle, StyleCardViews>()
    private val schemePill: LinearLayout
    private val darkSegment: LinearLayout
    private val lightSegment: LinearLayout
    private val darkDot: View
    private val lightDot: View
    private val darkText: TextView
    private val lightText: TextView

    private inline fun <T> withPreviewTokens(style: InterfaceStyle, dark: Boolean, block: () -> T): T {
        val prevStyle = DeyttUi.style
        val prevDark = DeyttUi.materialDark
        DeyttUi.style = style
        DeyttUi.materialDark = if (style.supportsLightScheme) dark else false
        return try {
            block()
        } finally {
            DeyttUi.style = prevStyle
            DeyttUi.materialDark = prevDark
        }
    }

    init {
        isClickable = true
        isFocusable = true

        val scroll = ScrollView(host).apply {
            isFillViewport = true
            overScrollMode = View.OVER_SCROLL_NEVER
            setBackgroundColor(Color.TRANSPARENT)
        }

        scrollContent = LinearLayout(host).apply {
            orientation = LinearLayout.VERTICAL
            gravity = Gravity.CENTER_HORIZONTAL
        }

        // 1. Header bar
        val header = LinearLayout(host).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            layoutParams = LinearLayout.LayoutParams(LayoutParams.MATCH_PARENT, dp(48))
        }
        backButton = ImageView(host).apply {
            setImageResource(R.drawable.ms_arrow_back)
            scaleType = ImageView.ScaleType.CENTER_INSIDE
            contentDescription = if (isEn) "back" else "назад"
            setPadding(dp(10), dp(10), dp(10), dp(10))
            setOnClickListener { dismiss() }
        }
        header.addView(backButton, LinearLayout.LayoutParams(dp(42), dp(42)))
        header.addView(Space(host), LinearLayout.LayoutParams(dp(12), 0))
        titleView = TextView(host).apply {
            text = if (isEn) "interface style" else "стиль интерфейса"
            textSize = 18f
            typeface = headingFont
            includeFontPadding = false
        }
        header.addView(titleView, LinearLayout.LayoutParams(0, LayoutParams.WRAP_CONTENT, 1f))
        scrollContent.addView(header)

        scrollContent.addView(Space(host), LinearLayout.LayoutParams(0, dp(14)))

        // 2. Hero REAL scaled live Home preview
        val previewHeight = dp(430)
        val previewWidth = (previewHeight * screenW.toFloat() / screenH.toFloat())
            .toInt().coerceIn(dp(186), dp(248))
        val previewScale = previewWidth.toFloat() / screenW.toFloat()

        phoneFrame = FrameLayout(host).apply {
            clipToOutline = true
            elevation = dpF(10f)
        }
        previewStage = FrameLayout(host).apply {
            pivotX = 0f
            pivotY = 0f
            scaleX = previewScale
            scaleY = previewScale
        }
        previewUiContainer = FrameLayout(host)
        previewStage.addView(previewUiContainer, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT))
        phoneFrame.addView(previewStage, LayoutParams(screenW, screenH))

        // Swallow touches inside preview mockup
        val touchShield = View(host).apply {
            isClickable = true
            isFocusable = false
            importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO
        }
        phoneFrame.addView(touchShield, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT))

        scrollContent.addView(
            phoneFrame,
            LinearLayout.LayoutParams(previewWidth, previewHeight).apply { gravity = Gravity.CENTER_HORIZONTAL },
        )

        scrollContent.addView(Space(host), LinearLayout.LayoutParams(0, dp(20)))

        // 3. Direction selector
        directionLabel = TextView(host).apply {
            text = if (isEn) "direction" else "направление"
            textSize = 12f
            typeface = bodyBoldFont
            letterSpacing = 0.04f
            layoutParams = LinearLayout.LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT).apply {
                bottomMargin = dp(10)
            }
        }
        scrollContent.addView(directionLabel)

        val cardsRow = LinearLayout(host).apply {
            orientation = LinearLayout.HORIZONTAL
            layoutParams = LinearLayout.LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT)
        }
        val entries = listOf(
            Triple(
                InterfaceStyle.CLASSIC,
                if (isEn) "classic" else "классика",
                if (isEn) "glass & cosmos" else "стекло и космос",
            ),
            Triple(
                InterfaceStyle.MATERIAL,
                "material 3",
                if (isEn) "expressive" else "мягкий цвет",
            ),
            Triple(
                InterfaceStyle.SIGNAL,
                "signal",
                if (isEn) "high contrast" else "контраст",
            ),
        )
        entries.forEachIndexed { idx, (style, name, sub) ->
            if (idx > 0) cardsRow.addView(Space(host), LinearLayout.LayoutParams(dp(10), 0))
            val card = buildStyleCard(style, name, sub)
            cardsRow.addView(card, LinearLayout.LayoutParams(0, LayoutParams.WRAP_CONTENT, 1f))
        }
        scrollContent.addView(cardsRow)

        scrollContent.addView(Space(host), LinearLayout.LayoutParams(0, dp(16)))

        // 4. Color scheme selector
        schemeLabel = TextView(host).apply {
            text = if (isEn) "color scheme" else "цветовая схема"
            textSize = 12f
            typeface = bodyBoldFont
            letterSpacing = 0.04f
            layoutParams = LinearLayout.LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT).apply {
                bottomMargin = dp(10)
            }
        }
        scrollContent.addView(schemeLabel)

        schemePill = LinearLayout(host).apply {
            orientation = LinearLayout.HORIZONTAL
            setPadding(dp(4), dp(4), dp(4), dp(4))
            layoutParams = LinearLayout.LayoutParams(LayoutParams.MATCH_PARENT, dp(50))
        }
        darkDot = View(host)
        darkText = TextView(host).apply {
            text = if (isEn) "dark" else "тёмная"
            textSize = 14f
            typeface = bodyBoldFont
            includeFontPadding = false
        }
        darkSegment = LinearLayout(host).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER
            addView(darkDot, LinearLayout.LayoutParams(dp(12), dp(12)).apply { marginEnd = dp(8) })
            addView(darkText)
            setOnClickListener {
                if (previewDark) return@setOnClickListener
                previewDark = true
                renderPreview(animate = true)
            }
        }
        lightDot = View(host)
        lightText = TextView(host).apply {
            text = if (isEn) "light" else "светлая"
            textSize = 14f
            typeface = bodyBoldFont
            includeFontPadding = false
        }
        lightSegment = LinearLayout(host).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER
            addView(lightDot, LinearLayout.LayoutParams(dp(12), dp(12)).apply { marginEnd = dp(8) })
            addView(lightText)
            setOnClickListener {
                if (!previewStyle.supportsLightScheme || !previewDark) return@setOnClickListener
                previewDark = false
                renderPreview(animate = true)
            }
        }
        schemePill.addView(darkSegment, LinearLayout.LayoutParams(0, LayoutParams.MATCH_PARENT, 1f))
        schemePill.addView(lightSegment, LinearLayout.LayoutParams(0, LayoutParams.MATCH_PARENT, 1f))
        scrollContent.addView(schemePill)

        schemeNote = TextView(host).apply {
            text = if (isEn) "light scheme is available in material 3" else "светлая схема доступна в material 3"
            textSize = 11.5f
            typeface = bodyFont
            gravity = Gravity.CENTER
            layoutParams = LinearLayout.LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT).apply {
                topMargin = dp(8)
            }
        }
        scrollContent.addView(schemeNote)

        scrollContent.addView(Space(host), LinearLayout.LayoutParams(0, 0, 1f))
        scrollContent.addView(Space(host), LinearLayout.LayoutParams(0, dp(16)))

        // 5. Primary apply button
        applyButton = TextView(host).apply {
            textSize = 15f
            typeface = headingFont
            gravity = Gravity.CENTER
            includeFontPadding = false
            layoutParams = LinearLayout.LayoutParams(LayoutParams.MATCH_PARENT, dp(54))
            setOnClickListener {
                val changed = previewStyle != DeyttUi.style ||
                    (previewStyle.supportsLightScheme && previewDark != DeyttUi.materialDark)
                if (changed) {
                    onApply(previewStyle, previewDark)
                } else {
                    dismiss()
                }
            }
        }
        scrollContent.addView(applyButton)

        scroll.addView(scrollContent, ViewGroup.LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT))
        addView(scroll, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT))

        val initialTopInset = resources.getIdentifier("status_bar_height", "dimen", "android")
            .takeIf { it > 0 }?.let { resources.getDimensionPixelSize(it) } ?: dp(28)
        val initialBottomInset = resources.getIdentifier("navigation_bar_height", "dimen", "android")
            .takeIf { it > 0 }?.let { resources.getDimensionPixelSize(it) } ?: dp(16)
        scrollContent.setPadding(dp(20), initialTopInset + dp(12), dp(20), initialBottomInset + dp(20))

        ViewCompat.setOnApplyWindowInsetsListener(this) { _, insets ->
            val bars = insets.getInsets(WindowInsetsCompat.Type.systemBars())
            scrollContent.setPadding(dp(20), bars.top + dp(12), dp(20), bars.bottom + dp(20))
            insets
        }
        addOnAttachStateChangeListener(object : OnAttachStateChangeListener {
            override fun onViewAttachedToWindow(v: View) {
                ViewCompat.requestApplyInsets(v)
            }
            override fun onViewDetachedFromWindow(v: View) = Unit
        })

        // Attach the live WebGL2 RouteGlobeView behind the real Home UI preview
        (globe.parent as? ViewGroup)?.removeView(globe)
        globe.setBackdropStage(false)
        globe.setBackdropProgress(0f)
        globe.setOverviewMode(true)
        previewStage.addView(globe, 0, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT))

        renderPreview(animate = false)
    }

    private fun buildStyleCard(style: InterfaceStyle, title: String, subtitle: String): LinearLayout {
        // Real DeyttUi token swatches — NO invented colors
        val swatches = when (style) {
            InterfaceStyle.CLASSIC -> intArrayOf(0xFF000000.toInt(), 0xFF202020.toInt(), 0xFFE5E7E9.toInt())
            InterfaceStyle.MATERIAL -> intArrayOf(0xFF655096.toInt(), 0xFFCFBCFF.toInt(), 0xFF8BF2CC.toInt())
            InterfaceStyle.SIGNAL -> intArrayOf(0xFF080A09.toInt(), 0xFFC1FF59.toInt(), 0xFF343C31.toInt())
        }
        val card = LinearLayout(host).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(12), dp(12), dp(12), dp(12))
            isClickable = true
            isFocusable = true
            setOnClickListener {
                if (previewStyle == style) return@setOnClickListener
                previewStyle = style
                if (!style.supportsLightScheme) previewDark = true
                renderPreview(animate = true)
            }
        }

        val topRow = LinearLayout(host).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            layoutParams = LinearLayout.LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT).apply {
                bottomMargin = dp(10)
            }
        }
        val swatchRow = LinearLayout(host).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            layoutParams = LinearLayout.LayoutParams(0, LayoutParams.WRAP_CONTENT, 1f)
        }
        swatches.forEachIndexed { idx, col ->
            val dot = View(host).apply {
                background = GradientDrawable().apply {
                    shape = GradientDrawable.OVAL
                    setColor(col)
                    setStroke(dp(1), 0x33FFFFFF)
                }
            }
            swatchRow.addView(dot, LinearLayout.LayoutParams(dp(13), dp(13)).apply {
                if (idx > 0) marginStart = dp(-3)
            })
        }
        val badge = View(host)
        topRow.addView(swatchRow)
        topRow.addView(badge, LinearLayout.LayoutParams(dp(10), dp(10)))
        card.addView(topRow)

        val titleTv = TextView(host).apply {
            text = title
            textSize = 13f
            typeface = bodyBoldFont
            includeFontPadding = false
            maxLines = 1
        }
        val subTv = TextView(host).apply {
            text = subtitle
            textSize = 10.5f
            typeface = bodyFont
            includeFontPadding = false
            maxLines = 2
            setPadding(0, dp(3), 0, 0)
        }
        card.addView(titleTv)
        card.addView(subTv)
        styleCards[style] = StyleCardViews(card, titleTv, subTv, badge)
        return card
    }

    private fun renderPreview(animate: Boolean) {
        withPreviewTokens(previewStyle, previewDark) {
            val bg = DeyttUi.BG
            val surface = DeyttUi.SURFACE
            val surface2 = DeyttUi.SURFACE_2
            val selected = DeyttUi.SELECTED
            val line = DeyttUi.LINE
            val text = DeyttUi.TEXT
            val muted = DeyttUi.MUTED
            val accent = DeyttUi.ACTIVE
            val isLight = DeyttUi.materialLight
            val accentText = if (isLight) 0xFFFFFFFF.toInt() else 0xFF101010.toInt()

            setBackgroundColor(bg)
            WindowCompat.getInsetsController(host.window, host.window.decorView).apply {
                isAppearanceLightStatusBars = isLight
                isAppearanceLightNavigationBars = isLight
            }

            backButton.background = GradientDrawable().apply {
                shape = GradientDrawable.OVAL
                setColor(surface2)
            }
            backButton.setColorFilter(text)
            titleView.setTextColor(text)
            directionLabel.setTextColor(muted)
            schemeLabel.setTextColor(muted)
            schemeNote.setTextColor(muted)

            phoneFrame.background = GradientDrawable().apply {
                setColor(bg)
                cornerRadius = dpF(26f)
                setStroke(dp(2), line)
            }

            // Recolor the live WebGL2 globe
            globe.applyPalette(previewStyle == InterfaceStyle.MATERIAL, previewDark)

            // Rebuild the real Home UI preview inside previewStage
            previewStage.background = DeyttUi.starfieldBackground(host, allowMotion = false)
            previewUiContainer.removeAllViews()
            previewUiContainer.addView(
                buildRealHomePreview(),
                LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT),
            )
            if (animate) {
                previewUiContainer.alpha = 0.72f
                previewUiContainer.animate().alpha(1f).setDuration(150L)
                    .setInterpolator(DecelerateInterpolator()).start()
            }

            // Update style cards
            for ((style, views) in styleCards) {
                val active = style == previewStyle
                views.root.background = GradientDrawable().apply {
                    setColor(if (active) selected else surface)
                    cornerRadius = dpF(18f)
                    setStroke(dp(if (active) 2 else 1), if (active) accent else line)
                }
                views.title.setTextColor(text)
                views.subtitle.setTextColor(muted)
                views.badge.background = GradientDrawable().apply {
                    shape = GradientDrawable.OVAL
                    setColor(if (active) accent else Color.TRANSPARENT)
                    if (!active) setStroke(dp(1), line)
                }
            }

            // Update scheme pill
            val supportsLight = previewStyle.supportsLightScheme
            schemePill.background = GradientDrawable().apply {
                setColor(surface)
                cornerRadius = dpF(25f)
                setStroke(dp(1), line)
            }
            darkDot.background = GradientDrawable().apply {
                shape = GradientDrawable.OVAL
                setColor(0xFF1A1724.toInt())
                setStroke(dp(1), if (previewDark) accentText else line)
            }
            lightDot.background = GradientDrawable().apply {
                shape = GradientDrawable.OVAL
                setColor(0xFFFAF7FF.toInt())
                setStroke(dp(1), 0x44000000)
            }

            darkSegment.background = if (previewDark) GradientDrawable().apply {
                setColor(accent)
                cornerRadius = dpF(21f)
            } else null
            darkText.setTextColor(if (previewDark) accentText else muted)

            lightSegment.background = if (!previewDark && supportsLight) GradientDrawable().apply {
                setColor(accent)
                cornerRadius = dpF(21f)
            } else null
            lightText.setTextColor(if (!previewDark && supportsLight) accentText else muted)
            lightSegment.alpha = if (supportsLight) 1f else 0.4f
            lightSegment.isEnabled = supportsLight
            schemeNote.visibility = if (supportsLight) View.INVISIBLE else View.VISIBLE

            applyButton.setTextColor(accentText)
            applyButton.background = GradientDrawable().apply {
                setColor(accent)
                cornerRadius = dpF(27f)
            }
        }
        val changed = previewStyle != DeyttUi.style ||
            (previewStyle.supportsLightScheme && previewDark != DeyttUi.materialDark)
        applyButton.text = when {
            changed -> if (isEn) "apply" else "применить"
            else -> if (isEn) "done" else "готово"
        }
    }

    private fun buildRealHomePreview(): View = with(DeyttUi) {
        val classic = DeyttUi.style == InterfaceStyle.CLASSIC
        val material = DeyttUi.style == InterfaceStyle.MATERIAL
        val signal = DeyttUi.style == InterfaceStyle.SIGNAL
        val outer = FrameLayout(host)

        val column = LinearLayout(host).apply {
            orientation = LinearLayout.VERTICAL
            val dockBottom = if (classic || material) dp(8) else 0
            val barHeight = dp(if (material) 68 else LiquidGlassDock.HEIGHT_DP)
            setPadding(dp(20), dp(42), dp(20), barHeight + dockBottom + dp(24))
        }

        // Real top header: ./connect + user's avatar
        val header = LinearLayout(host).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            addView(host.displayText("./connect", 17f), LinearLayout.LayoutParams(0, -2, 1f))
            if (previewData.avatar != null) {
                addView(ImageView(host).apply {
                    setImageBitmap(previewData.avatar)
                    scaleType = ImageView.ScaleType.CENTER_CROP
                    clipToOutline = true
                    outlineProvider = object : android.view.ViewOutlineProvider() {
                        override fun getOutline(v: View, outline: android.graphics.Outline) {
                            outline.setOval(0, 0, v.width, v.height)
                        }
                    }
                }, LinearLayout.LayoutParams(dp(34), dp(34)))
            }
        }
        column.addView(header)

        // Transparent map window so live WebGL2 globe shows right behind it
        val mapSlot = FrameLayout(host).apply {
            minimumHeight = dp(128)
            addOnLayoutChangeListener { v, _, _, _, _, _, _, _, _ ->
                if (v.width > 0 && v.height > 0) {
                    val slotLoc = IntArray(2).also(v::getLocationInWindow)
                    val stageLoc = IntArray(2).also(previewStage::getLocationInWindow)
                    val scale = previewStage.scaleX.takeIf { it > 0f } ?: 1f
                    globe.setViewportAnchor(
                        ((slotLoc[0] - stageLoc[0]) / scale).toInt(),
                        ((slotLoc[1] - stageLoc[1]) / scale).toInt(),
                        v.width,
                        v.height,
                    )
                }
            }
        }
        column.addView(mapSlot, LinearLayout.LayoutParams(-1, 0, 1f))

        // Real Route Heading
        val routeHeading = LinearLayout(host).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL or Gravity.START
            minimumHeight = dp(62)
        }
        val destinationBadge = FrameLayout(host).apply {
            background = if (material) PetalBadge() else host.rounded(DeyttUi.ROW_FILL, 14f)
        }
        if (previewData.flag.isNotBlank()) {
            destinationBadge.addView(host.text(previewData.flag, 22f).apply { gravity = Gravity.CENTER },
                FrameLayout.LayoutParams(-1, -1, Gravity.CENTER))
        } else {
            destinationBadge.addView(ImageView(host).apply {
                setImageResource(if (material) R.drawable.ms_public else R.drawable.ic_route)
                imageTintList = android.content.res.ColorStateList.valueOf(DeyttUi.TEXT)
            }, FrameLayout.LayoutParams(dp(22), dp(22), Gravity.CENTER))
        }
        routeHeading.addView(destinationBadge, LinearLayout.LayoutParams(dp(48), dp(48)).apply { marginEnd = dp(12) })
        routeHeading.addView(LinearLayout(host).apply {
            orientation = LinearLayout.VERTICAL
            gravity = Gravity.START
            val title = host.displayText(previewData.title.ifBlank { "auto-select" }, if (signal) 32f else 23f).apply {
                maxLines = 2
                ellipsize = TextUtils.TruncateAt.END
            }
            val sub = host.mono(
                previewData.subtitle.ifBlank { "auto" },
                11f,
                if (signal) DeyttUi.ACTIVE else DeyttUi.MUTED,
            ).apply { setPadding(0, dp(4), 0, 0) }
            addView(title)
            addView(sub)
        }, LinearLayout.LayoutParams(0, -2, 1f))
        if (!classic) {
            routeHeading.setPadding(dp(12), dp(10), dp(14), dp(10))
            routeHeading.background = host.rounded(DeyttUi.ROW_FILL, if (material) 32f else DeyttUi.PANEL_RADIUS)
            if (material) {
                routeHeading.addView(RouteWave(host).also { it.showPhase(previewData.phase) },
                    LinearLayout.LayoutParams(dp(54), dp(32)).apply { marginEnd = dp(12) })
            }
            routeHeading.addView(host.text("›", 26f, DeyttUi.ACTIVE))
        }
        column.addView(routeHeading)
        column.addView(spacer(12, host))

        // Real Metrics strip (exact match to HomeMetricsCoordinator.buildQualityStrip())
        val metrics = LinearLayout(host).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(0, dp(2), 0, dp(2))
            if (signal) background = host.rounded(DeyttUi.ROW_FILL, DeyttUi.PANEL_RADIUS)
            fun metricCell(label: String, value: String, isPing: Boolean): LinearLayout =
                LinearLayout(host).apply {
                    orientation = LinearLayout.VERTICAL
                    gravity = Gravity.START or Gravity.CENTER_VERTICAL
                    minimumHeight = dp(68)
                    setPadding(dp(if (material) 18 else 12), 0, dp(12), 0)
                    if (material) {
                        val fill = if (DeyttUi.materialDark) {
                            if (isPing) 0xFF392F4D.toInt() else DeyttUi.SURFACE_2
                        } else if (isPing) 0xFFE5DAFB.toInt() else 0xFFE9E2F8.toInt()
                        background = host.rounded(fill, 26f)
                    }
                    addView(host.text(label, 11f, DeyttUi.MUTED))
                    val valueColor = if (isPing && previewData.pingText.firstOrNull()?.isDigit() == true) DeyttUi.MINT else DeyttUi.TEXT
                    val valueView = host.text(value, 20f, valueColor, android.graphics.Typeface.BOLD).apply {
                        minHeight = dp(29)
                        fontFeatureSettings = "tnum"
                        gravity = Gravity.START or Gravity.CENTER_VERTICAL
                        maxLines = 1
                        ellipsize = TextUtils.TruncateAt.END
                        if (signal) typeface = host.typeface(DeyttUi.FontFamily.JETBRAINS_MONO, 650)
                    }
                    addView(valueView, LinearLayout.LayoutParams(-1, -2).apply { topMargin = dp(2) })
                }
            addView(metricCell(if (isEn) "ping" else "пинг", previewData.pingText, true), LinearLayout.LayoutParams(0, -2, 1f))
            if (material) addView(Space(host), LinearLayout.LayoutParams(dp(8), 1))
            else addView(View(host).apply { setBackgroundColor(DeyttUi.LINE) }, LinearLayout.LayoutParams(dp(1), dp(44)))
            addView(metricCell(if (isEn) "speed" else "скорость", previewData.speedText, false), LinearLayout.LayoutParams(0, -2, 1f))
        }

        // Real Connect button
        val actionText = previewData.actionText.ifBlank { if (isEn) "connect" else "подключить" }
        val action = if (material) {
            ExpressiveConnectButton(host).apply {
                text = actionText
                isAllCaps = false
                insetTop = 0
                insetBottom = 0
                setIconResource(R.drawable.ms_power_settings_new)
                iconGravity = com.google.android.material.button.MaterialButton.ICON_GRAVITY_TEXT_START
                showPhase(previewData.phase)
            }
        } else {
            host.button(actionText).apply {
                textSize = 15f
                background = host.connectionSurface(previewData.phase)
                setTextColor(if (previewData.phase == VpnPhase.IDLE) 0xFF0A0A0A.toInt() else DeyttUi.TEXT)
                if (signal) typeface = host.typeface(DeyttUi.FontFamily.JETBRAINS_MONO, 700)
            }
        }

        if (signal) {
            column.addView(metrics)
            column.addView(spacer(12, host))
            column.addView(action, LinearLayout.LayoutParams(-1, dp(64)))
        } else if (material) {
            val controls = LinearLayout(host).apply {
                orientation = LinearLayout.HORIZONTAL
                addView(action, LinearLayout.LayoutParams(0, -1, 1f))
                val syncBtn = FrameLayout(host).apply {
                    background = host.rounded(
                        if (DeyttUi.materialDark) 0xFF64365C.toInt() else 0xFFF9CFF3.toInt(),
                        23f,
                    )
                    addView(ImageView(host).apply {
                        setImageResource(R.drawable.ic_sync)
                        setColorFilter(if (DeyttUi.materialDark) 0xFFFFD6F6.toInt() else 0xFF62265C.toInt())
                    }, FrameLayout.LayoutParams(dp(24), dp(24), Gravity.CENTER))
                }
                addView(syncBtn, LinearLayout.LayoutParams(dp(68), -1).apply { marginStart = dp(8) })
            }
            column.addView(controls, LinearLayout.LayoutParams(-1, dp(68)))
            column.addView(spacer(12, host))
            column.addView(metrics)
        } else {
            column.addView(action, LinearLayout.LayoutParams(-1, dp(56)))
            column.addView(spacer(12, host))
            column.addView(metrics)
            column.addView(host.button(if (isEn) "refresh measurement" else "обновить замер", secondary = true).apply {
                background = null
                setTextColor(DeyttUi.MUTED)
                textSize = 13f
                host.getDrawable(R.drawable.ic_sync)?.mutate()?.let { icon ->
                    icon.setBounds(0, 0, dp(16), dp(16))
                    icon.setTint(DeyttUi.MUTED)
                    setCompoundDrawablesRelative(icon, null, null, null)
                    compoundDrawablePadding = dp(7)
                }
            }, LinearLayout.LayoutParams(LayoutParams.WRAP_CONTENT, dp(48)).apply { gravity = Gravity.CENTER_HORIZONTAL })
        }

        outer.addView(column, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT))

        // Real Bottom Navigation Dock (exact match to MainActivity.kt:475-481)
        val dockSide = if (classic || material) dp(16) else 0
        val dockBottomGap = if (classic || material) dp(8) else 0
        val barHeight = dp(if (material) 68 else LiquidGlassDock.HEIGHT_DP)
        val nav: View = if (classic) {
            LiquidGlassDock(host, 0, { previewStage }, {}, useRefraction = false)
        } else {
            StyledNavigation(host, 0, {})
        }
        val dockWidth = when {
            classic -> dp(256)
            material -> minOf(dp(300), screenW - 2 * dockSide)
            else -> LayoutParams.MATCH_PARENT
        }
        val dockWrapper = FrameLayout(host).apply {
            setPadding(dockSide, 0, dockSide, dockBottomGap)
            if (signal) setBackgroundColor(DeyttUi.SURFACE)
            addView(nav, LayoutParams(dockWidth, barHeight, Gravity.CENTER_HORIZONTAL or Gravity.BOTTOM))
        }
        outer.addView(dockWrapper, LayoutParams(LayoutParams.MATCH_PARENT, barHeight + dockBottomGap, Gravity.BOTTOM))
        outer
    }

    fun dismiss(restoreGlobe: Boolean = true) {
        if (dismissed) return
        dismissed = true
        if (restoreGlobe) onRestoreGlobe()
        WindowCompat.getInsetsController(host.window, host.window.decorView).apply {
            isAppearanceLightStatusBars = originalLightBars
            isAppearanceLightNavigationBars = originalLightBars
        }
        val canAnimate = with(DeyttUi) { host.motionAllowed() }
        if (!canAnimate) {
            (parent as? ViewGroup)?.removeView(this)
            onDismiss()
            return
        }
        animate()
            .alpha(0f)
            .translationY(dpF(20f))
            .setDuration(180L)
            .setInterpolator(DecelerateInterpolator())
            .withEndAction {
                (parent as? ViewGroup)?.removeView(this)
                onDismiss()
            }
            .start()
    }
}
