package space.deytt.connect

import android.animation.Animator
import android.animation.AnimatorListenerAdapter
import android.animation.ValueAnimator
import android.app.Activity
import android.graphics.Color
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.text.SpannableString
import android.text.Spanned
import android.text.style.ForegroundColorSpan
import android.view.Gravity
import android.view.View
import android.view.animation.PathInterpolator
import android.widget.FrameLayout
import android.widget.LinearLayout
import android.widget.Space
import android.widget.TextView
import kotlin.math.PI
import kotlin.math.sin

/**
 * Scene 3: Preview adding the user's approximate point on the live globe.
 * Uses strictly demo coordinates until the user explicitly accepts.
 */
internal class LocationSceneView(
    private val host: Activity,
    private val style: InterfaceStyle,
    private val materialDark: Boolean,
    initialWithPoint: Boolean,
    private val onPreviewToggle: (withPoint: Boolean) -> Unit,
    private val onAccept: () -> Unit,
    private val onDecline: () -> Unit,
) : FrameLayout(host) {

    private val density = resources.displayMetrics.density
    private fun dp(v: Int): Int = (v * density).toInt()
    private fun dpF(v: Float): Float = v * density
    private val isEn = AppLanguage.current(host) == AppLanguage.EN

    private val isDark = style == InterfaceStyle.CLASSIC || materialDark
    private val palette = HomePreviewRenderer.withPreviewTokens(style, materialDark) {
        intArrayOf(
            DeyttUi.BG,
            DeyttUi.SURFACE,
            DeyttUi.LINE,
            DeyttUi.TEXT,
            DeyttUi.MUTED,
            DeyttUi.ACTIVE,
            if (isDark) 0xFF121018.toInt() else 0xFFFFFFFF.toInt(),
        )
    }
    private val bgColor: Int = palette[0]
    private val surfaceColor: Int = palette[1]
    private val lineColor: Int = palette[2]
    private val textColor: Int = palette[3]
    private val mutedColor: Int = palette[4]
    private val accentColor: Int = palette[5]
    private val accentTextColor: Int = palette[6]

    private var leaving = false
    private var withPoint = initialWithPoint
    private val toggleContainer: FrameLayout
    private val toggleThumb: View
    private val withPointLabel: TextView
    private val withoutPointLabel: TextView
    private val bottomPanel: LinearLayout
    private val exampleChip: TextView
    private val headingView: TextView
    private val bodyPrimary: TextView
    private val bodySecondary: TextView
    private val acceptButton: TextView
    private val declineButton: TextView
    private var thumbAnimator: ValueAnimator? = null
    private var thumbFraction = if (initialWithPoint) 0f else 1f
    private val springOvershoot = PathInterpolator(0.16f, 1.04f, 0.3f, 1f)

    val globeZoneBottomRatio: Float = 0.50f

    init {
        clipChildren = false
        clipToPadding = false
        setBackgroundColor(Color.TRANSPARENT)

        // Subtle label above the lower boundary of the globe
        exampleChip = TextView(host).apply {
            text = if (isEn) "example · no IP request" else "пример · без запроса ip"
            textSize = 11.5f
            typeface = with(DeyttUi) { host.typeface(DeyttUi.FontFamily.JETBRAINS_MONO, 500) }
            setTextColor(mutedColor)
            setPadding(dp(12), dp(6), dp(12), dp(6))
            background = GradientDrawable().apply {
                setColor(if (isDark) 0xCC181520.toInt() else 0xE6FFFFFF.toInt())
                cornerRadius = dpF(16f)
                setStroke(dp(1), lineColor)
            }
            gravity = Gravity.CENTER
            includeFontPadding = false
        }

        // Bottom content container sitting directly beneath the globe edge
        bottomPanel = LinearLayout(host).apply {
            orientation = LinearLayout.VERTICAL
            clipChildren = false
            clipToPadding = false
            setBackgroundColor(bgColor)
            setPadding(dp(22), 0, dp(22), dp(24))
        }

        // Segmented toggle [ с точкой | без точки ] matching primary button width
        toggleContainer = FrameLayout(host).apply {
            background = GradientDrawable().apply {
                setColor(surfaceColor)
                cornerRadius = dpF(26f)
                setStroke(dp(1), lineColor)
            }
            setPadding(dp(4), dp(4), dp(4), dp(4))
        }
        toggleThumb = View(host).apply {
            background = GradientDrawable().apply {
                setColor(accentColor)
                cornerRadius = dpF(22f)
            }
        }
        toggleContainer.addView(toggleThumb, LayoutParams(0, LayoutParams.MATCH_PARENT))

        val labelRow = LinearLayout(host).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
        }
        withPointLabel = TextView(host).apply {
            text = if (isEn) "with point" else "с точкой"
            textSize = 13.5f
            typeface = with(DeyttUi) { host.typeface(DeyttUi.FontFamily.INTER_TIGHT, 650) }
            gravity = Gravity.CENTER
            includeFontPadding = false
            isClickable = true
            isFocusable = true
            setOnClickListener { setPreviewWithPoint(true, animate = true) }
        }
        withoutPointLabel = TextView(host).apply {
            text = if (isEn) "without point" else "без точки"
            textSize = 13.5f
            typeface = with(DeyttUi) { host.typeface(DeyttUi.FontFamily.INTER_TIGHT, 650) }
            gravity = Gravity.CENTER
            includeFontPadding = false
            isClickable = true
            isFocusable = true
            setOnClickListener { setPreviewWithPoint(false, animate = true) }
        }
        labelRow.addView(withPointLabel, LinearLayout.LayoutParams(0, LayoutParams.MATCH_PARENT, 1f))
        labelRow.addView(withoutPointLabel, LinearLayout.LayoutParams(0, LayoutParams.MATCH_PARENT, 1f))
        toggleContainer.addView(labelRow, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT))
        toggleContainer.addOnLayoutChangeListener { _, _, _, _, _, _, _, _, _ ->
            positionThumb(thumbFraction)
        }

        // Heading with accented second phrase
        val fullHeading = if (isEn) "add your point?" else "добавить свою точку?"
        val accentPart = if (isEn) "your point?" else "свою точку?"
        val spannable = SpannableString(fullHeading).apply {
            val start = fullHeading.indexOf(accentPart)
            if (start >= 0) {
                setSpan(
                    ForegroundColorSpan(accentColor),
                    start,
                    start + accentPart.length,
                    Spanned.SPAN_EXCLUSIVE_EXCLUSIVE,
                )
            }
        }
        headingView = TextView(host).apply {
            text = spannable
            textSize = 26f
            typeface = with(DeyttUi) { host.typeface(DeyttUi.FontFamily.UNBOUNDED, 700) }
            setTextColor(textColor)
            letterSpacing = -0.03f
            setLineSpacing(dpF(2f), 1f)
            includeFontPadding = false
        }

        bodyPrimary = TextView(host).apply {
            text = if (isEn) {
                "we'll show the route from you to the server right on the globe."
            } else {
                "покажем красивый маршрут от тебя до сервера прямо на глобусе."
            }
            textSize = 15.5f
            typeface = with(DeyttUi) { host.typeface(DeyttUi.FontFamily.INTER_TIGHT, 500) }
            setTextColor(textColor)
            setLineSpacing(dpF(4f), 1f)
        }

        bodySecondary = TextView(host).apply {
            text = if (isEn) {
                "IPinfo detects region by IP, without GPS. the app keeps it in memory until closed."
            } else {
                "IPinfo определит регион по IP, без GPS. приложение хранит регион в памяти устройства до закрытия."
            }
            textSize = 13f
            typeface = with(DeyttUi) { host.typeface(DeyttUi.FontFamily.INTER_TIGHT, 450) }
            setTextColor(mutedColor)
            setLineSpacing(dpF(3.5f), 1f)
        }

        acceptButton = TextView(host).apply {
            textSize = 15.5f
            typeface = with(DeyttUi) { host.typeface(DeyttUi.FontFamily.INTER_TIGHT, 700) }
            setTextColor(accentTextColor)
            gravity = Gravity.CENTER
            includeFontPadding = false
            isClickable = true
            isFocusable = true
            background = GradientDrawable().apply {
                setColor(accentColor)
                cornerRadius = dpF(if (style == InterfaceStyle.MATERIAL) 29f else 18f)
            }
            with(DeyttUi) { host.pressFeedback(this@apply, 0.975f) }
            setOnClickListener { choose(withPoint) }
        }

        declineButton = TextView(host).apply {
            textSize = 14.5f
            typeface = with(DeyttUi) { host.typeface(DeyttUi.FontFamily.INTER_TIGHT, 550) }
            setTextColor(mutedColor)
            gravity = Gravity.CENTER
            minHeight = dp(48)
            isClickable = true
            isFocusable = true
            background = null
            setOnClickListener { choose(!withPoint) }
        }

        bottomPanel.addView(toggleContainer, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, dp(52)))
        bottomPanel.addView(Space(host), LinearLayout.LayoutParams(0, dp(22)))
        bottomPanel.addView(headingView, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT))
        bottomPanel.addView(Space(host), LinearLayout.LayoutParams(0, dp(10)))
        bottomPanel.addView(bodyPrimary, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT))
        bottomPanel.addView(Space(host), LinearLayout.LayoutParams(0, dp(8)))
        bottomPanel.addView(bodySecondary, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT))
        bottomPanel.addView(Space(host), LinearLayout.LayoutParams(0, dp(22)))
        bottomPanel.addView(acceptButton, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, dp(58)))
        bottomPanel.addView(Space(host), LinearLayout.LayoutParams(0, dp(4)))
        bottomPanel.addView(declineButton, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, dp(48)))

        // Add bottom panel anchored to bottom ~50% height; exampleChip hovers just above toggle
        addView(bottomPanel, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT, Gravity.BOTTOM))
        addView(exampleChip, LayoutParams(LayoutParams.WRAP_CONTENT, LayoutParams.WRAP_CONTENT, Gravity.CENTER_HORIZONTAL or Gravity.TOP))

        updateToggleColors()
    }

    fun applyBottomInset(bottomPx: Int, topPx: Int, totalHeight: Int) {
        bottomPanel.setPadding(dp(22), 0, dp(22), bottomPx + dp(14))
        bottomPanel.post {
            val panelTop = if (bottomPanel.top > 0) bottomPanel.top else (totalHeight * globeZoneBottomRatio).toInt()
            val chipLp = exampleChip.layoutParams as LayoutParams
            val chipTop = (panelTop - dp(46)).coerceAtLeast(topPx + dp(12))
            if (chipLp.topMargin != chipTop) {
                chipLp.topMargin = chipTop
                exampleChip.layoutParams = chipLp
            }
        }
    }

    private fun positionThumb(fraction: Float) {
        val innerW = toggleContainer.width - toggleContainer.paddingLeft - toggleContainer.paddingRight
        if (innerW <= 0) return
        val halfW = innerW / 2
        val lp = toggleThumb.layoutParams as LayoutParams
        if (lp.width != halfW) {
            lp.width = halfW
            toggleThumb.layoutParams = lp
        }
        toggleThumb.translationX = halfW * fraction
    }

    private fun choose(enabled: Boolean) {
        if (leaving) return
        leaving = true
        if (enabled) onAccept() else onDecline()
    }

    private fun updateToggleColors() {
        val yes = if (isEn) "add point" else "добавить точку"
        val no = if (isEn) "continue without point" else "продолжить без точки"
        acceptButton.text = if (withPoint) yes else no
        declineButton.text = if (withPoint) no else yes
        withPointLabel.setTextColor(if (withPoint) accentTextColor else mutedColor)
        withoutPointLabel.setTextColor(if (!withPoint) accentTextColor else mutedColor)
    }

    fun setPreviewWithPoint(enabled: Boolean, animate: Boolean) {
        if (leaving || withPoint == enabled) return
        withPoint = enabled
        updateToggleColors()
        onPreviewToggle(enabled)
        thumbAnimator?.cancel()
        val target = if (enabled) 0f else 1f
        if (!animate || !OnboardingMotion.isMotionEnabled(host)) {
            thumbFraction = target
            positionThumb(target)
            return
        }
        val startFraction = thumbFraction
        thumbAnimator = ValueAnimator.ofFloat(0f, 1f).apply {
            duration = 280L
            interpolator = OnboardingMotion.EASE_MOVE
            addUpdateListener { anim ->
                val p = anim.animatedValue as Float
                thumbFraction = OnboardingMotion.lerp(startFraction, target, p)
                positionThumb(thumbFraction)
                val stretch = sin(p * PI).toFloat()
                toggleThumb.scaleX = 1f + 0.08f * stretch
                toggleThumb.scaleY = 1f - 0.06f * stretch
            }
            addListener(object : AnimatorListenerAdapter() {
                override fun onAnimationEnd(animation: Animator) {
                    toggleThumb.scaleX = 1f
                    toggleThumb.scaleY = 1f
                }

                override fun onAnimationCancel(animation: Animator) {
                    toggleThumb.scaleX = 1f
                    toggleThumb.scaleY = 1f
                }
            })
            start()
        }
    }

    fun playEntrance(animate: Boolean) {
        val items = listOf(exampleChip, toggleContainer, headingView, bodyPrimary, bodySecondary, acceptButton, declineButton)
        if (!animate) {
            items.forEach {
                it.alpha = 1f
                it.translationY = 0f
                it.scaleX = 1f
                it.scaleY = 1f
            }
            bottomPanel.alpha = 1f
            bottomPanel.translationY = 0f
            return
        }
        items.forEachIndexed { index, item ->
            item.alpha = 0f
            item.translationY = dpF(18f + index * 2f)
            val scale = if (item === acceptButton || item === toggleContainer) 0.94f else 1f
            item.scaleX = scale
            item.scaleY = scale
            item.animate().alpha(1f).translationY(0f).scaleX(1f).scaleY(1f)
                .setStartDelay(index * 28L).setDuration(360L)
                .setInterpolator(if (scale < 1f) springOvershoot else OnboardingMotion.EASE_APPEAR).start()
        }
    }

    fun playExit(animate: Boolean, onEnd: () -> Unit) {
        if (!animate) return onEnd()
        animate().alpha(0f).translationY(dpF(32f)).setDuration(185L)
            .setInterpolator(OnboardingMotion.EASE_EXIT).withEndAction(onEnd).start()
    }

    override fun onDetachedFromWindow() {
        thumbAnimator?.cancel()
        super.onDetachedFromWindow()
    }

    companion object {
        fun demoOrigin(context: android.content.Context): IpNetworkLocation = IpNetworkLocation(
            latitude = 55.7558,
            longitude = 37.6173,
            city = if (AppLanguage.current(context) == AppLanguage.EN) "your region" else "твой регион",
            region = "",
            countryCode = "RU",
            custom = true,
        )
    }
}
