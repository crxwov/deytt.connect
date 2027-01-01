package space.deytt.connect

import android.app.Activity
import android.content.res.ColorStateList
import android.graphics.Bitmap
import android.graphics.Outline
import android.graphics.Typeface
import android.text.TextUtils
import android.view.Gravity
import android.view.View
import android.view.ViewOutlineProvider
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.Space
import android.widget.TextView
import com.google.android.material.button.MaterialButton
import space.deytt.connect.AppLanguage.uiCopy

internal data class HomePreviewSnapshot(
    val flag: String,
    val title: String,
    val subtitle: String,
    val phase: VpnPhase,
    val actionText: String,
    val pingText: String,
    val speedText: String,
    val avatar: Bitmap?,
)

/**
 * Side-effect-free renderer that composes the real Home screen UI using live
 * DeyttUi components under a scoped style/theme override.
 */
internal object HomePreviewRenderer {
    inline fun <T> withPreviewTokens(style: InterfaceStyle, dark: Boolean, block: () -> T): T {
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

    fun buildSnapshot(host: MainActivity): HomePreviewSnapshot {
        val selected = host.getCachedSelectedRoute()
        val routes = host.getCachedRouteCatalog()
        val matched = routes.firstOrNull { it.id == selected.id }
        val isEn = AppLanguage.current(host) == AppLanguage.EN
        val rawTitle = host.tunnelConnectionCoordinator.selectedExitLabel(selected)
        val hasFlag = rawTitle.isNotEmpty() && rawTitle.codePointAt(0) in 0x1F1E6..0x1F1FF
        val flag = if (hasFlag) rawTitle.substringBefore(' ') else matched?.flag.orEmpty()
        val title = (if (hasFlag) rawTitle.substringAfter(' ') else rawTitle)
            .ifBlank { if (isEn) "auto-select" else "автоподбор" }
            .lowercase()
        val subtitle = selected.subtitle.ifBlank {
            if (isEn) "auto" else "авто"
        }.lowercase()
        val phase = host.tunnelConnectionCoordinator.renderedPhase
        val actionText = when (phase) {
            VpnPhase.CONNECTED -> if (isEn) "connected" else "подключено"
            VpnPhase.STARTING, VpnPhase.CHECKING -> if (isEn) "connecting…" else "подключаем…"
            VpnPhase.STOPPING -> if (isEn) "disconnecting…" else "отключаем…"
            VpnPhase.ERROR -> if (isEn) "retry" else "повторить"
            VpnPhase.IDLE -> if (isEn) "connect" else "подключить"
        }
        val stripReady = host.homeMetricsCoordinator.isQualityStripInitialized()
        val pingText = if (stripReady) {
            host.homeMetricsCoordinator.latencyText.text?.toString()?.takeIf { it.isNotBlank() } ?: "—"
        } else "—"
        val speedText = if (stripReady) {
            host.homeMetricsCoordinator.downloadText.text?.toString()?.takeIf { it.isNotBlank() } ?: "—"
        } else "—"
        return HomePreviewSnapshot(
            flag = flag,
            title = title,
            subtitle = subtitle,
            phase = phase,
            actionText = actionText,
            pingText = pingText,
            speedText = speedText,
            avatar = TelegramIdentityCache.avatar,
        )
    }

    fun buildPreview(
        host: Activity,
        style: InterfaceStyle,
        materialDark: Boolean,
        snapshot: HomePreviewSnapshot,
        virtualWidth: Int,
        virtualHeight: Int,
        globeHostForDock: () -> View,
        onMapSlotLaidOut: (slot: View, stageWidth: Int, stageHeight: Int) -> Unit,
    ): View = withPreviewTokens(style, materialDark) {
        val density = host.resources.displayMetrics.density
        fun dp(v: Int): Int = (v * density).toInt()
        val isEn = AppLanguage.current(host) == AppLanguage.EN
        val classic = style == InterfaceStyle.CLASSIC
        val material = style == InterfaceStyle.MATERIAL

        val outer = FrameLayout(host).apply {
            background = android.graphics.drawable.ColorDrawable(android.graphics.Color.TRANSPARENT)
            isClickable = false
            isFocusable = false
        }

        val column = LinearLayout(host).apply {
            orientation = LinearLayout.VERTICAL
            val dockBottom = dp(8)
            val barHeight = dp(if (material) 68 else LiquidGlassDock.HEIGHT_DP)
            setPadding(dp(20), dp(42), dp(20), barHeight + dockBottom + dp(24))
        }

        // Real top header: ./connect + avatar
        val header = LinearLayout(host).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            addView(
                with(DeyttUi) {
                    if (material) host.connectWordmark(18f) else host.displayText("./connect", 18f)
                },
                LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f),
            )
            if (snapshot.avatar != null) {
                addView(
                    ImageView(host).apply {
                        setImageBitmap(snapshot.avatar)
                        scaleType = ImageView.ScaleType.CENTER_CROP
                        clipToOutline = true
                        outlineProvider = object : ViewOutlineProvider() {
                            override fun getOutline(v: View, outline: Outline) {
                                outline.setOval(0, 0, v.width, v.height)
                            }
                        }
                    },
                    LinearLayout.LayoutParams(dp(34), dp(34)),
                )
            } else {
                val fallback = FrameLayout(host).apply {
                    background = android.graphics.drawable.GradientDrawable().apply {
                        shape = android.graphics.drawable.GradientDrawable.OVAL
                        setColor(DeyttUi.CARD_FILL)
                        setStroke(dp(1), DeyttUi.LINE)
                    }
                    addView(
                        with(DeyttUi) { host.text("•", 18f, DeyttUi.MUTED, Typeface.BOLD) }.apply {
                            gravity = Gravity.CENTER
                        },
                        FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.MATCH_PARENT),
                    )
                }
                addView(fallback, LinearLayout.LayoutParams(dp(34), dp(34)))
            }
        }
        column.addView(header)

        // Transparent window for the live WebGL2 RouteGlobeView behind it
        val mapSlot = FrameLayout(host).apply {
            minimumHeight = dp(128)
            addOnLayoutChangeListener { v, _, _, _, _, _, _, _, _ ->
                if (v.width > 0 && v.height > 0) {
                    onMapSlotLaidOut(v, virtualWidth, virtualHeight)
                }
            }
        }
        column.addView(mapSlot, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, 0, 1f))

        // Real route heading
        val routeHeading = LinearLayout(host).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL or Gravity.START
            minimumHeight = dp(62)
        }
        val destinationBadge = FrameLayout(host).apply {
            background = if (material) PetalBadge() else with(DeyttUi) { host.rounded(DeyttUi.ROW_FILL, 14f) }
        }
        if (snapshot.flag.isNotBlank()) {
            destinationBadge.addView(
                with(DeyttUi) { host.text(snapshot.flag, 22f) }.apply { gravity = Gravity.CENTER },
                FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.MATCH_PARENT, Gravity.CENTER),
            )
        } else {
            destinationBadge.addView(
                ImageView(host).apply {
                    setImageResource(if (material) R.drawable.ms_public else R.drawable.ic_route)
                    imageTintList = ColorStateList.valueOf(DeyttUi.TEXT)
                },
                FrameLayout.LayoutParams(dp(22), dp(22), Gravity.CENTER),
            )
        }
        routeHeading.addView(destinationBadge, LinearLayout.LayoutParams(dp(48), dp(48)).apply { marginEnd = dp(12) })
        routeHeading.addView(
            LinearLayout(host).apply {
                orientation = LinearLayout.VERTICAL
                gravity = Gravity.START
                addView(
                    with(DeyttUi) { host.displayText(snapshot.title, 23f) }.apply {
                        maxLines = 2
                        ellipsize = TextUtils.TruncateAt.END
                    },
                )
                addView(
                    with(DeyttUi) { host.mono(snapshot.subtitle, 11f, DeyttUi.MUTED) }.apply {
                        setPadding(0, dp(4), 0, 0)
                    },
                )
            },
            LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f),
        )
        if (!classic) {
            routeHeading.setPadding(dp(12), dp(10), dp(14), dp(10))
            routeHeading.background = with(DeyttUi) { host.rounded(DeyttUi.ROW_FILL, 32f) }
            if (material) {
                routeHeading.addView(
                    RouteWave(host).also { it.showPhase(snapshot.phase) },
                    LinearLayout.LayoutParams(dp(54), dp(32)).apply { marginEnd = dp(12) },
                )
            }
            routeHeading.addView(with(DeyttUi) { host.text("›", 26f, DeyttUi.ACTIVE) })
        }
        column.addView(routeHeading)
        column.addView(with(DeyttUi) { spacer(12, host) })

        // Real metrics strip
        val metrics = LinearLayout(host).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(0, dp(2), 0, dp(2))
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
                        background = with(DeyttUi) { host.rounded(fill, 26f) }
                    }
                    addView(with(DeyttUi) { host.text(label, 11f, DeyttUi.MUTED) })
                    val valueColor = if (isPing && value.firstOrNull()?.isDigit() == true) DeyttUi.MINT else DeyttUi.TEXT
                    addView(
                        with(DeyttUi) { host.text(value, 20f, valueColor, Typeface.BOLD) }.apply {
                            minHeight = dp(29)
                            fontFeatureSettings = "tnum"
                            gravity = Gravity.START or Gravity.CENTER_VERTICAL
                            maxLines = 1
                            ellipsize = TextUtils.TruncateAt.END
                        },
                        LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT).apply {
                            topMargin = dp(2)
                        },
                    )
                }
            addView(metricCell(if (isEn) "ping" else "пинг", snapshot.pingText, true), LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f))
            if (material) {
                addView(Space(host), LinearLayout.LayoutParams(dp(8), 1))
            } else {
                addView(View(host).apply { setBackgroundColor(DeyttUi.LINE) }, LinearLayout.LayoutParams(dp(1), dp(44)))
            }
            addView(metricCell(if (isEn) "speed" else "скорость", snapshot.speedText, false), LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f))
        }

        // Real connect button
        val action: TextView = if (material) {
            ExpressiveConnectButton(host).apply {
                text = snapshot.actionText
                isAllCaps = false
                insetTop = 0
                insetBottom = 0
                setIconResource(R.drawable.ms_power_settings_new)
                iconGravity = MaterialButton.ICON_GRAVITY_TEXT_START
                showPhase(snapshot.phase)
            }
        } else {
            with(DeyttUi) {
                host.button(snapshot.actionText).apply {
                    textSize = 15f
                    background = host.connectionSurface(snapshot.phase)
                    setTextColor(if (snapshot.phase == VpnPhase.IDLE) 0xFF0A0A0A.toInt() else DeyttUi.TEXT)
                }
            }
        }
        action.isClickable = false
        action.isFocusable = false

        if (material) {
            val controls = LinearLayout(host).apply {
                orientation = LinearLayout.HORIZONTAL
                addView(action, LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.MATCH_PARENT, 1f))
                val syncBtn = FrameLayout(host).apply {
                    background = with(DeyttUi) {
                        host.rounded(if (DeyttUi.materialDark) 0xFF64365C.toInt() else 0xFFF9CFF3.toInt(), 23f)
                    }
                    addView(
                        ImageView(host).apply {
                            setImageResource(R.drawable.ic_sync)
                            setColorFilter(if (DeyttUi.materialDark) 0xFFFFD6F6.toInt() else 0xFF62265C.toInt())
                        },
                        FrameLayout.LayoutParams(dp(24), dp(24), Gravity.CENTER),
                    )
                }
                addView(syncBtn, LinearLayout.LayoutParams(dp(68), LinearLayout.LayoutParams.MATCH_PARENT).apply { marginStart = dp(8) })
            }
            column.addView(controls, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, dp(68)))
            column.addView(with(DeyttUi) { spacer(12, host) })
            column.addView(metrics)
        } else {
            column.addView(action, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, dp(56)))
            column.addView(with(DeyttUi) { spacer(12, host) })
            column.addView(metrics)
            column.addView(
                with(DeyttUi) {
                    host.button(host.uiCopy(if (isEn) "refresh measurement" else "обновить замер"), secondary = true).apply {
                        background = null
                        setTextColor(DeyttUi.MUTED)
                        textSize = 13f
                        isClickable = false
                        isFocusable = false
                        host.getDrawable(R.drawable.ic_sync)?.mutate()?.let { icon ->
                            icon.setBounds(0, 0, dp(16), dp(16))
                            icon.setTint(DeyttUi.MUTED)
                            setCompoundDrawablesRelative(icon, null, null, null)
                            compoundDrawablePadding = dp(7)
                        }
                    }
                },
                LinearLayout.LayoutParams(LinearLayout.LayoutParams.WRAP_CONTENT, dp(48)).apply {
                    gravity = Gravity.CENTER_HORIZONTAL
                },
            )
        }

        outer.addView(column, FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.MATCH_PARENT))

        // Real bottom navigation dock
        val dockSide = dp(16)
        val dockBottomGap = dp(8)
        val barHeight = dp(if (material) 68 else LiquidGlassDock.HEIGHT_DP)
        val nav: View = if (classic) {
            LiquidGlassDock(host, 0, globeHostForDock, {}, useRefraction = false)
        } else {
            StyledNavigation(host, 0, {})
        }
        nav.isClickable = false
        nav.isFocusable = false
        val dockWidth = if (classic) dp(256) else minOf(dp(300), virtualWidth - 2 * dockSide)
        val dockWrapper = FrameLayout(host).apply {
            setPadding(dockSide, 0, dockSide, dockBottomGap)
            addView(nav, FrameLayout.LayoutParams(dockWidth, barHeight, Gravity.CENTER_HORIZONTAL or Gravity.BOTTOM))
        }
        outer.addView(dockWrapper, FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, barHeight + dockBottomGap, Gravity.BOTTOM))

        outer
    }
}
