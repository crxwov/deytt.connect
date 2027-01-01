package space.deytt.connect

import android.animation.Animator
import android.animation.AnimatorListenerAdapter
import android.animation.ValueAnimator
import android.app.Activity
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.Path
import android.graphics.RectF
import android.os.Build
import android.text.SpannableString
import android.text.Spanned
import android.text.style.ForegroundColorSpan
import android.view.Gravity
import android.view.MotionEvent
import android.view.View
import android.view.ViewTreeObserver
import android.widget.FrameLayout
import android.widget.LinearLayout
import android.widget.Space
import android.widget.TextView
import androidx.core.view.doOnPreDraw

/**
 * Scene 6: Dims the REAL MainActivity Home screen with a crisp spotlight cutout
 * around the REAL connect button. Tapping the spotlight triggers real auto-select
 * VPN connection, then confetti fires from the button edges and the scrim fades away.
 */
internal class FirstConnectionSpotlightView(
    private val host: Activity,
    private val style: InterfaceStyle,
    private val materialDark: Boolean,
    private val getTargetButton: () -> View?,
    private val onBackTap: () -> Unit = {},
    private val onConnectTap: () -> Unit,
    private val onOpenSetupTap: () -> Unit,
    private val onSkipToHomeTap: () -> Unit,
) : FrameLayout(host) {

    private val density = resources.displayMetrics.density
    private fun dp(v: Int): Int = (v * density).toInt()
    private fun dpF(v: Float): Float = v * density
    private val isEn = AppLanguage.current(host) == AppLanguage.EN
    private val isMaterial = style == InterfaceStyle.MATERIAL

    private val scrimColor = if (isMaterial && !materialDark) 0xCC120E1D.toInt() else 0xCC07060A.toInt()
    private val accentColor = if (isMaterial && !materialDark) 0xFFD4C2FF.toInt() else HomePreviewRenderer.withPreviewTokens(style, materialDark) { DeyttUi.ACTIVE }
    private val textOnScrim = 0xFFFAF8FF.toInt()
    private val mutedOnScrim = 0xFFD2CAE0.toInt()

    private val headerShade = android.graphics.drawable.GradientDrawable(
        android.graphics.drawable.GradientDrawable.Orientation.TOP_BOTTOM,
        intArrayOf(0xFF0D0B13.toInt(), 0xFF0D0B13.toInt(), 0x000D0B13),
    )
    private val cutoutRect = RectF()
    private val animatedCutoutRect = RectF()
    private val cutoutPath = Path()
    private val pulseRect = RectF()
    private val pulsePaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        this.style = Paint.Style.STROKE
        strokeWidth = dpF(2.2f)
        color = accentColor
    }
    private val scrimPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        this.style = Paint.Style.FILL
        color = scrimColor
    }
    private val outlinePaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        this.style = Paint.Style.STROKE
        strokeWidth = dpF(1.5f)
        color = Color.argb(160, Color.red(accentColor), Color.green(accentColor), Color.blue(accentColor))
    }

    private val backButton: TextView
    private val promptPanel: LinearLayout
    private val headingView: TextView
    private val descriptionView: TextView
    private val errorPanel: LinearLayout
    private val errorText: TextView
    private val openSetupButton: TextView
    private val skipButton: TextView

    private var pulseFraction = 0f
    private var pulseAlpha = 0f
    private var pulseAnimator: ValueAnimator? = null
    private var irisScale = 1f
    private var scrimAlphaFactor = 1f
    private var irisAnimator: ValueAnimator? = null
    private var pulsesStarted = false
    private var pressedInside = false
    private var interactionEnabled = true
    private var layoutObserver: ViewTreeObserver.OnGlobalLayoutListener? = null

    init {
        setWillNotDraw(false)
        clipChildren = false
        clipToPadding = false
        isClickable = true
        isFocusable = true
        contentDescription = if (isEn) "connect" else "подключиться"

        backButton = TextView(host).apply {
            text = "←"
            textSize = 20f
            typeface = with(DeyttUi) { host.typeface(DeyttUi.FontFamily.INTER_TIGHT, 600) }
            setTextColor(textOnScrim)
            gravity = Gravity.CENTER
            contentDescription = if (isEn) "back" else "назад"
            isClickable = true
            isFocusable = true
            setOnClickListener { onBackTap() }
        }
        addView(backButton, LayoutParams(dp(48), dp(48), Gravity.TOP or Gravity.START).apply {
            leftMargin = dp(12)
            topMargin = dp(24)
        })

        promptPanel = LinearLayout(host).apply {
            orientation = LinearLayout.VERTICAL
            gravity = Gravity.CENTER_HORIZONTAL
            setPadding(dp(20), dp(14), dp(20), dp(14))
            background = android.graphics.drawable.GradientDrawable().apply {
                setColor(0xFF14111D.toInt())
                cornerRadius = dpF(20f)
                setStroke(dp(1), 0x33FFFFFF)
            }
        }

        val fullHeading = if (isEn) "first connection" else "первое подключение"
        val accentPart = if (isEn) "connection" else "подключение"
        val span = SpannableString(fullHeading).apply {
            val idx = fullHeading.indexOf(accentPart)
            if (idx >= 0) {
                setSpan(ForegroundColorSpan(accentColor), idx, idx + accentPart.length, Spanned.SPAN_EXCLUSIVE_EXCLUSIVE)
            }
        }
        headingView = TextView(host).apply {
            text = span
            textSize = 22f
            typeface = with(DeyttUi) { host.typeface(DeyttUi.FontFamily.UNBOUNDED, 700) }
            setTextColor(textOnScrim)
            gravity = Gravity.CENTER
            letterSpacing = -0.025f
            includeFontPadding = false
        }

        descriptionView = TextView(host).apply {
            text = if (isEn) {
                "tap connect to automatically pick a server."
            } else {
                "нажми на кнопку, и мы подберём сервер."
            }
            textSize = 14f
            typeface = with(DeyttUi) { host.typeface(DeyttUi.FontFamily.INTER_TIGHT, 500) }
            setTextColor(mutedOnScrim)
            gravity = Gravity.CENTER
            setLineSpacing(dpF(3f), 1f)
        }

        promptPanel.addView(headingView, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT))
        promptPanel.addView(Space(host), LinearLayout.LayoutParams(0, dp(8)))
        promptPanel.addView(descriptionView, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT))
        addView(promptPanel, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT, Gravity.TOP).apply {
            leftMargin = dp(22)
            rightMargin = dp(22)
        })

        errorPanel = LinearLayout(host).apply {
            orientation = LinearLayout.VERTICAL
            gravity = Gravity.CENTER_HORIZONTAL
            setPadding(dp(24), 0, dp(24), 0)
            visibility = View.GONE
        }
        errorText = TextView(host).apply {
            textSize = 13f
            typeface = with(DeyttUi) { host.typeface(DeyttUi.FontFamily.INTER_TIGHT, 550) }
            setTextColor(0xFFFF9AA5.toInt())
            gravity = Gravity.CENTER
            setLineSpacing(dpF(2f), 1f)
        }
        val actionsRow = LinearLayout(host).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER
        }
        openSetupButton = TextView(host).apply {
            text = if (isEn) "add subscription" else "подключить подписку"
            textSize = 13.5f
            typeface = with(DeyttUi) { host.typeface(DeyttUi.FontFamily.INTER_TIGHT, 650) }
            setTextColor(accentColor)
            gravity = Gravity.CENTER
            minHeight = dp(48)
            setPadding(dp(12), dp(6), dp(12), dp(6))
            visibility = View.GONE
            setOnClickListener { onOpenSetupTap() }
        }
        skipButton = TextView(host).apply {
            text = if (isEn) "open app" else "перейти в приложение"
            textSize = 13.5f
            typeface = with(DeyttUi) { host.typeface(DeyttUi.FontFamily.INTER_TIGHT, 550) }
            setTextColor(mutedOnScrim)
            gravity = Gravity.CENTER
            minHeight = dp(48)
            setPadding(dp(12), dp(6), dp(12), dp(6))
            setOnClickListener { onSkipToHomeTap() }
        }
        actionsRow.addView(openSetupButton)
        addView(skipButton, LayoutParams(LayoutParams.WRAP_CONTENT, dp(48), Gravity.TOP or Gravity.END))
        errorPanel.addView(errorText)
        errorPanel.addView(actionsRow)
        addView(errorPanel, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT, Gravity.TOP))

        val observer = ViewTreeObserver.OnGlobalLayoutListener {
            if (updateTargetRect()) {
                positionOverlayLabels()
                invalidate()
            }
        }
        layoutObserver = observer
        viewTreeObserver.addOnGlobalLayoutListener(observer)
    }

    fun applyInsets(topPx: Int, bottomPx: Int) {
        val bl = backButton.layoutParams as LayoutParams
        bl.topMargin = topPx + dp(8)
        backButton.layoutParams = bl
        skipButton.layoutParams = (skipButton.layoutParams as LayoutParams).apply {
            topMargin = bl.topMargin
            rightMargin = dp(12)
        }
        updateTargetRect()
        positionOverlayLabels()
    }

    private fun updateTargetRect(): Boolean {
        val target = getTargetButton() ?: return false
        if (!target.isAttachedToWindow || target.width <= 0 || target.height <= 0) return false
        val tLoc = IntArray(2).also(target::getLocationInWindow)
        val myLoc = IntArray(2).also(this::getLocationInWindow)
        val pad = dpF(6f)
        val newL = (tLoc[0] - myLoc[0]) - pad
        val newT = (tLoc[1] - myLoc[1]) - pad
        val newR = newL + target.width + pad * 2f
        val newB = newT + target.height + pad * 2f
        val changed = cutoutRect.left != newL || cutoutRect.top != newT || cutoutRect.right != newR || cutoutRect.bottom != newB
        if (changed) {
            cutoutRect.set(newL, newT, newR, newB)
        }
        return changed
    }

    private fun positionOverlayLabels() {
        if (cutoutRect.isEmpty) return
        promptPanel.measure(
            MeasureSpec.makeMeasureSpec((width - dp(44)).coerceAtLeast(1), MeasureSpec.EXACTLY),
            MeasureSpec.makeMeasureSpec(height.coerceAtLeast(1), MeasureSpec.AT_MOST),
        )
        val lp = promptPanel.layoutParams as LayoutParams
        val targetTop = (cutoutRect.top - promptPanel.measuredHeight - dp(96)).toInt().coerceAtLeast(dp(72))
        if (lp.topMargin != targetTop) {
            lp.topMargin = targetTop
            promptPanel.layoutParams = lp
        }
        val ep = errorPanel.layoutParams as LayoutParams
        val errorTop = (cutoutRect.bottom + dp(14)).toInt()
        if (ep.topMargin != errorTop) {
            ep.topMargin = errorTop
            errorPanel.layoutParams = ep
        }
    }

    fun targetBoundsInRoot(root: View): RectF {
        val target = getTargetButton()
        if (target != null && target.width > 0 && target.height > 0) {
            val tLoc = IntArray(2).also(target::getLocationInWindow)
            val rLoc = IntArray(2).also(root::getLocationInWindow)
            return RectF(
                (tLoc[0] - rLoc[0]).toFloat(),
                (tLoc[1] - rLoc[1]).toFloat(),
                (tLoc[0] - rLoc[0] + target.width).toFloat(),
                (tLoc[1] - rLoc[1] + target.height).toFloat(),
            )
        }
        return RectF(cutoutRect)
    }

    override fun onDraw(canvas: Canvas) {
        updateTargetRect()
        scrimPaint.alpha = (Color.alpha(scrimColor) * scrimAlphaFactor).toInt().coerceIn(0, 255)
        if (!cutoutRect.isEmpty) {
            val cx = cutoutRect.centerX()
            val cy = cutoutRect.centerY()
            val halfW = cutoutRect.width() * 0.5f * irisScale
            val halfH = cutoutRect.height() * 0.5f * irisScale
            animatedCutoutRect.set(cx - halfW, cy - halfH, cx + halfW, cy + halfH)
            val radius = dpF(if (isMaterial) 36f else 20f) * irisScale.coerceIn(1f, 3f)
            cutoutPath.rewind()
            cutoutPath.addRoundRect(animatedCutoutRect, radius, radius, Path.Direction.CW)

            val save = canvas.save()
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                canvas.clipOutPath(cutoutPath)
            } else {
                @Suppress("DEPRECATION")
                canvas.clipPath(cutoutPath, android.graphics.Region.Op.DIFFERENCE)
            }
            canvas.drawRect(0f, 0f, width.toFloat(), height.toFloat(), scrimPaint)
            canvas.restoreToCount(save)

            // Crisp highlight outline around the real connect button
            val outlineAlpha = (160f * scrimAlphaFactor * (1f - ((irisScale - 1f) * 0.8f).coerceIn(0f, 1f))).toInt().coerceIn(0, 255)
            if (outlineAlpha > 0) {
                outlinePaint.alpha = outlineAlpha
                canvas.drawRoundRect(animatedCutoutRect, radius, radius, outlinePaint)
            }

            // Subtle expanding attention pulse (max 3 pulses)
            if (pulseAlpha > 0.01f && irisScale <= 1.05f) {
                val expand = pulseFraction * dpF(16f)
                pulseRect.set(
                    cutoutRect.left - expand,
                    cutoutRect.top - expand * 0.7f,
                    cutoutRect.right + expand,
                    cutoutRect.bottom + expand * 0.7f,
                )
                pulsePaint.alpha = (pulseAlpha * 255f).toInt().coerceIn(0, 255)
                canvas.drawRoundRect(pulseRect, radius + expand * 0.5f, radius + expand * 0.5f, pulsePaint)
            }
        } else {
            canvas.drawRect(0f, 0f, width.toFloat(), height.toFloat(), scrimPaint)
        }
        headerShade.setBounds(0, 0, width, backButton.bottom + dp(66))
        headerShade.alpha = (255f * scrimAlphaFactor).toInt().coerceIn(0, 255)
        headerShade.draw(canvas)
        super.onDraw(canvas)
    }

    override fun onTouchEvent(event: MotionEvent): Boolean {
        if (event.actionMasked == MotionEvent.ACTION_DOWN) {
            pressedInside = interactionEnabled && cutoutRect.contains(event.x, event.y)
        }
        if (event.actionMasked == MotionEvent.ACTION_CANCEL || event.actionMasked == MotionEvent.ACTION_POINTER_DOWN ||
            (event.actionMasked == MotionEvent.ACTION_MOVE && !cutoutRect.contains(event.x, event.y))
        ) {
            pressedInside = false
        }
        if (!interactionEnabled || !pressedInside) return true
        if (event.actionMasked == MotionEvent.ACTION_UP && !cutoutRect.isEmpty &&
            cutoutRect.contains(event.x, event.y)
        ) {
            pressedInside = false
            performClick()
            return true
        }
        return true // absorb taps outside the spotlighted button
    }

    override fun performClick(): Boolean {
        if (!interactionEnabled) return false
        super.performClick()
        stopAttentionPulse()
        onConnectTap()
        return true
    }

    fun playEntrance(animate: Boolean) {
        doOnPreDraw {
            updateTargetRect()
            positionOverlayLabels()
            startIrisEntrance(animate)
        }
    }

    private fun startIrisEntrance(animate: Boolean) {
        irisAnimator?.cancel()
        if (!animate || !OnboardingMotion.isMotionEnabled(host)) {
            irisScale = 1f
            scrimAlphaFactor = 1f
            alpha = 1f
            promptPanel.alpha = 1f
            promptPanel.translationY = 0f
            promptPanel.scaleX = 1f
            promptPanel.scaleY = 1f
            backButton.alpha = 1f
            invalidate()
            return
        }
        irisScale = 3.4f
        scrimAlphaFactor = 0f
        alpha = 1f
        promptPanel.alpha = 0f
        promptPanel.translationY = -dpF(18f)
        promptPanel.scaleX = 0.94f
        promptPanel.scaleY = 0.94f
        backButton.alpha = 0f
        skipButton.alpha = 0f
        invalidate()

        irisAnimator = ValueAnimator.ofFloat(0f, 1f).apply {
            duration = 420L
            interpolator = OnboardingMotion.EASE_LAYOUT
            addUpdateListener { anim ->
                val t = anim.animatedValue as Float
                irisScale = OnboardingMotion.lerp(3.4f, 1.0f, t)
                scrimAlphaFactor = OnboardingMotion.EASE_APPEAR.getInterpolation((t * 1.35f).coerceIn(0f, 1f))
                invalidate()
            }
            addListener(object : AnimatorListenerAdapter() {
                private var cancelled = false
                override fun onAnimationCancel(animation: Animator) {
                    cancelled = true
                }

                override fun onAnimationEnd(animation: Animator) {
                    if (!cancelled) {
                        irisScale = 1f
                        scrimAlphaFactor = 1f
                        invalidate()
                        startAttentionPulse()
                    }
                }
            })
            start()
        }

        promptPanel.animate().cancel()
        promptPanel.animate()
            .alpha(1f).translationY(0f).scaleX(1f).scaleY(1f)
            .setStartDelay(80L).setDuration(335L).setInterpolator(OnboardingMotion.EASE_APPEAR).start()

        skipButton.animate().alpha(1f).setStartDelay(90L).setDuration(260L).start()
        backButton.animate().cancel()
        backButton.animate()
            .alpha(1f)
            .setStartDelay(90L).setDuration(260L).setInterpolator(OnboardingMotion.EASE_APPEAR).start()
    }

    fun playVictoryIrisReveal(animate: Boolean, onEnd: () -> Unit) {
        irisAnimator?.cancel()
        stopAttentionPulse()
        promptPanel.animate().cancel()
        promptPanel.animate().alpha(0f).translationY(-dpF(28f)).setDuration(200L).start()
        backButton.animate().cancel()
        backButton.animate().alpha(0f).setStartDelay(0L).setDuration(150L).start()
        if (!animate || !OnboardingMotion.isMotionEnabled(host)) {
            onEnd()
            return
        }
        irisAnimator = ValueAnimator.ofFloat(0f, 1f).apply {
            duration = 580L
            interpolator = OnboardingMotion.EASE_APPEAR
            addUpdateListener { anim ->
                val t = anim.animatedValue as Float
                irisScale = OnboardingMotion.lerp(1.0f, 5.2f, t)
                scrimAlphaFactor = (1f - t).coerceIn(0f, 1f)
                invalidate()
            }
            addListener(object : AnimatorListenerAdapter() {
                private var cancelled = false
                override fun onAnimationCancel(animation: Animator) {
                    cancelled = true
                }

                override fun onAnimationEnd(animation: Animator) {
                    if (!cancelled) onEnd()
                }
            })
            start()
        }
    }

    fun renderState(state: OnboardingUiState) {
        skipButton.visibility = if (OnboardingStateMachine.canStartConnect(state.step)) View.VISIBLE else View.GONE
        if (!OnboardingStateMachine.canStartConnect(state.step)) stopAttentionPulse()
        when (state.step) {
            OnboardingStep.WAITING_VPN_PERMISSION -> {
                backButton.visibility = View.INVISIBLE
                interactionEnabled = false
                errorPanel.visibility = View.GONE
                descriptionView.text = if (isEn) "allow VPN in the system dialog…" else "разреши VPN в системном окне…"
            }
            OnboardingStep.CONNECTING -> {
                backButton.visibility = View.INVISIBLE
                interactionEnabled = false
                errorPanel.visibility = View.GONE
                descriptionView.text = if (isEn) "auto-select is connecting to the best server…" else "автоподбор подключает лучший сервер…"
            }
            OnboardingStep.CONNECTED,
            OnboardingStep.REVEALING_HOME,
            -> {
                stopAttentionPulse()
                interactionEnabled = false
                errorPanel.visibility = View.GONE
                promptPanel.animate().alpha(0f).setStartDelay(0L).setDuration(160L).start()
                backButton.animate().alpha(0f).setStartDelay(0L).setDuration(150L).start()
            }
            OnboardingStep.ERROR -> {
                backButton.visibility = View.VISIBLE
                interactionEnabled = true
                stopAttentionPulse()
                val msg = listOfNotNull(state.errorTitle, state.errorDetail)
                    .filter { it.isNotBlank() }
                    .joinToString("\n")
                errorText.text = msg
                openSetupButton.visibility = if (state.requiresSetup) View.VISIBLE else View.GONE
                errorPanel.visibility = View.VISIBLE
                positionOverlayLabels()
            }
            else -> {
                backButton.visibility = View.VISIBLE
                interactionEnabled = true
                errorPanel.visibility = View.GONE
                descriptionView.text = if (isEn) {
                    "tap connect to automatically pick a server."
                } else {
                    "нажми на кнопку, и мы подберём сервер."
                }
            }
        }
        post { if (isAttachedToWindow) positionOverlayLabels() }
        invalidate()
    }

    private fun startAttentionPulse() {
        if (!interactionEnabled || !OnboardingMotion.isMotionEnabled(host) || pulsesStarted) return
        pulsesStarted = true
        pulseAnimator = ValueAnimator.ofFloat(0f, 1f).apply {
            duration = 1_250L
            repeatCount = 2
            interpolator = OnboardingMotion.EASE_APPEAR
            addUpdateListener { anim ->
                val f = anim.animatedValue as Float
                pulseFraction = f
                pulseAlpha = (1f - f) * 0.65f
                invalidate()
            }
            start()
        }
    }

    fun stopAttentionPulse() {
        pulseAnimator?.cancel()
        pulseAnimator = null
        pulseAlpha = 0f
        invalidate()
    }

    override fun onDetachedFromWindow() {
        irisAnimator?.cancel()
        irisAnimator = null
        stopAttentionPulse()
        layoutObserver?.let { obs ->
            if (viewTreeObserver.isAlive) viewTreeObserver.removeOnGlobalLayoutListener(obs)
        }
        layoutObserver = null
        super.onDetachedFromWindow()
    }
}
