package space.deytt.connect

import android.app.ActivityManager
import android.content.Context
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.RectF
import android.os.SystemClock
import android.view.Choreographer
import android.view.View
import kotlin.math.PI
import kotlin.math.cos
import kotlin.math.sin
import kotlin.random.Random

/**
 * Lightweight native confetti overlay driven by Choreographer.
 * Zero allocations happen inside the draw/physics loop.
 */
internal class OnboardingConfettiView(context: Context) : View(context) {
    private class Particle {
        var x = 0f
        var y = 0f
        var vx = 0f
        var vy = 0f
        var w = 0f
        var h = 0f
        var angle = 0f
        var angularVel = 0f
        var tiltPhase = 0f
        var tiltSpeed = 0f
        var swayPhase = 0f
        var swayAmp = 0f
        var color = 0
        var shape = 0 // 0=rect, 1=rounded strip, 2=shard
        var age = 0f
        var life = 2.1f
        var active = false
    }

    private val density = resources.displayMetrics.density
    private val isLowRam = (context.getSystemService(Context.ACTIVITY_SERVICE) as? ActivityManager)?.isLowRamDevice == true
    private val poolSize = if (isLowRam) 72 else 108
    private val particles = Array(poolSize) { Particle() }
    private val paint = Paint(Paint.ANTI_ALIAS_FLAG)
    private val drawRect = RectF()
    private val choreographer = Choreographer.getInstance()
    private var running = false
    private var lastFrameNs = 0L
    private var onFinished: (() -> Unit)? = null

    private val frameCallback = object : Choreographer.FrameCallback {
        override fun doFrame(frameTimeNanos: Long) {
            if (!running) return
            val dt = if (lastFrameNs == 0L) 1f / 60f else ((frameTimeNanos - lastFrameNs) / 1_000_000_000f).coerceIn(0f, 1f / 24f)
            lastFrameNs = frameTimeNanos
            val alive = step(dt)
            invalidate()
            if (alive > 0) {
                choreographer.postFrameCallback(this)
            } else {
                stop()
                onFinished?.invoke()
                onFinished = null
            }
        }
    }

    init {
        isClickable = false
        isFocusable = false
        importantForAccessibility = IMPORTANT_FOR_ACCESSIBILITY_NO
    }

    fun launch(
        originLeftX: Float,
        originRightX: Float,
        originY: Float,
        style: InterfaceStyle,
        materialDark: Boolean,
        onComplete: (() -> Unit)? = null,
    ) {
        onFinished = onComplete
        val palette = when (style) {
            InterfaceStyle.MATERIAL -> if (materialDark) MATERIAL_DARK_COLORS else MATERIAL_LIGHT_COLORS
            InterfaceStyle.CLASSIC -> CLASSIC_COLORS
        }
        val rng = Random(SystemClock.uptimeMillis())
        val gravity = 820f * density
        for (i in particles.indices) {
            val p = particles[i]
            val fromLeft = i % 2 == 0
            val baseX = if (fromLeft) originLeftX else originRightX
            val dir = if (fromLeft) -1f else 1f
            val angleDeg = if (fromLeft) {
                -68f + (rng.nextFloat() - 0.5f) * 52f
            } else {
                -112f + (rng.nextFloat() - 0.5f) * 52f
            }
            val rad = angleDeg * PI.toFloat() / 180f
            val speed = (380f + rng.nextFloat() * 440f) * density
            p.x = baseX + (rng.nextFloat() - 0.5f) * 28f * density
            p.y = originY + (rng.nextFloat() - 0.5f) * 14f * density
            p.vx = cos(rad) * speed + dir * rng.nextFloat() * 65f * density
            p.vy = sin(rad) * speed - gravity * 0.14f
            p.shape = i % 3
            when (p.shape) {
                0 -> {
                    p.w = (6f + rng.nextFloat() * 5f) * density
                    p.h = (4f + rng.nextFloat() * 4f) * density
                }
                1 -> {
                    p.w = (10f + rng.nextFloat() * 6f) * density
                    p.h = (3.5f + rng.nextFloat() * 2f) * density
                }
                else -> {
                    p.w = (5f + rng.nextFloat() * 4f) * density
                    p.h = (5f + rng.nextFloat() * 4f) * density
                }
            }
            p.angle = rng.nextFloat() * 360f
            p.angularVel = (rng.nextFloat() - 0.5f) * 420f
            p.tiltPhase = rng.nextFloat() * (2f * PI.toFloat())
            p.tiltSpeed = 5f + rng.nextFloat() * 7f
            p.swayPhase = rng.nextFloat() * (2f * PI.toFloat())
            p.swayAmp = (18f + rng.nextFloat() * 34f) * density
            p.color = palette[rng.nextInt(palette.size)]
            p.age = 0f
            p.life = 1.85f + rng.nextFloat() * 0.65f
            p.active = true
        }
        start()
    }

    private fun start() {
        if (running) return
        running = true
        lastFrameNs = 0L
        visibility = VISIBLE
        choreographer.postFrameCallback(frameCallback)
    }

    fun stop() {
        running = false
        choreographer.removeFrameCallback(frameCallback)
        for (p in particles) p.active = false
        invalidate()
    }

    private fun step(dt: Float): Int {
        val gravity = 820f * density
        val drag = 1f - (1.85f * dt).coerceAtMost(0.25f)
        var alive = 0
        for (p in particles) {
            if (!p.active) continue
            p.age += dt
            if (p.age >= p.life) {
                p.active = false
                continue
            }
            p.vx *= drag
            p.vy = p.vy * drag + gravity * dt
            p.x += (p.vx + sin(p.swayPhase + p.age * 4.2f) * p.swayAmp) * dt
            p.y += p.vy * dt
            p.angle += p.angularVel * dt
            p.tiltPhase += p.tiltSpeed * dt
            alive++
        }
        return alive
    }

    override fun onDraw(canvas: Canvas) {
        if (!running) return
        for (p in particles) {
            if (!p.active) continue
            val t = p.age / p.life
            val alpha = if (t < 0.72f) 1f else 1f - ((t - 0.72f) / 0.28f).coerceIn(0f, 1f)
            if (alpha <= 0.01f) continue
            val flip = cos(p.tiltPhase).let { if (kotlin.math.abs(it) < 0.12f) 0.12f else it }
            paint.color = p.color
            paint.alpha = (alpha * 255f).toInt().coerceIn(0, 255)
            canvas.save()
            canvas.translate(p.x, p.y)
            canvas.rotate(p.angle)
            canvas.scale(1f, flip)
            val hw = p.w * 0.5f
            val hh = p.h * 0.5f
            drawRect.set(-hw, -hh, hw, hh)
            when (p.shape) {
                1 -> canvas.drawRoundRect(drawRect, hh, hh, paint)
                2 -> {
                    canvas.rotate(35f)
                    canvas.drawRoundRect(drawRect, density, density, paint)
                }
                else -> canvas.drawRect(drawRect, paint)
            }
            canvas.restore()
        }
    }

    override fun onDetachedFromWindow() {
        stop()
        onFinished = null
        super.onDetachedFromWindow()
    }

    companion object {
        private val MATERIAL_DARK_COLORS = intArrayOf(
            0xFFCFBCFF.toInt(),
            0xFFE8DEFF.toInt(),
            0xFFB6CCFF.toInt(),
            0xFFF4BBDD.toInt(),
            0xFFA995E8.toInt(),
            0xFFF8F5FF.toInt(),
        )
        private val MATERIAL_LIGHT_COLORS = intArrayOf(
            0xFF655096.toInt(),
            0xFF8A6BC9.toInt(),
            0xFFA37CD8.toInt(),
            0xFF647AC7.toInt(),
            0xFFD47CAF.toInt(),
            0xFFB59BE9.toInt(),
        )
        private val CLASSIC_COLORS = intArrayOf(
            0xFFFFFFFF.toInt(),
            0xFFE5E7E9.toInt(),
            0xFFBDBDBD.toInt(),
            0xFF787878.toInt(),
            0xFF424242.toInt(),
            0xFF8DBDC5.toInt(),
            0xFF91D4BC.toInt(),
        )
    }
}
