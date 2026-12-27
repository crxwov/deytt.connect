package space.deytt.connect

import android.app.Activity
import android.animation.ValueAnimator
import android.content.Context
import android.content.Intent
import android.content.res.ColorStateList
import android.graphics.Canvas
import android.graphics.Bitmap
import android.graphics.Color
import android.graphics.ColorFilter
import android.graphics.Outline
import android.graphics.Paint
import android.graphics.Path
import android.graphics.PixelFormat
import android.graphics.RectF
import android.graphics.Typeface
import android.graphics.drawable.ColorDrawable
import android.graphics.drawable.Drawable
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.RippleDrawable
import android.graphics.drawable.StateListDrawable
import android.os.Build
import android.os.SystemClock
import android.view.Gravity
import android.view.MotionEvent
import android.view.View
import android.view.ViewConfiguration
import android.view.ViewGroup
import android.view.VelocityTracker
import android.view.animation.PathInterpolator
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.Space
import android.widget.TextView
import android.webkit.WebView
import space.deytt.connect.AppLanguage.uiCopy
import androidx.core.view.ViewCompat
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import kotlin.math.roundToInt
import kotlin.math.sin


internal fun Activity.topLevelIndex(): Int = when (this) {
    is MainActivity -> 0
    is RoutesActivity -> 1
    is ProfileActivity -> 2
    is SettingsActivity -> 3
    else -> -1
}

internal fun Activity.navigateTopLevel(index: Int) {
    val current = topLevelIndex()
    val destination = when (index) {
        0 -> MainActivity::class.java
        1 -> RoutesActivity::class.java
        2 -> ProfileActivity::class.java
        3 -> SettingsActivity::class.java
        else -> return
    }
    if (index == current) return
    startActivity(Intent(this, destination).addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP))
    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O && !ValueAnimator.areAnimatorsEnabled()) {
        overridePendingTransition(0, 0)
    } else if (index > current) {
        overridePendingTransition(R.anim.page_enter_from_right, R.anim.page_exit_to_left)
    } else {
        overridePendingTransition(R.anim.page_enter_from_left, R.anim.page_exit_to_right)
    }
}

internal const val PAGE_SWIPE_BLOCK_TAG = "deytt-page-swipe-block"

internal class PageSwipeFrame(
    context: Context,
    private val swipeContent: View,
    private val currentPage: Int,
    private val onNavigate: (Int) -> Unit,
) : FrameLayout(context) {
    private val touchSlop = ViewConfiguration.get(context).scaledTouchSlop
    private val edgeWidth = 28f * resources.displayMetrics.density
    private val density = resources.displayMetrics.density
    private var velocityTracker: VelocityTracker? = null
    private var settleAnimator: ValueAnimator? = null
    private var startX = 0f
    private var startY = 0f
    private var dragOriginX = 0f
    private var candidate = false
    private var intercepted = false
    private var skipNextTouchMove = false

    init {
        isClickable = true
    }

    override fun onWindowFocusChanged(hasWindowFocus: Boolean) {
        super.onWindowFocusChanged(hasWindowFocus)
        if (hasWindowFocus && !intercepted) resetSwipeOffset()
    }

    override fun onWindowVisibilityChanged(visibility: Int) {
        super.onWindowVisibilityChanged(visibility)
        if (visibility == View.VISIBLE && !intercepted) resetSwipeOffset()
    }

    override fun onInterceptTouchEvent(event: MotionEvent): Boolean {
        when (event.actionMasked) {
            MotionEvent.ACTION_DOWN -> {
                settleAnimator?.cancel()
                settleAnimator = null
                velocityTracker?.recycle()
                velocityTracker = VelocityTracker.obtain().also { it.addMovement(event) }
                startX = event.x
                startY = event.y
                dragOriginX = swipeContent.translationX
                candidate = event.x > edgeWidth && event.x < width - edgeWidth && !blocksSwipeAt(event.x, event.y)
                intercepted = false
                skipNextTouchMove = false
            }
            MotionEvent.ACTION_MOVE -> {
                velocityTracker?.addMovement(event)
                if (candidate) {
                    val dx = event.x - startX
                    val dy = event.y - startY
                    if (kotlin.math.abs(dx) > touchSlop && kotlin.math.abs(dx) > kotlin.math.abs(dy) * 1.35f) {
                        intercepted = true
                        skipNextTouchMove = true
                        parent?.requestDisallowInterceptTouchEvent(true)
                        return true
                    }
                    if (kotlin.math.abs(dy) > touchSlop) candidate = false
                }
            }
            MotionEvent.ACTION_POINTER_DOWN -> candidate = false
            MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> finishTracking()
        }
        return super.onInterceptTouchEvent(event)
    }

    override fun onTouchEvent(event: MotionEvent): Boolean {
        if (!intercepted) return super.onTouchEvent(event)
        when (event.actionMasked) {
            MotionEvent.ACTION_MOVE -> {
                if (skipNextTouchMove) {
                    skipNextTouchMove = false
                } else {
                    velocityTracker?.addMovement(event)
                }
                val dx = event.x - startX
                val step = if (dx < 0f) 1 else -1
                val targetExists = currentPage + step in 0..3
                val resistance = if (targetExists) 1f else 0.18f
                val limit = width * 0.88f
                swipeContent.translationX = dragOriginX + (dx * resistance).coerceIn(-limit, limit)
                return true
            }
            MotionEvent.ACTION_UP -> {
                velocityTracker?.addMovement(event)
                velocityTracker?.computeCurrentVelocity(1000)
                val dx = event.x - startX
                val direction = if (dx < 0f) 1 else -1
                val targetExists = currentPage + direction in 0..3
                val distance = kotlin.math.abs(dx)
                val velocityX = velocityTracker?.xVelocity ?: 0f
                val threshold = maxOf(24f * density, width * 0.06f)
                val flingDistance = maxOf(18f * density, touchSlop * 1.5f)
                val fling = distance >= flingDistance &&
                    kotlin.math.sign(velocityX) == kotlin.math.sign(dx) &&
                    kotlin.math.abs(velocityX) >= 650f * density
                if (targetExists && (distance >= threshold || fling)) {
                    finishTracking()
                    onNavigate(direction)
                } else {
                    finishTracking()
                    settleContentBack()
                }
                return true
            }
            MotionEvent.ACTION_CANCEL, MotionEvent.ACTION_POINTER_DOWN -> {
                finishTracking()
                settleContentBack()
                return true
            }
            else -> return true
        }
    }

    private fun settleContentBack() {
        val start = swipeContent.translationX
        if (start == 0f) return
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O && !ValueAnimator.areAnimatorsEnabled()) {
            swipeContent.translationX = 0f
            return
        }
        settleAnimator = ValueAnimator.ofFloat(start, 0f).apply {
            duration = 150L
            interpolator = PathInterpolator(.22f, 1f, .36f, 1f)
            addUpdateListener { swipeContent.translationX = it.animatedValue as Float }
            start()
        }
    }

    private fun resetSwipeOffset() {
        settleAnimator?.cancel()
        settleAnimator = null
        swipeContent.translationX = 0f
    }

    private fun finishTracking() {
        velocityTracker?.recycle()
        velocityTracker = null
        candidate = false
        intercepted = false
        skipNextTouchMove = false
        parent?.requestDisallowInterceptTouchEvent(false)
    }

    private fun blocksSwipeAt(x: Float, y: Float): Boolean = blocksSwipeIn(this, x, y, inspectSelf = false)

    private fun blocksSwipeIn(view: View, x: Float, y: Float, inspectSelf: Boolean = true): Boolean {
        if (x < 0f || y < 0f || x >= view.width || y >= view.height || view.visibility != View.VISIBLE) return false
        if (inspectSelf && (view.tag == PAGE_SWIPE_BLOCK_TAG || view is WebView)) return true
        if (view is ViewGroup) {
            for (index in view.childCount - 1 downTo 0) {
                val child = view.getChildAt(index)
                val scrollOffset = if (view is ScrollView) view.scrollY else 0
                if (blocksSwipeIn(child, x - child.left, y - child.top + scrollOffset)) return true
            }
        }
        return false
    }
}

internal class NetworkAtmosphereDrawable(
    context: Context,
    private val referenceHeightPx: Int? = null,
    private val allowMotion: Boolean = true,
    private val backgroundColor: Int = DeyttUi.BG,
) : Drawable() {
    private data class Star(
        val x: Float,
        val y: Float,
        val radius: Float,
        val alpha: Int,
        val phase: Float,
        val period: Float,
        val tint: Int,
    )

    private val density = context.resources.displayMetrics.density
    private val starPaint = Paint(Paint.ANTI_ALIAS_FLAG)
    private val stars = Array(128) { index ->
        val random = java.util.Random(0x44D7L + index * 7919L)
        Star(
            x = random.nextFloat(),
            y = random.nextFloat(),
            radius = (.3f + random.nextFloat().let { it * it } * 1.3f) * density,
            alpha = 32 + random.nextInt(129),
            phase = random.nextFloat() * (Math.PI * 2).toFloat(),
            period = 5.5f + random.nextFloat() * 9f,
            tint = if (index % 4 == 0) DeyttUi.MUTED else DeyttUi.TEXT,
        )
    }
    private var drawableAlpha = 255
    private var motionEnabled = false
    private var colorFilter: ColorFilter? = null
    private val tick: Runnable = object : Runnable {
        override fun run() {
            if (motionEnabled) {
                invalidateSelf()
                scheduleSelf(this, SystemClock.uptimeMillis() + 25L)
            }
        }
    }

    fun setMotionEnabled(enabled: Boolean) {
        val systemAllowsMotion = Build.VERSION.SDK_INT < Build.VERSION_CODES.O || ValueAnimator.areAnimatorsEnabled()
        val shouldRun = allowMotion && enabled && systemAllowsMotion
        if (motionEnabled == shouldRun) return
        motionEnabled = shouldRun
        if (shouldRun) scheduleSelf(tick, SystemClock.uptimeMillis() + 25L) else unscheduleSelf(tick)
        invalidateSelf()
    }

    override fun draw(canvas: Canvas) {
        val area = bounds
        if (area.isEmpty) return
        // The shared backdrop can have unclipped parents; never paint over sibling controls.
        val saveCount = canvas.save()
        canvas.clipRect(area)
        canvas.drawColor(backgroundColor)
        val seconds = if (motionEnabled) SystemClock.uptimeMillis() / 1000f else 0f
        val atmosphereHeight = (referenceHeightPx ?: area.height()).toFloat()
        stars.forEach { star ->
            val twinkle = if (motionEnabled) .57f + .43f * ((sin(seconds * (6.2831855f / star.period) + star.phase) + 1f) * .5f) else .74f
            val alpha = (star.alpha * twinkle * drawableAlpha / 255f).toInt().coerceIn(0, 255)
            val x = area.left + area.width() * star.x
            val y = area.top + atmosphereHeight * star.y
            starPaint.color = star.tint
            starPaint.alpha = alpha
            starPaint.colorFilter = colorFilter
            canvas.drawCircle(x, y, star.radius, starPaint)
        }
        canvas.restoreToCount(saveCount)
    }

    override fun setAlpha(alpha: Int) { drawableAlpha = alpha.coerceIn(0, 255); invalidateSelf() }
    override fun setColorFilter(colorFilter: ColorFilter?) { this.colorFilter = colorFilter; invalidateSelf() }
    @Deprecated("Deprecated in Android")
    override fun getOpacity(): Int = PixelFormat.OPAQUE
}

internal enum class NavGlyph { HOME, MAP, PROFILE, SETTINGS }

internal class NavGlyphView(context: android.content.Context, private val glyph: NavGlyph, color: Int) : View(context) {
        private val paint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
            style = Paint.Style.STROKE
            strokeWidth = resources.displayMetrics.density * 1.8f
            strokeCap = Paint.Cap.ROUND
            strokeJoin = Paint.Join.ROUND
            this.color = color
        }
        private val path = Path()
        private val density = resources.displayMetrics.density

        fun setColor(color: Int) {
            if (paint.color != color) {
                paint.color = color
                invalidate()
            }
        }

        override fun onDraw(canvas: Canvas) {
            super.onDraw(canvas)
            val s = density
            val cx = width / 2f
            val cy = height / 2f
            when (glyph) {
                NavGlyph.HOME -> {
                    path.reset()
                    path.moveTo(cx - 7 * s, cy - .5f * s)
                    path.lineTo(cx, cy - 7 * s)
                    path.lineTo(cx + 7 * s, cy - .5f * s)
                    path.lineTo(cx + 5.5f * s, cy - .5f * s)
                    path.lineTo(cx + 5.5f * s, cy + 6 * s)
                    path.lineTo(cx + 1.5f * s, cy + 6 * s)
                    path.lineTo(cx + 1.5f * s, cy + 2 * s)
                    path.lineTo(cx - 1.5f * s, cy + 2 * s)
                    path.lineTo(cx - 1.5f * s, cy + 6 * s)
                    path.lineTo(cx - 5.5f * s, cy + 6 * s)
                    path.lineTo(cx - 5.5f * s, cy - .5f * s)
                    canvas.drawPath(path, paint)
                }
                NavGlyph.MAP -> {
                    path.reset()
                    path.moveTo(cx, cy + 7 * s)
                    path.cubicTo(cx - 2 * s, cy + 3 * s, cx - 6.5f * s, cy - 1 * s, cx - 6.5f * s, cy - 4 * s)
                    path.cubicTo(cx - 6.5f * s, cy - 11 * s, cx + 6.5f * s, cy - 11 * s, cx + 6.5f * s, cy - 4 * s)
                    path.cubicTo(cx + 6.5f * s, cy - 1 * s, cx + 2 * s, cy + 3 * s, cx, cy + 7 * s)
                    path.close()
                    canvas.drawPath(path, paint)
                    canvas.drawCircle(cx, cy - 4 * s, 1.8f * s, paint)
                }
                NavGlyph.PROFILE -> {
                    canvas.drawCircle(cx, cy - 3.5f * s, 3.1f * s, paint)
                    path.reset()
                    path.moveTo(cx - 7 * s, cy + 7 * s)
                    path.cubicTo(cx - 6 * s, cy + .5f * s, cx + 6 * s, cy + .5f * s, cx + 7 * s, cy + 7 * s)
                    canvas.drawPath(path, paint)
                }
                NavGlyph.SETTINGS -> {
                    canvas.drawCircle(cx, cy, 4 * s, paint)
                    for (index in 0 until 8) {
                        val angle = Math.toRadians(index * 45.0)
                        val inner = 5.5f * s
                        val outer = 7.5f * s
                        canvas.drawLine(
                            cx + kotlin.math.cos(angle).toFloat() * inner,
                            cy + kotlin.math.sin(angle).toFloat() * inner,
                            cx + kotlin.math.cos(angle).toFloat() * outer,
                            cy + kotlin.math.sin(angle).toFloat() * outer,
                            paint,
                        )
                    }
                }
            }
        }
    }
