package space.deytt.connect

import android.app.Activity
import android.view.animation.PathInterpolator

internal object OnboardingMotion {
    val EASE_APPEAR by lazy { PathInterpolator(0.16f, 1f, 0.3f, 1f) }
    val EASE_LAYOUT by lazy { PathInterpolator(0.65f, 0f, 0.15f, 1f) }
    val EASE_MOVE by lazy { PathInterpolator(0.22f, 0.8f, 0.2f, 1f) }
    val EASE_EXIT by lazy { PathInterpolator(0.4f, 0f, 1f, 1f) }

    fun isMotionEnabled(activity: Activity): Boolean = with(DeyttUi) { activity.motionAllowed() }

    fun lerp(start: Float, end: Float, fraction: Float): Float =
        start + (end - start) * fraction

    fun segment(elapsed: Long, startMs: Long, endMs: Long): Float {
        if (endMs <= startMs) return if (elapsed >= endMs) 1f else 0f
        return ((elapsed - startMs) / (endMs - startMs).toFloat()).coerceIn(0f, 1f)
    }
}
