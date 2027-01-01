package space.deytt.connect

import android.content.Context
import android.graphics.Color
import android.view.View
import android.view.ViewGroup
import android.widget.FrameLayout
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat

/**
 * Full-screen onboarding container layered on top of MainActivity.globeStage.
 * Owns window insets and the shared globe layer during transitions.
 */
internal class OnboardingHostView(context: Context) : FrameLayout(context) {
    val backgroundLayer = FrameLayout(context)
    val globeClipLayer = FrameLayout(context)
    val sceneLayer = FrameLayout(context)

    var topInsetPx: Int = 0
        private set
    var bottomInsetPx: Int = 0
        private set
    var onInsetsChanged: ((top: Int, bottom: Int) -> Unit)? = null

    init {
        tag = "onboarding-host"
        isClickable = true
        isFocusable = true
        clipChildren = false
        clipToPadding = false
        setBackgroundColor(Color.TRANSPARENT)

        addView(backgroundLayer, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT))
        globeClipLayer.clipChildren = false
        globeClipLayer.clipToPadding = false
        addView(globeClipLayer, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT))
        addView(sceneLayer, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT))

        ViewCompat.setOnApplyWindowInsetsListener(this) { _, insets ->
            val bars = insets.getInsets(WindowInsetsCompat.Type.systemBars() or WindowInsetsCompat.Type.displayCutout())
            if (bars.top != topInsetPx || bars.bottom != bottomInsetPx) {
                topInsetPx = bars.top
                bottomInsetPx = bars.bottom
                onInsetsChanged?.invoke(topInsetPx, bottomInsetPx)
            }
            insets
        }
        addOnAttachStateChangeListener(object : OnAttachStateChangeListener {
            override fun onViewAttachedToWindow(v: View) {
                ViewCompat.requestApplyInsets(v)
            }
            override fun onViewDetachedFromWindow(v: View) = Unit
        })
    }

    fun attachGlobe(globe: RouteGlobeView) {
        (globe.parent as? ViewGroup)?.removeView(globe)
        globe.setBackdropStage(false)
        globe.setBackdropProgress(0f)
        globe.setOverviewMode(true)
        globeClipLayer.addView(globe, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT))
    }

    fun clearScene() {
        sceneLayer.removeAllViews()
    }

    fun showScene(view: View) {
        sceneLayer.removeAllViews()
        sceneLayer.addView(view, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT))
    }
}
