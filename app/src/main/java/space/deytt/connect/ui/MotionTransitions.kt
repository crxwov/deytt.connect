package space.deytt.connect

import android.animation.ValueAnimator
import android.animation.StateListAnimator
import android.app.Activity
import android.widget.ImageView
import android.widget.LinearLayout
import android.view.View
import android.widget.TextView
import space.deytt.connect.DeyttUi.dp
import space.deytt.connect.DeyttUi.motionAllowed

internal fun Activity.animateTextSwap(view: TextView, value: String) {
    if (view.text?.toString() == value) return

    view.text = value
    if (!view.isShown || !motionAllowed()) return
    view.animate().cancel()
    view.alpha = 0.35f
    view.translationY = dp(8).toFloat()
    view.scaleX = 0.94f
    view.scaleY = 0.94f
    view.animate().alpha(1f).translationY(0f).scaleX(1f).scaleY(1f)
        .setDuration(260L).setInterpolator(DeyttUi.appleSpring).start()
}

internal fun Activity.animateBadge(view: View) {
    if (!view.isShown || !motionAllowed()) return
    view.animate().cancel()
    view.scaleX = 0.72f
    view.scaleY = 0.72f
    view.rotation = -10f
    view.animate().scaleX(1f).scaleY(1f).rotation(0f)
        .setDuration(360L).setInterpolator(DeyttUi.appleSpring).start()
}

internal fun Activity.bindExpressiveIcon(row: LinearLayout) {
    if (DeyttUi.style != InterfaceStyle.MATERIAL || !motionAllowed()) return
    val icon = row.getChildAt(0) as? ImageView ?: return
    if (icon.clipToOutline) return // Keep account photos clipped to their own outline.
    val badge = PetalBadge(DeyttUi.SURFACE_2).apply { level = 10000 }
    icon.background = badge
    icon.isDuplicateParentStateEnabled = true
    icon.stateListAnimator = StateListAnimator().apply {
        fun morph(pressed: Boolean) = ValueAnimator.ofFloat(0f, 1f).apply {
            var from = 10000
            val to = if (pressed) 0 else 10000
            addListener(object : android.animation.AnimatorListenerAdapter() {
                override fun onAnimationStart(animation: android.animation.Animator) { from = badge.level }
            })
            addUpdateListener {
                badge.level = from + ((to - from) * it.animatedFraction).toInt()
                icon.rotation = (badge.level / 10000f - 1f) * 14f
            }
            duration = if (pressed) 100L else 320L
            interpolator = DeyttUi.appleEase
        }
        addState(intArrayOf(android.R.attr.state_pressed), morph(true))
        addState(intArrayOf(), morph(false))
    }
}
