package space.deytt.connect

import android.app.Activity
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.Typeface
import android.os.Build
import android.os.SystemClock
import android.view.View
import android.view.ViewGroup
import android.view.animation.PathInterpolator

/** Native port of the Mini App terminal splash; only its final letter differs. */
internal class StartupAnimationView(
    activity: Activity,
    private val reducedMotion: Boolean,
    private val onReadyForHandoff: ((HandoffMetrics) -> Unit)? = null,
) : View(activity) {
    internal data class HandoffMetrics(
        val dotCenterX: Float,
        val dotCenterY: Float,
        val dotRadius: Float,
        val baselineY: Float,
        val fontSize: Float,
        val textStartX: Float,
        val tracking: Float,
    )

    companion object {
        internal const val SPLASH_ALIGN_END_MS = 1_100L
        internal const val SPLASH_EXIT_HOLD_MS = 220L
        internal const val SPLASH_EXIT_START_MS = SPLASH_ALIGN_END_MS + SPLASH_EXIT_HOLD_MS
        internal const val SPLASH_EXIT_DURATION_MS = 340L

        internal fun systemSplashExitDelayMillis(iconElapsedMillis: Long?): Long =
            (SPLASH_EXIT_START_MS - (iconElapsedMillis ?: 0L)).coerceAtLeast(0L)

        fun configureSystemSplash(activity: Activity, skip: Boolean = false) {
            if (Build.VERSION.SDK_INT < Build.VERSION_CODES.S) return
            activity.splashScreen.setOnExitAnimationListener { nativeSplash ->
                if (skip) {
                    nativeSplash.remove()
                    return@setOnExitAnimationListener
                }
                val elapsed = nativeSplash.iconAnimationStart?.let {
                    System.currentTimeMillis() - it.toEpochMilli()
                }
                nativeSplash.setBackgroundColor(Color.BLACK)
                nativeSplash.iconView?.alpha = 1f
                nativeSplash.postDelayed({
                    val icon = nativeSplash.iconView
                    if (icon == null) {
                        nativeSplash.postDelayed({ nativeSplash.remove() }, SPLASH_EXIT_DURATION_MS)
                    } else {
                        icon.animate().alpha(0f).setDuration(SPLASH_EXIT_DURATION_MS)
                            .setInterpolator(PathInterpolator(.16f, 1f, .3f, 1f))
                            .withEndAction { nativeSplash.remove() }.start()
                    }
                }, systemSplashExitDelayMillis(elapsed))
            }
        }
    }

    private val density = resources.displayMetrics.density
    private val fontSize = (if (resources.configuration.screenWidthDp <= 380) 48f else 58f) * density
    private val paint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        color = Color.WHITE
        textSize = fontSize
        typeface = if (Build.VERSION.SDK_INT >= 26) {
            Typeface.Builder(activity.assets, "fonts/unbounded-variable.ttf").setFontVariationSettings("'wght' 700").build()
        } else Typeface.create("sans-serif-black", Typeface.BOLD)
    }
    private val strikeCurve = PathInterpolator(.2f, 0f, 0f, 1f)
    private val alignCurve = PathInterpolator(.16f, 1f, .3f, 1f)
    private var startedAt = 0L
    private var pendingStart = false
    private var handoffDispatched = false
    private val charStrings = arrayOf(".", "/", "C")
    private val advances = FloatArray(3)
    private val scaleValues = floatArrayOf(1.22f, .96f, 1f)
    private val cachedFm = Paint.FontMetrics()
    private val revealTimes = longArrayOf(140L, 320L, 500L)
    private val strikeY = arrayOf(floatArrayOf(-5f, 4f, 3f), floatArrayOf(-7f, -2f, -3f), floatArrayOf(-5f, 3f, 2f))
    private val strikeRotation = arrayOf(floatArrayOf(0f, -2.5f, -2f), floatArrayOf(0f, 2.5f, 2f), floatArrayOf(0f, -2f, -1.5f))

    init {
        tag = "startup-splash"
        setBackgroundColor(Color.BLACK)
        isClickable = true
        importantForAccessibility = IMPORTANT_FOR_ACCESSIBILITY_NO_HIDE_DESCENDANTS
        paint.getFontMetrics(cachedFm)
    }

    fun start() {
        if (pendingStart || startedAt != 0L) return
        pendingStart = true
        postOnAnimation {
            postOnAnimation {
                if (isAttachedToWindow && pendingStart) {
                    startedAt = SystemClock.uptimeMillis()
                    invalidate()
                }
            }
        }
    }

    override fun onDetachedFromWindow() {
        pendingStart = false
        super.onDetachedFromWindow()
    }

    override fun onDraw(canvas: Canvas) {
        super.onDraw(canvas)
        if (startedAt == 0L) return
        val elapsed = SystemClock.uptimeMillis() - startedAt
        if (onReadyForHandoff != null && elapsed >= SPLASH_EXIT_START_MS) {
            val aligned = 1f
            val tracking = fontSize * (-.02f - .045f * aligned)
            var sumAdvances = 0f
            for (i in charStrings.indices) {
                val adv = paint.measureText(charStrings[i]) + tracking
                advances[i] = adv
                sumAdvances += adv
            }
            val cursorWidth = 3.5f * density
            val cursorMargin = 4f * density
            val terminalWidth = sumAdvances + cursorMargin + cursorWidth
            val baseline = height / 2f - (cachedFm.ascent + cachedFm.descent) / 2f
            val startX = (width - terminalWidth) / 2f
            if (!handoffDispatched) {
                handoffDispatched = true
                val dotAdvance = paint.measureText(charStrings[0])
                val metrics = HandoffMetrics(
                    dotCenterX = startX + dotAdvance * 0.5f,
                    dotCenterY = baseline - fontSize * 0.08f,
                    dotRadius = (dotAdvance * 0.44f).coerceAtLeast(5f * density),
                    baselineY = baseline,
                    fontSize = fontSize,
                    textStartX = startX,
                    tracking = tracking,
                )
                post { onReadyForHandoff.invoke(metrics) }
            }
            // Hold final aligned frame until WelcomeScene seamlessly replaces it.
            var x = startX
            paint.alpha = 255
            for (index in charStrings.indices) {
                canvas.drawText(charStrings[index], x, baseline, paint)
                x += advances[index]
            }
            return
        }
        if (elapsed >= SPLASH_EXIT_START_MS + SPLASH_EXIT_DURATION_MS) {
            post { (parent as? ViewGroup)?.removeView(this) }
            return
        }
        val exitAlpha = if (elapsed < SPLASH_EXIT_START_MS) 1f else
            1f - alignCurve.getInterpolation(((elapsed - SPLASH_EXIT_START_MS) / SPLASH_EXIT_DURATION_MS.toFloat()).coerceIn(0f, 1f))
        val aligned = if (reducedMotion) 1f else alignCurve.getInterpolation(((elapsed - 680L) / 420f).coerceIn(0f, 1f))
        val tracking = fontSize * (-.02f - .045f * aligned)
        var visible = 0
        for (t in revealTimes) if (elapsed >= t) visible++
        val cursorWidth = 3.5f * density
        val cursorMargin = 4f * density
        var visibleSum = 0f
        for (i in 0 until visible) {
            val adv = paint.measureText(charStrings[i]) + tracking
            advances[i] = adv
            visibleSum += adv
        }
        val terminalWidth = visibleSum + cursorMargin + cursorWidth
        val baseline = height / 2f - (cachedFm.ascent + cachedFm.descent) / 2f
        var x = (width - terminalWidth) / 2f
        for (index in 0 until visible) {
            val rawStrike = ((elapsed - revealTimes[index]) / 100f).coerceIn(0f, 1f)
            val segment = if (rawStrike < .5f) 0 else 1
            val fraction = strikeCurve.getInterpolation((rawStrike * 2f - segment).coerceIn(0f, 1f))
            val sy = strikeY[index]
            val sr = strikeRotation[index]
            val offsetY = if (reducedMotion) 0f else (sy[segment] + (sy[segment + 1] - sy[segment]) * fraction) * density * (1f - aligned)
            val rotation = if (reducedMotion) 0f else (sr[segment] + (sr[segment + 1] - sr[segment]) * fraction) * (1f - aligned)
            val scale = if (reducedMotion) 1f else scaleValues[segment] + (scaleValues[segment + 1] - scaleValues[segment]) * fraction
            val pivotX = (advances[index] - tracking) / 2f
            val pivotY = baseline + fontSize * .1f
            canvas.save()
            canvas.translate(x + pivotX, pivotY + offsetY)
            canvas.rotate(rotation)
            canvas.scale(scale, scale)
            paint.alpha = (255 * exitAlpha).toInt()
            canvas.drawText(charStrings[index], -pivotX, baseline - pivotY, paint)
            canvas.restore()
            x += advances[index]
        }
        val cursorAlpha = 1f - ((elapsed - 680L) / 160f).coerceIn(0f, 1f)
        paint.alpha = (255 * cursorAlpha * exitAlpha).toInt()
        val cursorBottom = baseline + fontSize * .04f
        canvas.drawRoundRect(x + cursorMargin, cursorBottom - fontSize * .76f, x + cursorMargin + cursorWidth,
            cursorBottom, 1.5f * density, 1.5f * density, paint)
        paint.alpha = 255
        postInvalidateOnAnimation()
    }
}
