package space.deytt.connect

import android.animation.Animator
import android.animation.AnimatorListenerAdapter
import android.animation.ValueAnimator
import android.app.Activity
import android.graphics.Color
import android.graphics.Outline
import android.graphics.Rect
import android.graphics.RectF
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.view.Gravity
import android.view.MotionEvent
import android.view.View
import android.view.ViewGroup
import android.view.ViewOutlineProvider
import android.view.animation.LinearInterpolator
import android.view.animation.PathInterpolator
import android.widget.FrameLayout
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.Space
import android.widget.TextView
import androidx.core.view.doOnPreDraw
import kotlin.math.PI
import kotlin.math.sin

internal class StyleSelectionSceneView(
    private val host: Activity,
    private val previewSnapshot: HomePreviewSnapshot,
    initialStyle: InterfaceStyle,
    initialMaterialDark: Boolean,
    private val primaryGlobe: RouteGlobeView,
    private val companionGlobe: RouteGlobeView,
    private val onBackTap: () -> Unit = {},
    private val onSelectionChanged: (InterfaceStyle, Boolean) -> Unit,
    private val onConfirm: (InterfaceStyle, Boolean, selectedPreviewBoundsInRoot: RectF) -> Unit,
) : FrameLayout(host) {

    private val density = resources.displayMetrics.density
    private fun dp(v: Int): Int = (v * density).toInt()
    private fun dpF(v: Float): Float = v * density
    private val isEn = AppLanguage.current(host) == AppLanguage.EN

    private var selectedStyle: InterfaceStyle = initialStyle
    private var selectedMaterialDark: Boolean = initialMaterialDark
    private var topInsetPx = dp(28)
    private var bottomInsetPx = dp(16)

    private val screenW = resources.displayMetrics.widthPixels.coerceAtLeast(1)
    private val screenH = resources.displayMetrics.heightPixels.coerceAtLeast(1)

    private val heroHeading: TextView
    private val backButton: TextView
    private val subtitleView: TextView
    private val content: LinearLayout
    private val cardsContainer: LinearLayout
    private val classicCardContainer: LinearLayout
    private val materialCardContainer: LinearLayout
    private val classicClipReveal: FrameLayout
    private val materialClipReveal: FrameLayout
    private val classicStage: FrameLayout
    private val materialStage: FrameLayout
    private val classicUiSlot: FrameLayout
    private val materialUiSlot: FrameLayout
    private val classicLabel: TextView
    private val materialLabel: TextView
    private val classicCheck: FrameLayout
    private val materialCheck: FrameLayout
    private val classicCheckIcon: TextView
    private val materialCheckIcon: TextView
    private val schemeSection: LinearLayout
    private val schemeLabel: TextView
    private val schemePill: FrameLayout
    private val schemeThumb: View
    private val darkSegment: TextView
    private val lightSegment: TextView
    private val schemeNote: TextView
    private val confirmButton: TextView

    private var expansion = 1f
    private var classicCenter = 0f
    private var materialCenter = 0f
    private val checkPopInterpolator = PathInterpolator(0.16f, 1.18f, 0.3f, 1f)
    private var splitAnimator: ValueAnimator? = null
    private var thumbAnimator: ValueAnimator? = null
    private var confirmAnimator: ValueAnimator? = null
    private var thumbFraction = if (initialStyle == InterfaceStyle.CLASSIC || initialMaterialDark) 0f else 1f
    private var chromeReady = false

    private val previewWidthPx: Int
    private val previewHeightPx: Int
    private val previewScale: Float
    private val cardFooterHeightPx = dp(44)

    init {
        clipChildren = false
        clipToPadding = false

        val horizontalPadding = dp(18)
        val cardGap = dp(12)
        previewWidthPx = ((screenW - horizontalPadding * 2 - cardGap) / 2).coerceAtLeast(1)
        previewHeightPx = (previewWidthPx * (screenH.toFloat() / screenW.toFloat()))
            .toInt()
            .coerceAtLeast(1)
        previewScale = previewWidthPx.toFloat() / screenW.toFloat()

        content = LinearLayout(host).apply {
            orientation = LinearLayout.VERTICAL
            clipChildren = false
            clipToPadding = false
            setPadding(dp(18), topInsetPx + dp(10), dp(18), bottomInsetPx + dp(14))
        }

        val headerRow = LinearLayout(host).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            clipChildren = false
            clipToPadding = false
        }
        heroHeading = TextView(host).apply {
            text = if (isEn) "choose style" else "выбери стиль"
            textSize = 26f
            typeface = with(DeyttUi) { host.typeface(DeyttUi.FontFamily.UNBOUNDED, 700) }
            letterSpacing = -0.03f
            includeFontPadding = false
            pivotX = 0f
            pivotY = 0f
        }
        backButton = TextView(host).apply {
            text = "←"
            textSize = 20f
            typeface = with(DeyttUi) { host.typeface(DeyttUi.FontFamily.INTER_TIGHT, 600) }
            gravity = Gravity.CENTER
            contentDescription = if (isEn) "back" else "назад"
            isClickable = true
            isFocusable = true
            setOnClickListener { if (chromeReady) onBackTap() }
        }
        headerRow.addView(heroHeading, LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f))
        headerRow.addView(backButton, LinearLayout.LayoutParams(dp(48), dp(48)))
        content.addView(headerRow, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT))

        subtitleView = TextView(host).apply {
            text = if (isEn) "tap the look you like" else "нажми на понравившийся вариант"
            textSize = 14f
            typeface = with(DeyttUi) { host.typeface(DeyttUi.FontFamily.INTER_TIGHT, 500) }
            includeFontPadding = false
        }
        content.addView(Space(host), LinearLayout.LayoutParams(0, dp(2)))
        content.addView(subtitleView, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT))
        content.addView(Space(host), LinearLayout.LayoutParams(0, dp(14)))

        // Two tall bordered cards with label + check integrated inside the card footer
        cardsContainer = LinearLayout(host).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_HORIZONTAL
            clipChildren = false
            clipToPadding = false
        }

        // Classic card (left)
        classicClipReveal = createPreviewClipHost()
        classicStage = createVirtualStage().apply {
            background = HomePreviewRenderer.withPreviewTokens(InterfaceStyle.CLASSIC, true) {
                DeyttUi.starfieldBackground(host, screenH, allowMotion = false)
            }
        }
        classicUiSlot = FrameLayout(host)
        classicStage.addView(classicUiSlot, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT))
        classicClipReveal.addView(classicStage, LayoutParams(screenW, screenH))

        classicLabel = TextView(host).apply {
            text = "classic"
            textSize = 14.5f
            typeface = with(DeyttUi) { host.typeface(DeyttUi.FontFamily.UNBOUNDED, 700) }
            letterSpacing = -0.02f
            includeFontPadding = false
        }
        classicCheckIcon = createCheckIcon()
        classicCheck = createCheckBadge(classicCheckIcon)
        classicCardContainer = buildIntegratedCard(classicClipReveal, classicLabel, classicCheck) {
            selectStyle(InterfaceStyle.CLASSIC, animate = true)
        }

        // Material 3 card (right)
        materialClipReveal = createPreviewClipHost()
        materialStage = createVirtualStage()
        materialUiSlot = FrameLayout(host)
        materialStage.addView(materialUiSlot, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT))
        materialClipReveal.addView(materialStage, LayoutParams(screenW, screenH))

        materialLabel = TextView(host).apply {
            text = "material 3"
            textSize = 14.5f
            typeface = with(DeyttUi) { host.typeface(DeyttUi.FontFamily.UNBOUNDED, 700) }
            letterSpacing = -0.02f
            includeFontPadding = false
        }
        materialCheckIcon = createCheckIcon()
        materialCheck = createCheckBadge(materialCheckIcon)
        materialCardContainer = buildIntegratedCard(materialClipReveal, materialLabel, materialCheck) {
            selectStyle(InterfaceStyle.MATERIAL, animate = true)
        }

        cardsContainer.addView(classicCardContainer, LinearLayout.LayoutParams(previewWidthPx, LinearLayout.LayoutParams.WRAP_CONTENT))
        cardsContainer.addView(Space(host), LinearLayout.LayoutParams(cardGap, 0))
        cardsContainer.addView(materialCardContainer, LinearLayout.LayoutParams(previewWidthPx, LinearLayout.LayoutParams.WRAP_CONTENT))
        content.addView(cardsContainer, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT))

        content.addView(Space(host), LinearLayout.LayoutParams(0, dp(16)))

        // Color scheme section — tight, zero dead void
        schemeSection = LinearLayout(host).apply {
            orientation = LinearLayout.VERTICAL
        }
        schemeLabel = TextView(host).apply {
            text = if (isEn) "color theme" else "цветовая тема"
            textSize = 13f
            typeface = with(DeyttUi) { host.typeface(DeyttUi.FontFamily.INTER_TIGHT, 650) }
            includeFontPadding = false
        }
        schemePill = FrameLayout(host).apply {
            setPadding(dp(4), dp(4), dp(4), dp(4))
        }
        schemeThumb = View(host)
        schemePill.addView(schemeThumb, LayoutParams(0, LayoutParams.MATCH_PARENT))

        val schemeRow = LinearLayout(host).apply {
            orientation = LinearLayout.HORIZONTAL
        }
        darkSegment = TextView(host).apply {
            text = if (isEn) "dark" else "тёмная"
            textSize = 14f
            typeface = with(DeyttUi) { host.typeface(DeyttUi.FontFamily.INTER_TIGHT, 650) }
            gravity = Gravity.CENTER
            includeFontPadding = false
            isClickable = true
            isFocusable = true
            setOnClickListener {
                if (!chromeReady || selectedStyle != InterfaceStyle.MATERIAL || selectedMaterialDark) return@setOnClickListener
                changeMaterialDark(true)
            }
        }
        lightSegment = TextView(host).apply {
            text = if (isEn) "light" else "светлая"
            textSize = 14f
            typeface = with(DeyttUi) { host.typeface(DeyttUi.FontFamily.INTER_TIGHT, 650) }
            gravity = Gravity.CENTER
            includeFontPadding = false
            isClickable = true
            isFocusable = true
            setOnClickListener {
                if (!chromeReady || selectedStyle != InterfaceStyle.MATERIAL || !selectedMaterialDark) return@setOnClickListener
                changeMaterialDark(false)
            }
        }
        schemeRow.addView(darkSegment, LinearLayout.LayoutParams(0, LayoutParams.MATCH_PARENT, 1f))
        schemeRow.addView(lightSegment, LinearLayout.LayoutParams(0, LayoutParams.MATCH_PARENT, 1f))
        schemePill.addView(schemeRow, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT))
        schemePill.addOnLayoutChangeListener { _, _, _, _, _, _, _, _, _ ->
            positionSchemeThumb(thumbFraction)
        }

        schemeNote = TextView(host).apply {
            textSize = 12f
            typeface = with(DeyttUi) { host.typeface(DeyttUi.FontFamily.INTER_TIGHT, 450) }
            gravity = Gravity.CENTER
            includeFontPadding = false
        }

        schemeSection.addView(schemeLabel)
        schemeSection.addView(Space(host), LinearLayout.LayoutParams(0, dp(8)))
        schemeSection.addView(schemePill, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, dp(50)))
        schemeSection.addView(Space(host), LinearLayout.LayoutParams(0, dp(8)))
        schemeSection.addView(schemeNote, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT))
        content.addView(schemeSection)

        content.addView(Space(host), LinearLayout.LayoutParams(0, dp(16)))

        confirmButton = TextView(host).apply {
            textSize = 15.5f
            typeface = with(DeyttUi) { host.typeface(DeyttUi.FontFamily.INTER_TIGHT, 700) }
            gravity = Gravity.CENTER
            includeFontPadding = false
            isClickable = true
            isFocusable = true
            with(DeyttUi) { host.pressFeedback(this@apply, 0.975f) }
            setOnClickListener {
                if (!chromeReady) return@setOnClickListener
                chromeReady = false
                animate().cancel()
                isEnabled = false
                val chosenCard = if (selectedStyle == InterfaceStyle.CLASSIC) classicCardContainer else materialCardContainer
                val loc = IntArray(2).also(chosenCard::getLocationInWindow)
                val myLoc = IntArray(2).also(this@StyleSelectionSceneView::getLocationInWindow)
                val bounds = RectF(
                    (loc[0] - myLoc[0]).toFloat(),
                    (loc[1] - myLoc[1]).toFloat(),
                    (loc[0] - myLoc[0] + chosenCard.width).toFloat(),
                    (loc[1] - myLoc[1] + chosenCard.height).toFloat(),
                )
                onConfirm(selectedStyle, selectedMaterialDark, bounds)
            }
        }
        content.addView(confirmButton, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, dp(58)))

        addView(ScrollView(host).apply {
            isFillViewport = true
            isVerticalScrollBarEnabled = false
            addView(content, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT))
        }, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT))

        rebuildPreviews()
        applyChromeTokens()
        applyInsetPadding()
    }

    private fun createPreviewClipHost(): FrameLayout = FrameLayout(host).apply {
        clipToOutline = true
        outlineProvider = object : ViewOutlineProvider() {
            override fun getOutline(view: View, outline: Outline) {
                outline.setRoundRect(0, 0, view.width, view.height, dpF(20f))
            }
        }
    }

    private fun createVirtualStage(): FrameLayout = FrameLayout(host).apply {
        pivotX = 0f
        pivotY = 0f
        scaleX = previewScale
        scaleY = previewScale
        isClickable = false
        isFocusable = false
    }

    private fun createCheckIcon(): TextView = TextView(host).apply {
        text = "✓"
        textSize = 12f
        typeface = Typeface.DEFAULT_BOLD
        gravity = Gravity.CENTER
        includeFontPadding = false
    }

    private fun createCheckBadge(icon: TextView): FrameLayout = FrameLayout(host).apply {
        addView(icon, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT, Gravity.CENTER))
    }

    private fun buildIntegratedCard(
        previewClip: FrameLayout,
        label: TextView,
        check: FrameLayout,
        onTap: () -> Unit,
    ): LinearLayout = object : LinearLayout(host) {
        override fun onInterceptTouchEvent(ev: MotionEvent): Boolean = true
    }.apply {
        orientation = LinearLayout.VERTICAL
        isClickable = true
        isFocusable = true
        clipToOutline = true
        elevation = dpF(4f)
        outlineProvider = object : ViewOutlineProvider() {
            override fun getOutline(view: View, outline: Outline) {
                val cy = if (view === classicCardContainer) classicCenter else materialCenter
                val radius = view.width * 0.48f
                val top = ((cy - radius) * (1f - expansion)).toInt()
                val bottom = OnboardingMotion.lerp(cy + radius, view.height.toFloat(), expansion).toInt()
                val inset = (view.width * 0.02f * (1f - expansion)).toInt()
                outline.setRoundRect(inset, top, view.width - inset, bottom,
                    OnboardingMotion.lerp(radius, dpF(20f), expansion))
            }
        }
        addView(previewClip, LinearLayout.LayoutParams(previewWidthPx, previewHeightPx))
        val footer = LinearLayout(host).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(dp(12), 0, dp(10), 0)
            addView(label, LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f))
            addView(check, LinearLayout.LayoutParams(dp(22), dp(22)))
        }
        addView(footer, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, cardFooterHeightPx))
        setOnClickListener {
            if (!chromeReady) return@setOnClickListener
            if (!OnboardingMotion.isMotionEnabled(host)) return@setOnClickListener onTap()
            animate().cancel()
            scaleX = 0.97f
            scaleY = 0.97f
            animate().scaleX(1f).scaleY(1f).setDuration(260L).setInterpolator(DeyttUi.appleSpring).start()
            onTap()
        }
    }

    fun applyInsets(topPx: Int, bottomPx: Int) {
        topInsetPx = topPx
        bottomInsetPx = bottomPx
        applyInsetPadding()
    }

    private fun applyInsetPadding() {
        content.setPadding(dp(18), topInsetPx + dp(10), dp(18), bottomInsetPx + dp(14))
    }

    private fun rebuildPreviews() {
        classicUiSlot.removeAllViews()
        classicUiSlot.addView(
            HomePreviewRenderer.buildPreview(
                host = host,
                style = InterfaceStyle.CLASSIC,
                materialDark = true,
                snapshot = previewSnapshot,
                virtualWidth = screenW,
                virtualHeight = screenH,
                globeHostForDock = { classicStage },
                onMapSlotLaidOut = { slot, _, _ ->
                    if (companionGlobe.parent === classicStage) {
                        val rect = Rect(0, 0, slot.width, slot.height)
                        classicStage.offsetDescendantRectToMyCoords(slot, rect)
                        classicCenter = rect.exactCenterY() * previewScale
                        companionGlobe.setViewportAnchor(rect.left, rect.top, slot.width, slot.height)
                    }
                },
            ),
            LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT),
        )

        rebuildMaterialPreview()
    }

    private fun rebuildMaterialPreview() {
        materialUiSlot.removeAllViews()
        materialUiSlot.addView(
            HomePreviewRenderer.buildPreview(
                host = host,
                style = InterfaceStyle.MATERIAL,
                materialDark = selectedMaterialDark,
                snapshot = previewSnapshot,
                virtualWidth = screenW,
                virtualHeight = screenH,
                globeHostForDock = { materialStage },
                onMapSlotLaidOut = { slot, _, _ ->
                    if (primaryGlobe.parent === materialStage) {
                        val rect = Rect(0, 0, slot.width, slot.height)
                        materialStage.offsetDescendantRectToMyCoords(slot, rect)
                        materialCenter = rect.exactCenterY() * previewScale
                        primaryGlobe.setViewportAnchor(rect.left, rect.top, slot.width, slot.height)
                    }
                },
            ),
            LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT),
        )
    }

    private fun attachGlobesToPreviewStages() {
        (companionGlobe.parent as? ViewGroup)?.removeView(companionGlobe)
        companionGlobe.setBackdropStage(false)
        companionGlobe.setBackdropProgress(0f)
        companionGlobe.setOverviewMode(true)
        companionGlobe.applyPalette(false, true)
        classicStage.addView(companionGlobe, 0, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT))

        (primaryGlobe.parent as? ViewGroup)?.removeView(primaryGlobe)
        primaryGlobe.setBackdropStage(false)
        primaryGlobe.setBackdropProgress(0f)
        primaryGlobe.setOverviewMode(true)
        primaryGlobe.applyPalette(true, selectedMaterialDark)
        materialStage.addView(primaryGlobe, 0, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT))
    }

    // Keep each WebView in its final viewport. Move the card and unfold its outline around the map.
    override fun onInterceptTouchEvent(event: MotionEvent): Boolean =
        !chromeReady || super.onInterceptTouchEvent(event)

    fun playSplitTransition(animate: Boolean, onDone: () -> Unit) {
        attachGlobesToPreviewStages()
        if (!animate) {
            chromeReady = true
            onDone()
            return
        }
        val controls = listOf(heroHeading, subtitleView, backButton, schemeSection, confirmButton)
        controls.forEach { it.alpha = 0f }
        classicCardContainer.alpha = 0f
        materialCardContainer.alpha = 0f
        doOnPreDraw {
            if (!isAttachedToWindow) return@doOnPreDraw
            val origin = IntArray(2).also(this::getLocationInWindow)
            val cards = listOf(classicCardContainer, materialCardContainer)
            val positions = cards.map { card -> IntArray(2).also(card::getLocationInWindow) }
            val initialScale = width * 1.36f / previewWidthPx
            val fromClassic = selectedStyle == InterfaceStyle.CLASSIC
            val starts = longArrayOf(240L, 315L, 315L, 525L, 595L)
            splitAnimator = ValueAnimator.ofInt(0, 960).apply {
                duration = 960L
                interpolator = LinearInterpolator()
                addUpdateListener { animation ->
                    val time = (animation.animatedValue as Int).toLong()
                    fun move(start: Long, end: Long) = OnboardingMotion.EASE_MOVE.getInterpolation(
                        OnboardingMotion.segment(time, start, end))
                    val settle = move(0, 540)
                    val split = OnboardingMotion.EASE_LAYOUT.getInterpolation(OnboardingMotion.segment(time, 180, 680))
                    val arc = sin(split * PI).toFloat()
                    expansion = move(475, 880)
                    cards.forEachIndexed { index, card ->
                        val classic = index == 0
                        val cy = if (classic) classicCenter else materialCenter
                        val x = positions[index][0] - origin[0] + card.width * 0.5f
                        val y = positions[index][1] - origin[1] + cy
                        val primary = classic == fromClassic
                        val scale = OnboardingMotion.lerp(initialScale, 1.22f, settle) - 0.22f * split
                        card.pivotX = card.width * 0.5f
                        card.pivotY = cy
                        card.translationX = (width * 0.5f - x) * (1f - split)
                        card.translationY = (height * 0.14f - y) * (1f - settle) +
                            dpF(56f) * (settle - split) + arc * dpF(if (classic) -14f else 14f)
                        card.scaleX = scale
                        card.scaleY = scale
                        card.alpha = if (primary) 1f else move(230, 450)
                        card.rotation = arc * (if (classic) -5f else 5f)
                        card.invalidateOutline()
                    }
                    controls.forEachIndexed { index, view ->
                        val start = starts[index]
                        val t = move(start, start + 365L)
                        view.alpha = t
                        view.translationY = (1f - t) * dpF(if (index < 3) -18f else 32f)
                    }
                }
                addListener(object : AnimatorListenerAdapter() {
                    override fun onAnimationEnd(animation: Animator) {
                        if (splitAnimator !== animation) return
                        splitAnimator = null
                        cards.forEach { it.pivotY = it.height * 0.5f }
                        chromeReady = true
                        onDone()
                    }
                })
            }
            splitAnimator?.start()
        }
    }

    private fun selectStyle(style: InterfaceStyle, animate: Boolean) {
        if (selectedStyle == style) return
        selectedStyle = style
        onSelectionChanged(style, selectedMaterialDark)
        if (animate) {
            val targetThumb = if (!style.supportsLightScheme || selectedMaterialDark) 0f else 1f
            animateSchemeThumb(targetThumb)
        }
        applyChromeTokens()
        if (animate && OnboardingMotion.isMotionEnabled(host)) {
            val badge = if (style == InterfaceStyle.CLASSIC) classicCheck else materialCheck
            badge.animate().cancel()
            badge.scaleX = 0.45f
            badge.scaleY = 0.45f
            badge.animate().scaleX(1f).scaleY(1f).setDuration(300L).setInterpolator(checkPopInterpolator).start()
        }
    }

    private fun changeMaterialDark(dark: Boolean) {
        selectedMaterialDark = dark
        onSelectionChanged(selectedStyle, dark)
        primaryGlobe.applyPalette(true, dark)
        rebuildMaterialPreview()
        applyChromeTokens()
        animateSchemeThumb(if (dark) 0f else 1f)
        if (OnboardingMotion.isMotionEnabled(host)) {
            materialUiSlot.animate().cancel()
            materialUiSlot.alpha = 0.45f
            materialUiSlot.animate().alpha(1f).setDuration(240L).setInterpolator(OnboardingMotion.EASE_MOVE).start()
        }
    }

    private fun animateSchemeThumb(target: Float) {
        thumbAnimator?.cancel()
        if (!OnboardingMotion.isMotionEnabled(host)) {
            thumbFraction = target
            positionSchemeThumb(target)
            return
        }
        val startFraction = thumbFraction
        thumbAnimator = ValueAnimator.ofFloat(0f, 1f).apply {
            duration = 260L
            interpolator = OnboardingMotion.EASE_MOVE
            addUpdateListener { anim ->
                val p = anim.animatedValue as Float
                thumbFraction = OnboardingMotion.lerp(startFraction, target, p)
                positionSchemeThumb(thumbFraction)
                val stretch = sin(p * PI).toFloat()
                schemeThumb.scaleX = 1f + 0.08f * stretch
                schemeThumb.scaleY = 1f - 0.06f * stretch
            }
            addListener(object : AnimatorListenerAdapter() {
                override fun onAnimationEnd(animation: Animator) {
                    schemeThumb.scaleX = 1f
                    schemeThumb.scaleY = 1f
                }

                override fun onAnimationCancel(animation: Animator) {
                    schemeThumb.scaleX = 1f
                    schemeThumb.scaleY = 1f
                }
            })
            start()
        }
    }

    private fun positionSchemeThumb(fraction: Float) {
        val innerW = schemePill.width - schemePill.paddingLeft - schemePill.paddingRight
        if (innerW <= 0) return
        val halfW = innerW / 2
        val lp = schemeThumb.layoutParams as LayoutParams
        if (lp.width != halfW) {
            lp.width = halfW
            schemeThumb.layoutParams = lp
        }
        schemeThumb.translationX = halfW * fraction
    }

    private fun applyChromeTokens() {
        HomePreviewRenderer.withPreviewTokens(selectedStyle, selectedMaterialDark) {
            val isDark = selectedStyle == InterfaceStyle.CLASSIC || selectedMaterialDark
            val bg = DeyttUi.BG
            val surface = DeyttUi.SURFACE
            val line = DeyttUi.LINE
            val text = DeyttUi.TEXT
            val muted = DeyttUi.MUTED
            val accent = DeyttUi.ACTIVE
            val accentText = if (isDark) 0xFF121018.toInt() else 0xFFFFFFFF.toInt()

            setBackgroundColor(bg)
            heroHeading.setTextColor(text)
            backButton.setTextColor(muted)
            subtitleView.setTextColor(muted)
            schemeLabel.setTextColor(muted)

            // Classic integrated card
            val classicSelected = selectedStyle == InterfaceStyle.CLASSIC
            classicCardContainer.background = GradientDrawable().apply {
                setColor(0xFF0A0A0C.toInt())
                cornerRadius = dpF(20f)
            }
            classicCardContainer.foreground = GradientDrawable().apply {
                cornerRadius = dpF(20f)
                setStroke(dp(if (classicSelected) 2 else 1), if (classicSelected) accent else line)
            }
            classicLabel.setTextColor(if (classicSelected) 0xFFFFFFFF.toInt() else 0xFFF5F5F5.toInt())
            classicCheck.background = GradientDrawable().apply {
                shape = GradientDrawable.OVAL
                setColor(if (classicSelected) accent else Color.TRANSPARENT)
                if (!classicSelected) setStroke(dp(1), 0x66FFFFFF)
            }
            classicCheckIcon.visibility = if (classicSelected) View.VISIBLE else View.GONE
            classicCheckIcon.setTextColor(accentText)

            // Material 3 integrated card
            val materialSelected = selectedStyle == InterfaceStyle.MATERIAL
            val matBg = if (selectedMaterialDark) 0xFF1D1926.toInt() else 0xFFFFFFFF.toInt()
            val matText = if (selectedMaterialDark) 0xFFF3EDFC.toInt() else 0xFF282137.toInt()
            materialCardContainer.background = GradientDrawable().apply {
                setColor(matBg)
                cornerRadius = dpF(20f)
            }
            materialCardContainer.foreground = GradientDrawable().apply {
                cornerRadius = dpF(20f)
                setStroke(dp(if (materialSelected) 2 else 1), if (materialSelected) accent else line)
            }
            materialLabel.setTextColor(if (materialSelected) accent else matText)
            materialCheck.background = GradientDrawable().apply {
                shape = GradientDrawable.OVAL
                setColor(if (materialSelected) accent else Color.TRANSPARENT)
                if (!materialSelected) setStroke(dp(1), line)
            }
            materialCheckIcon.visibility = if (materialSelected) View.VISIBLE else View.GONE
            materialCheckIcon.setTextColor(accentText)

            // Color scheme pill
            val supportsLight = selectedStyle.supportsLightScheme
            val darkActive = !supportsLight || selectedMaterialDark
            schemePill.background = GradientDrawable().apply {
                setColor(surface)
                cornerRadius = dpF(25f)
                setStroke(dp(1), line)
            }
            schemeThumb.background = GradientDrawable().apply {
                setColor(accent)
                cornerRadius = dpF(21f)
            }
            darkSegment.setTextColor(if (darkActive) accentText else muted)
            lightSegment.setTextColor(if (!darkActive) accentText else muted)
            darkSegment.alpha = 1f
            lightSegment.alpha = if (supportsLight) 1f else 0.65f
            darkSegment.isEnabled = supportsLight
            lightSegment.isEnabled = supportsLight
            schemeNote.setTextColor(muted)
            schemeNote.text = if (supportsLight) {
                if (isEn) "you can change it later in settings" else "можно изменить позже в настройках"
            } else {
                if (isEn) "classic uses dark theme only" else "у classic только тёмная тема"
            }
            positionSchemeThumb(thumbFraction)

            // Confirm CTA
            confirmButton.text = when (selectedStyle) {
                InterfaceStyle.CLASSIC -> if (isEn) "choose classic →" else "выбрать classic →"
                InterfaceStyle.MATERIAL -> if (isEn) "choose material 3 →" else "выбрать material 3 →"
            }
            confirmButton.setTextColor(accentText)
            confirmButton.background = GradientDrawable().apply {
                setColor(accent)
                cornerRadius = dpF(if (selectedStyle == InterfaceStyle.MATERIAL) 29f else 18f)
            }
        }
    }

    fun playConfirmExit(bounds: RectF, onEnd: () -> Unit) {
        val classic = selectedStyle == InterfaceStyle.CLASSIC
        val chosen = if (classic) classicCardContainer else materialCardContainer
        val other = if (classic) materialCardContainer else classicCardContainer
        chosen.animate().cancel()
        other.animate().cancel()
        chosen.translationZ = dpF(10f)
        val scale = width.toFloat() / chosen.width.coerceAtLeast(1)
        val targetY = chosen.height * scale * 0.5f - bounds.centerY()
        val targetX = width * 0.5f - bounds.centerX()
        val controls = listOf(heroHeading, subtitleView, backButton, schemeSection, confirmButton)
        confirmAnimator = ValueAnimator.ofFloat(0f, 1f).apply {
            duration = 445L
            interpolator = OnboardingMotion.EASE_LAYOUT
            addUpdateListener { animation ->
                val t = animation.animatedValue as Float
                val fade = (1f - 2.5f * t).coerceAtLeast(0f)
                controls.forEach { it.alpha = fade }
                other.alpha = fade
                other.translationX = dpF(if (classic) 80f else -80f) * t
                chosen.translationX = targetX * t
                chosen.translationY = targetY * t
                chosen.scaleX = OnboardingMotion.lerp(1f, scale, t)
                chosen.scaleY = chosen.scaleX
            }
            addListener(object : AnimatorListenerAdapter() {
                override fun onAnimationEnd(animation: Animator) {
                    if (confirmAnimator !== animation) return
                    confirmAnimator = null
                    onEnd()
                }
            })
        }
        confirmAnimator?.start()
    }

    fun cancelAnimations() {
        val split = splitAnimator
        splitAnimator = null
        split?.cancel()
        thumbAnimator?.cancel()
        thumbAnimator = null
        val confirm = confirmAnimator
        confirmAnimator = null
        confirm?.cancel()
    }

    override fun onDetachedFromWindow() {
        cancelAnimations()
        super.onDetachedFromWindow()
    }
}
