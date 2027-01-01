package space.deytt.connect

import android.animation.ArgbEvaluator
import android.animation.ValueAnimator
import android.app.Activity
import android.content.res.ColorStateList
import android.graphics.Canvas
import android.graphics.ColorFilter
import android.graphics.Paint
import android.graphics.Path
import android.graphics.PixelFormat
import android.graphics.Rect
import android.graphics.drawable.Drawable
import android.view.ContextThemeWrapper
import android.view.View
import android.view.animation.LinearInterpolator
import com.google.android.material.button.MaterialButton
import space.deytt.connect.DeyttUi.dp
import space.deytt.connect.DeyttUi.motionAllowed
import kotlin.math.PI
import kotlin.math.cos
import kotlin.math.sin

internal class PetalBadge(fill: Int = if (DeyttUi.materialDark) DeyttUi.SELECTED else 0xFFDDCBFF.toInt()) : Drawable() {
    private val paint = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = fill }
    private val path = Path()

    override fun onLevelChange(level: Int): Boolean {
        onBoundsChange(bounds)
        invalidateSelf()
        return true
    }

    override fun onBoundsChange(bounds: Rect) {
        val depth = .035 * (1 - level / 10000.0)
        path.rewind()
        for (i in 0 until 180) {
            val angle = i * PI / 90
            val radius = bounds.width() * (.5 - depth + depth * cos(9 * angle))
            val x = bounds.exactCenterX() + (radius * cos(angle)).toFloat()
            val y = bounds.exactCenterY() + (radius * sin(angle)).toFloat()
            if (i == 0) path.moveTo(x, y) else path.lineTo(x, y)
        }
        path.close()
    }

    override fun draw(canvas: Canvas) = canvas.drawPath(path, paint)
    override fun setAlpha(alpha: Int) { paint.alpha = alpha; invalidateSelf() }
    override fun setColorFilter(filter: ColorFilter?) { paint.colorFilter = filter; invalidateSelf() }
    override fun getOpacity() = PixelFormat.TRANSLUCENT
}

internal class ExpressiveConnectButton(private val host: Activity) :
    MaterialButton(ContextThemeWrapper(host, DeyttUi.materialTheme)) {
    private var restingRadius = host.dp(34)
    private var morph: ValueAnimator? = null
    private var toneMorph: ValueAnimator? = null
    private val toneEvaluator = ArgbEvaluator()

    init { cornerRadius = restingRadius }

    fun showPhase(phase: VpnPhase) {
        val next = host.dp(when (phase) {
            VpnPhase.IDLE -> 34
            VpnPhase.CONNECTED -> 22
            else -> 16
        })
        if (next == restingRadius) return
        restingRadius = next
        if (!isPressed) reshape(next)
    }

    fun showTone(textColor: Int, surfaceColor: Int) {
        toneMorph?.cancel()
        val startText = currentTextColor
        val startSurface = backgroundTintList?.getColorForState(drawableState, DeyttUi.ACTIVE) ?: DeyttUi.ACTIVE
        if (startText == textColor && startSurface == surfaceColor) {
            iconTint = ColorStateList.valueOf(textColor)
            return
        }
        if (!isLaidOut || !host.motionAllowed()) {
            applyTone(textColor, surfaceColor)
            return
        }

        toneMorph = ValueAnimator.ofFloat(0f, 1f).apply {
            duration = 240L
            interpolator = DeyttUi.appleEase
            addUpdateListener { animator ->
                val fraction = animator.animatedValue as Float
                val nextText = toneEvaluator.evaluate(fraction, startText, textColor) as Int
                val nextSurface = toneEvaluator.evaluate(fraction, startSurface, surfaceColor) as Int
                applyTone(nextText, nextSurface)
            }
            start()
        }
    }

    private fun applyTone(textColor: Int, surfaceColor: Int) {
        setTextColor(textColor)
        iconTint = ColorStateList.valueOf(textColor)
        backgroundTintList = ColorStateList.valueOf(surfaceColor)
    }

    override fun setPressed(pressed: Boolean) {
        val changed = isPressed != pressed
        super.setPressed(pressed)
        if (changed && isAttachedToWindow) reshape(if (pressed) host.dp(14) else restingRadius)
    }

    private fun reshape(target: Int) {
        morph?.cancel()
        if (!isLaidOut || !host.motionAllowed()) {
            cornerRadius = target
            return
        }
        morph = ValueAnimator.ofInt(cornerRadius, target).apply {
            duration = if (isPressed) 110L else 380L
            interpolator = if (isPressed) DeyttUi.appleEase else DeyttUi.appleSpring
            addUpdateListener { cornerRadius = (it.animatedValue as Int).coerceAtMost(host.dp(34)) }
            start()
        }
    }

    override fun onDetachedFromWindow() {
        morph?.cancel()
        toneMorph?.cancel()
        super.onDetachedFromWindow()
    }
}

internal class RouteWave(private val host: Activity) : View(host) {
    private val path = Path()
    private val paint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.STROKE
        strokeCap = Paint.Cap.ROUND
        strokeWidth = host.dp(4).toFloat()
    }
    private var amplitude = 0f
    private var offset = 0f
    private var phase: VpnPhase? = null
    private var waveAnimator: ValueAnimator? = null
    private var amplitudeAnimator: ValueAnimator? = null

    fun showPhase(nextPhase: VpnPhase) {
        val changed = phase != nextPhase
        phase = nextPhase
        paint.color = when (nextPhase) {
            VpnPhase.CONNECTED -> DeyttUi.MINT
            VpnPhase.ERROR -> DeyttUi.CORAL
            else -> DeyttUi.ACTIVE
        }
        val target = host.dp(if (nextPhase == VpnPhase.CONNECTED) 7 else 4).toFloat()
        if (!host.motionAllowed()) {
            stopAnimations()
            amplitude = target
            offset = 0f
            invalidate()
            return
        }

        if (!changed) {
            if (nextPhase == VpnPhase.CONNECTED && isAttachedToWindow) startContinuousWave()
            return
        }

        waveAnimator?.cancel()
        waveAnimator = null
        amplitudeAnimator?.cancel()
        if (!isAttachedToWindow) {
            amplitude = target
            offset = 0f
            invalidate()
            return
        }
        amplitudeAnimator = ValueAnimator.ofFloat(amplitude, target).apply {
            duration = 650L
            interpolator = DeyttUi.appleEase
            addUpdateListener {
                amplitude = it.animatedValue as Float
                invalidate()
            }
            start()
        }
        if (nextPhase == VpnPhase.CONNECTED) startContinuousWave() else startPhaseWave()
    }

    private fun startContinuousWave() {
        if (!isAttachedToWindow || !host.motionAllowed() || waveAnimator?.isRunning == true) return
        waveAnimator = ValueAnimator.ofFloat(offset, offset + 1f).apply {
            duration = 1_800L
            repeatCount = ValueAnimator.INFINITE
            interpolator = LinearInterpolator()
            addUpdateListener {
                offset = it.animatedValue as Float
                invalidate()
            }
            start()
        }
    }

    private fun startPhaseWave() {
        waveAnimator = ValueAnimator.ofFloat(offset, offset + 1f).apply {
            duration = 650L
            interpolator = DeyttUi.appleEase
            addUpdateListener {
                offset = it.animatedValue as Float
                invalidate()
            }
            start()
        }
    }

    private fun stopAnimations() {
        waveAnimator?.cancel()
        waveAnimator = null
        amplitudeAnimator?.cancel()
        amplitudeAnimator = null
    }

    override fun onDraw(canvas: Canvas) {
        val inset = paint.strokeWidth / 2
        path.rewind()
        for (i in 0..64) {
            val t = i / 64f
            val x = inset + t * (width - 2 * inset)
            val y = height / 2f + amplitude * sin(2 * PI * (t * 2 - offset)).toFloat()
            if (i == 0) path.moveTo(x, y) else path.lineTo(x, y)
        }
        canvas.drawPath(path, paint)
    }

    override fun onAttachedToWindow() {
        super.onAttachedToWindow()
        if (phase == VpnPhase.CONNECTED) startContinuousWave()
    }

    override fun onDetachedFromWindow() {
        stopAnimations()
        amplitude = host.dp(if (phase == VpnPhase.CONNECTED) 7 else 4).toFloat()
        super.onDetachedFromWindow()
    }
}
