package space.deytt.connect

import android.app.Activity
import android.app.Instrumentation
import android.os.Bundle
import android.os.Handler
import android.view.View
import android.widget.FrameLayout

/** Native view checks without reading profiles or invoking VPN commands. */
class DaytiInstrumentation : Instrumentation() {
    override fun onCreate(arguments: Bundle?) { super.onCreate(arguments); start() }

    override fun onStart() {
        val result = Bundle()
        var failure: Throwable? = null
        runOnMainSync {
            try {
                val type = Class.forName("space.deytt.connect.DaytiMascotView", true, targetContext.classLoader)
                val pet = type.getConstructor(android.content.Context::class.java).newInstance(targetContext) as View
                fun field(name: String) = type.getDeclaredField(name).apply { isAccessible = true }
                fun call(name: String) = type.getMethod(name).invoke(pet)
                fun ticking() = field("isTicking").getBoolean(pet)
                val parent = FrameLayout(targetContext)
                parent.layout(0, 0, 600, 1000)
                parent.addView(pet)
                call("show")
                type.getDeclaredMethod("startPhysics").apply { isAccessible = true }.invoke(pet)
                check(ticking()) { "Fixture did not start physics" }
                type.getDeclaredMethod("onDetachedFromWindow").apply { isAccessible = true }.invoke(pet)
                check(!ticking()) { "Detached mascot keeps its physics loop alive" }
                call("show")
                val sprite = field("spriteView").get(pet) as View
                check(sprite.isFocusable && !sprite.contentDescription.isNullOrBlank())
                check(sprite.performClick()) { "Mascot must support accessibility click" }
                type.getMethod("setMotionEnabled", Boolean::class.javaPrimitiveType).invoke(pet, false)
                type.getDeclaredMethod("startPhysics").apply { isAccessible = true }.invoke(pet)
                check(!ticking()) { "Reduced motion must prevent the physics loop" }
                check(pet.visibility == View.VISIBLE) { "Reduced motion should keep the mascot visible" }
                check(pet.translationY < 800f) { "Static mascot must remain above the bottom navigation" }
                type.getMethod("setMotionEnabled", Boolean::class.javaPrimitiveType).invoke(pet, true)
                call("hide")
                val handler = field("handler").get(pet) as Handler
                for (name in listOf("roamRunnable", "roamHopRunnable", "edgeWalkRunnable", "hideSpeechRunnable", "settleSleepRunnable", "finishSleepRunnable", "wakeSleepRunnable")) {
                    check(!handler.hasCallbacks(field(name).get(pet) as Runnable)) { "Hidden mascot retains $name" }
                }
                check(!ticking())
                check(pet.visibility == View.GONE)
                parent.removeView(pet)
                result.putString("result", "PASS: detach, reduced motion, hide callback cleanup")
            } catch (error: Throwable) { failure = error }
        }
        if (failure != null) {
            result.putString("failure", failure.toString())
            finish(Activity.RESULT_CANCELED, result)
        } else finish(Activity.RESULT_OK, result)
    }
}
