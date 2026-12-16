package space.deytt.connect

import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.Rect
import android.graphics.RectF
import android.os.SystemClock
import android.text.Editable
import android.text.Spannable
import android.text.TextWatcher
import android.text.style.ReplacementSpan
import android.view.View
import android.view.ViewTreeObserver
import android.widget.TextView

/** Keeps each pending metric in its own text slot, including wrapped lines. */
internal class InlineMetricProgress(private val label: TextView) {
    private var loading = false
    private var paused = false
    private var hasSlots = false
    private var framePosted = false
    private var visibilityObserver: ViewTreeObserver? = null
    private val startedAt = SystemClock.uptimeMillis()
    private val spinnerPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.STROKE
        strokeCap = Paint.Cap.ROUND
    }
    private val fontMetrics = Paint.FontMetrics()
    private val visibleRect = Rect()
    private val arcBounds = RectF()
    private val layoutChanged = ViewTreeObserver.OnGlobalLayoutListener { updateAnimation() }
    private val focusChanged = ViewTreeObserver.OnWindowFocusChangeListener { updateAnimation() }
    private val scrollChanged = ViewTreeObserver.OnScrollChangedListener { updateAnimation() }
    // Essential progress uses opacity only and remains visible when decorative motion is disabled.
    private val frame = object : Runnable {
        override fun run() {
            framePosted = false
            if (!canAnimate()) return
            label.invalidate()
            updateAnimation()
        }
    }

    init {
        label.setText(label.text, TextView.BufferType.SPANNABLE)
        label.addTextChangedListener(object : TextWatcher {
            override fun beforeTextChanged(text: CharSequence?, start: Int, count: Int, after: Int) = Unit
            override fun onTextChanged(text: CharSequence?, start: Int, before: Int, count: Int) = Unit
            override fun afterTextChanged(text: Editable?) { updateSpans() }
        })
        label.addOnAttachStateChangeListener(object : View.OnAttachStateChangeListener {
            override fun onViewAttachedToWindow(view: View) { observeVisibility(); updateAnimation() }
            override fun onViewDetachedFromWindow(view: View) {
                visibilityObserver?.takeIf { it.isAlive }?.apply {
                    removeOnGlobalLayoutListener(layoutChanged)
                    removeOnWindowFocusChangeListener(focusChanged)
                    removeOnScrollChangedListener(scrollChanged)
                }
                visibilityObserver = null
                label.removeCallbacks(frame)
                framePosted = false
            }
        })
        if (label.isAttachedToWindow) observeVisibility()
    }

    fun isLoading(): Boolean = loading

    fun setLoading(value: Boolean) {
        if (loading == value) { updateAnimation(); return }
        loading = value
        updateSpans()
    }

    fun setPaused(value: Boolean) {
        paused = value
        updateAnimation()
    }

    private fun observeVisibility() {
        if (visibilityObserver != null) return
        visibilityObserver = label.viewTreeObserver.also {
            it.addOnGlobalLayoutListener(layoutChanged)
            it.addOnWindowFocusChangeListener(focusChanged)
            it.addOnScrollChangedListener(scrollChanged)
        }
    }

    private fun updateSpans() {
        val text = label.text as? Spannable ?: return
        val previous = text.getSpans(0, text.length, LoadingSpan::class.java)
        previous.forEach(text::removeSpan)
        hasSlots = false
        if (loading) for (index in text.indices) if (text[index] == '—') {
            text.setSpan(LoadingSpan(), index, index + 1, Spannable.SPAN_EXCLUSIVE_EXCLUSIVE)
            hasSlots = true
        }
        val targetLayer = if (loading && hasSlots) View.LAYER_TYPE_SOFTWARE else View.LAYER_TYPE_NONE
        if (label.layerType != targetLayer) {
            label.setLayerType(targetLayer, null)
        }
        if (previous.isNotEmpty() || hasSlots) label.requestLayout()
        label.invalidate()
        updateAnimation()
    }

    private fun updateAnimation() {
        if (canAnimate()) {
            if (!framePosted) { framePosted = true; label.postOnAnimation(frame) }
        } else {
            label.removeCallbacks(frame)
            framePosted = false
        }
    }

    private fun canAnimate(): Boolean = loading && hasSlots && !paused &&
        label.isAttachedToWindow && label.isShown && label.windowVisibility == View.VISIBLE && label.getGlobalVisibleRect(visibleRect)

    private inner class LoadingSpan : ReplacementSpan() {
        private fun size(paint: Paint): Float = paint.textSize * 1.2f

        override fun getSize(paint: Paint, text: CharSequence?, start: Int, end: Int, fm: Paint.FontMetricsInt?): Int =
            kotlin.math.ceil(size(paint) + label.resources.displayMetrics.density * 2f).toInt()

        override fun draw(canvas: Canvas, text: CharSequence?, start: Int, end: Int, x: Float, top: Int, y: Int, bottom: Int, paint: Paint) {
            val diameter = size(paint) * 0.92f
            paint.getFontMetrics(fontMetrics)
            spinnerPaint.color = DeyttUi.TEXT
            spinnerPaint.alpha = paint.alpha
            spinnerPaint.strokeWidth = diameter * 0.11f
            val cx = x + size(paint) / 2f
            val cy = y + (fontMetrics.ascent + fontMetrics.descent) / 2f
            val radius = (diameter - spinnerPaint.strokeWidth) / 2f
            arcBounds.set(cx - radius, cy - radius, cx + radius, cy + radius)
            val startAngle = ((SystemClock.uptimeMillis() - startedAt) % 850L) / 850f * 360f
            canvas.drawArc(arcBounds, startAngle, 260f, false, spinnerPaint)
        }
    }
}
