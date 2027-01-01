package space.deytt.connect

import android.animation.Animator
import android.animation.AnimatorListenerAdapter
import android.animation.ValueAnimator
import android.app.Activity
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.Path
import android.graphics.PathMeasure
import android.graphics.RectF
import android.graphics.Typeface
import android.os.Build
import android.view.View
import android.view.animation.LinearInterpolator
import android.view.animation.PathInterpolator

/**
 * Scene 2: Seamless continuation of ./C into "давай настроим ./connect",
 * then detaches the brand dot along a curved path into a circular mask revealing
 * the live RouteGlobeView underneath.
 */
internal class WelcomeSceneView(
    private val host: Activity,
    private val handoff: StartupAnimationView.HandoffMetrics?,
    private val accentColor: Int,
    private val globeTargetCx: () -> Float,
    private val globeTargetCy: () -> Float,
    private val onGlobeBloom: (dotX: Float, dotY: Float, unfoldT: Float, globeAlpha: Float, rotationDeg: Float) -> Unit,
    private val onComplete: () -> Unit,
) : View(host) {

    private val density = resources.displayMetrics.density
    private val isEn = AppLanguage.current(host) == AppLanguage.EN

    private val textColor = 0xFFF5F5F5.toInt()

    private val displayTypeface: Typeface = if (Build.VERSION.SDK_INT >= 26) {
        runCatching {
            Typeface.Builder(host.assets, "fonts/unbounded-variable.ttf")
                .setFontVariationSettings("'wght' 700").build()
        }.getOrElse { Typeface.create("sans-serif-black", Typeface.BOLD) }
    } else Typeface.create("sans-serif-black", Typeface.BOLD)

    private val kickerTypeface: Typeface = if (Build.VERSION.SDK_INT >= 26) {
        runCatching {
            Typeface.Builder(host.assets, "fonts/inter-tight-variable.ttf")
                .setFontVariationSettings("'wght' 600").build()
        }.getOrElse { Typeface.create("sans-serif", Typeface.BOLD) }
    } else Typeface.create("sans-serif", Typeface.BOLD)

    private val logoPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        typeface = displayTypeface
        color = textColor
    }
    private val kickerPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        typeface = kickerTypeface
        color = accentColor
        textAlign = Paint.Align.CENTER
        textSize = 15f * density
        letterSpacing = 0.02f
    }
    private val dotPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        color = accentColor
        style = Paint.Style.FILL
    }
    private val trailPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        color = accentColor
        style = Paint.Style.STROKE
        strokeCap = Paint.Cap.ROUND
    }
    private val ringPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        color = accentColor
        style = Paint.Style.STROKE
    }
    private val clipRect = RectF()
    private val curvePath = Path()
    private val trailSegmentPath = Path()
    private val pathMeasure = PathMeasure()
    private val curvePos = FloatArray(2)

    private val overshootInterpolator = PathInterpolator(0.16f, 1.04f, 0.3f, 1f)

    private var animator: ValueAnimator? = null
    private var elapsedMs = 0L
    private var finished = false
    private val totalDurationMs = 2_950L

    private val kickerText = if (isEn) "let's set up" else "давай настроим"
    private val fullWord = "./connect"
    private val prefixWord = "./"
    private val suffixWord = "connect"
    private val suffixChars = Array(suffixWord.length) { suffixWord[it].toString() }
    private var cachedRestX = Float.NaN
    private var cachedRestY = Float.NaN
    private var cachedApexX = Float.NaN
    private var cachedApexY = Float.NaN
    private var cachedCurveLen = 0f

    init {
        isClickable = true
        isFocusable = false
        importantForAccessibility = IMPORTANT_FOR_ACCESSIBILITY_NO_HIDE_DESCENDANTS
    }

    fun start(animate: Boolean) {
        if (!animate) {
            onGlobeBloom(globeTargetCx(), globeTargetCy(), 1f, 1f, 0f)
            finish()
            return
        }
        setOnClickListener { animator?.end() }
        animator?.cancel()
        animator = ValueAnimator.ofFloat(0f, totalDurationMs.toFloat()).apply {
            duration = 1_820L
            interpolator = LinearInterpolator()
            addUpdateListener { anim ->
                elapsedMs = (anim.animatedValue as Float).toLong()
                val apexX = width.takeIf { it > 0 }?.times(0.50f) ?: globeTargetCx()
                val apexY = height.takeIf { it > 0 }?.times(0.30f) ?: globeTargetCy()
                val unfoldRaw = OnboardingMotion.segment(elapsedMs, 1_720L, totalDurationMs)
                val unfoldT = overshootInterpolator.getInterpolation(unfoldRaw)
                val globeAlpha = OnboardingMotion.EASE_APPEAR.getInterpolation(
                    OnboardingMotion.segment(elapsedMs, 1_720L, 2_080L),
                )
                val rotationDeg = OnboardingMotion.lerp(
                    -12f,
                    0f,
                    OnboardingMotion.EASE_APPEAR.getInterpolation(unfoldRaw),
                )
                onGlobeBloom(apexX, apexY, unfoldT, globeAlpha, rotationDeg)
                invalidate()
            }
            addListener(object : AnimatorListenerAdapter() {
                private var cancelled = false
                override fun onAnimationCancel(animation: Animator) {
                    cancelled = true
                }

                override fun onAnimationEnd(animation: Animator) {
                    if (!cancelled) finish()
                }
            })
            start()
        }
    }

    fun cancel() {
        animator?.cancel()
        animator = null
    }

    private fun finish() {
        if (finished) return
        finished = true
        cancel()
        onComplete()
    }

    private fun buildDotCurvePath(restX: Float, restY: Float, apexX: Float, apexY: Float): Float {
        if (cachedRestX == restX && cachedRestY == restY && cachedApexX == apexX && cachedApexY == apexY) {
            return cachedCurveLen
        }
        curvePath.rewind()
        curvePath.moveTo(restX, restY)
        // Wide sweeping orbital crescent rising to the left then curling into the apex.
        val c1x = restX - 115f * density
        val c1y = restY - 55f * density
        val c2x = apexX - 135f * density
        val c2y = apexY + 10f * density
        curvePath.cubicTo(c1x, c1y, c2x, c2y, apexX, apexY)
        pathMeasure.setPath(curvePath, false)
        cachedRestX = restX
        cachedRestY = restY
        cachedApexX = apexX
        cachedApexY = apexY
        cachedCurveLen = pathMeasure.length
        return cachedCurveLen
    }

    private fun computeDotCenter(elapsed: Long, apexX: Float, apexY: Float): Pair<Float, Float> {
        val baseSize = (handoff?.fontSize ?: (if (resources.configuration.screenWidthDp <= 380) 44f else 52f) * density)
        val wordSize = (baseSize * 0.72f).coerceIn(28f * density, 40f * density)
        val tracking = -0.045f * wordSize
        logoPaint.textSize = wordSize
        val totalW = measureTracked(fullWord, logoPaint, tracking)
        val startX = (width - totalW) * 0.5f
        val baseline = height * 0.52f
        val restX = startX + logoPaint.measureText(".") * 0.5f
        val restY = baseline - wordSize * 0.10f

        val travelT = OnboardingMotion.EASE_MOVE.getInterpolation(
            OnboardingMotion.segment(elapsed, 1_480L, 1_960L),
        )
        if (travelT <= 0f) return restX to restY
        val len = buildDotCurvePath(restX, restY, apexX, apexY)
        pathMeasure.getPosTan(len * travelT, curvePos, null)
        return curvePos[0] to curvePos[1]
    }

    private fun measureTracked(text: String, paint: Paint, tracking: Float): Float {
        if (text.isEmpty()) return 0f
        var sum = 0f
        for (i in text.indices) {
            sum += paint.measureText(text, i, i + 1)
            if (i < text.lastIndex) sum += tracking
        }
        return sum
    }

    override fun onDraw(canvas: Canvas) {
        if (width <= 0 || height <= 0) return

        // Crossfade splash black into active theme background seamlessly (no pop!)
        val bgFadeOut = 1f - OnboardingMotion.segment(elapsedMs, 1_700L, 2_480L)
        if (bgFadeOut > 0.01f) {
            canvas.drawColor(Color.argb((bgFadeOut * 255f).toInt().coerceIn(0, 255), 0, 0, 0))
        }

        val morphT = OnboardingMotion.EASE_LAYOUT.getInterpolation(
            OnboardingMotion.segment(elapsedMs, 0L, 620L),
        )
        val revealSuffixT = OnboardingMotion.EASE_APPEAR.getInterpolation(
            OnboardingMotion.segment(elapsedMs, 180L, 820L),
        )
        val kickerInT = OnboardingMotion.EASE_APPEAR.getInterpolation(
            OnboardingMotion.segment(elapsedMs, 280L, 820L),
        )
        val textOutT = OnboardingMotion.EASE_EXIT.getInterpolation(
            OnboardingMotion.segment(elapsedMs, 1_420L, 1_900L),
        )
        val pulseRaw = OnboardingMotion.segment(elapsedMs, 1_350L, 1_500L)
        val dotDetachT = OnboardingMotion.EASE_MOVE.getInterpolation(
            OnboardingMotion.segment(elapsedMs, 1_480L, 1_960L),
        )

        val initSize = handoff?.fontSize ?: (if (resources.configuration.screenWidthDp <= 380) 48f else 58f) * density
        val wordSize = (initSize * 0.72f).coerceIn(28f * density, 40f * density)
        val currentSize = OnboardingMotion.lerp(initSize, wordSize, morphT)
        val tracking = OnboardingMotion.lerp(handoff?.tracking ?: -0.065f * initSize, -0.045f * currentSize, morphT)

        logoPaint.textSize = currentSize
        val targetTotalW = measureTracked(fullWord, logoPaint, tracking)
        val initStartX = handoff?.textStartX ?: (width - measureTracked("./C", logoPaint, tracking)) * 0.5f
        val targetStartX = (width - targetTotalW) * 0.5f
        val wordStartX = OnboardingMotion.lerp(initStartX, targetStartX, morphT)

        val initBaseline = handoff?.baselineY ?: (height * 0.5f)
        val targetBaseline = height * 0.52f
        val baseline = OnboardingMotion.lerp(initBaseline, targetBaseline, morphT) + textOutT * 24f * density

        val textAlpha = ((1f - textOutT) * 255f).toInt().coerceIn(0, 255)

        // Kicker "давай настроим"
        if (kickerInT > 0.01f && textAlpha > 0) {
            val kickerOffsetY = (1f - kickerInT) * 14f * density - textOutT * 12f * density
            kickerPaint.alpha = (kickerInT * textAlpha).toInt().coerceIn(0, 255)
            canvas.drawText(
                kickerText,
                width * 0.5f,
                baseline - wordSize * 1.18f + kickerOffsetY,
                kickerPaint,
            )
        }

        // Prefix "./" (dot detaches once dotDetachT > 0)
        var cursorX = wordStartX
        val dotChar = "."
        val dotW = logoPaint.measureText(dotChar)
        val slashW = logoPaint.measureText("/")

        if (pulseRaw <= 0.01f && dotDetachT <= 0.01f && textAlpha > 0) {
            logoPaint.color = if (morphT > 0.15f) accentColor else textColor
            logoPaint.alpha = textAlpha
            canvas.drawText(dotChar, cursorX, baseline, logoPaint)
        }
        cursorX += dotW + tracking

        if (textAlpha > 0) {
            logoPaint.color = if (morphT > 0.15f) accentColor else textColor
            logoPaint.alpha = textAlpha
            canvas.drawText("/", cursorX, baseline, logoPaint)
        }
        cursorX += slashW + tracking

        // Draw "C" fading into "c" seamlessly
        if (morphT < 0.99f && textAlpha > 0) {
            logoPaint.color = textColor
            logoPaint.alpha = ((1f - morphT) * textAlpha).toInt().coerceIn(0, 255)
            canvas.drawText("C", cursorX, baseline, logoPaint)
        }

        // Masked reveal of "connect"
        if (revealSuffixT > 0.01f && textAlpha > 0) {
            val suffixW = measureTracked(suffixWord, logoPaint, tracking)
            val revealRight = cursorX + suffixW * revealSuffixT + 8f * density
            canvas.save()
            clipRect.set(cursorX - 2f * density, baseline - currentSize * 1.25f, revealRight, baseline + currentSize * 0.4f)
            canvas.clipRect(clipRect)
            logoPaint.color = textColor
            logoPaint.alpha = (textAlpha * (0.25f + 0.75f * morphT).coerceAtMost(1f)).toInt().coerceIn(0, 255)
            var sx = cursorX
            for (i in suffixChars.indices) {
                val ch = suffixChars[i]
                val charProgress = OnboardingMotion.segment(elapsedMs, 220L + i * 75L, 520L + i * 75L)
                val charEase = OnboardingMotion.EASE_APPEAR.getInterpolation(charProgress)
                val charLift = (1f - charEase) * 14f * density
                logoPaint.alpha = (textAlpha * charEase).toInt().coerceIn(0, 255)
                canvas.drawText(ch, sx, baseline + charLift, logoPaint)
                sx += logoPaint.measureText(ch) + tracking
            }
            canvas.restore()
        }

        // Beat 2 & 3: Anticipation pulse, S-curve orbital trail, shockwave ring, and dot dissolve
        val apexX = width * 0.50f
        val apexY = height * 0.30f
        val baseR = (dotW * 0.36f).coerceAtLeast(4.5f * density)

        if (pulseRaw > 0.01f && dotDetachT <= 0.01f) {
            val restX = wordStartX + dotW * 0.5f
            val restY = baseline - wordSize * 0.10f
            val pulseEase = OnboardingMotion.EASE_APPEAR.getInterpolation(pulseRaw)
            val r = baseR * OnboardingMotion.lerp(1.0f, 1.38f, pulseEase)
            dotPaint.color = accentColor
            dotPaint.alpha = 255
            canvas.drawCircle(restX, restY, r, dotPaint)
        }

        if (dotDetachT > 0.01f) {
            val restX = wordStartX + dotW * 0.5f
            val restY = baseline - wordSize * 0.10f
            val len = buildDotCurvePath(restX, restY, apexX, apexY)
            val trailAlpha = (1f - OnboardingMotion.segment(elapsedMs, 1_780L, 2_180L)) * 0.85f
            if (trailAlpha > 0.01f) {
                val headDist = len * dotDetachT
                val tailFraction = OnboardingMotion.EASE_EXIT.getInterpolation(
                    OnboardingMotion.segment(elapsedMs, 1_560L, 2_050L),
                )
                val tailDist = (len * tailFraction).coerceAtMost(headDist)
                if (headDist - tailDist > 1f) {
                    trailSegmentPath.rewind()
                    pathMeasure.getSegment(tailDist, headDist, trailSegmentPath, true)
                    trailPaint.strokeWidth = OnboardingMotion.lerp(3.2f * density, 1.0f * density, tailFraction)
                    trailPaint.alpha = (trailAlpha * 255f).toInt().coerceIn(0, 255)
                    canvas.drawPath(trailSegmentPath, trailPaint)
                }
            }

            val fadeDot = 1f - OnboardingMotion.segment(elapsedMs, 1_720L, 2_020L)
            if (fadeDot > 0.01f) {
                pathMeasure.getPosTan(len * dotDetachT, curvePos, null)
                val r = OnboardingMotion.lerp(baseR * 1.35f, 15f * density, OnboardingMotion.segment(elapsedMs, 1_480L, 1_960L))
                dotPaint.color = accentColor
                dotPaint.alpha = (fadeDot * 255f).toInt().coerceIn(0, 255)
                canvas.drawCircle(curvePos[0], curvePos[1], r, dotPaint)
            }
        }

        // Expanding double concentric accent orbital shockwave rings at the apex as the globe blooms
        val ringRaw = OnboardingMotion.segment(elapsedMs, 1_720L, 2_520L)
        if (ringRaw > 0.01f && ringRaw < 0.99f) {
            val ringEase = OnboardingMotion.EASE_APPEAR.getInterpolation(ringRaw)
            val ringRadius = OnboardingMotion.lerp(10f * density, width * 0.72f, ringEase)
            val ringAlpha = (1f - ringEase) * 0.65f
            ringPaint.strokeWidth = OnboardingMotion.lerp(2.4f * density, 0.6f * density, ringEase)
            ringPaint.alpha = (ringAlpha * 255f).toInt().coerceIn(0, 255)
            canvas.drawCircle(apexX, apexY, ringRadius, ringPaint)
        }
        val ring2Raw = OnboardingMotion.segment(elapsedMs, 1_860L, 2_740L)
        if (ring2Raw > 0.01f && ring2Raw < 0.99f) {
            val ring2Ease = OnboardingMotion.EASE_APPEAR.getInterpolation(ring2Raw)
            val ring2Radius = OnboardingMotion.lerp(14f * density, width * 0.92f, ring2Ease)
            val ring2Alpha = (1f - ring2Ease) * 0.36f
            ringPaint.strokeWidth = OnboardingMotion.lerp(1.6f * density, 0.4f * density, ring2Ease)
            ringPaint.alpha = (ring2Alpha * 255f).toInt().coerceIn(0, 255)
            canvas.drawCircle(apexX, apexY, ring2Radius, ringPaint)
        }
    }

    override fun onDetachedFromWindow() {
        cancel()
        super.onDetachedFromWindow()
    }
}
