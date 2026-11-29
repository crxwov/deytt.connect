package space.deytt.connect

import android.app.Activity
import android.app.Instrumentation
import android.content.Intent
import android.os.Bundle
import android.os.SystemClock
import android.view.View
import android.widget.FrameLayout

/** Physical-device checks; never prints account tokens or route configuration. */
class MobileAcceptanceInstrumentation : Instrumentation() {
    private var action = "motion"
    override fun onCreate(arguments: Bundle?) { action = arguments?.getString("action") ?: "motion"; super.onCreate(arguments); start() }
    override fun onStart() {
        val result = Bundle()
        try {
            if (action == "motion") {
                var failure: Throwable? = null
                runOnMainSync {
                    try {
                        val pet = DaytiMascotView(targetContext)
                        val type = pet.javaClass
                        fun number(name: String) = type.getDeclaredField(name).apply { isAccessible = true }.getFloat(pet)
                        val scale = number("boxWidth") / 96f
                        check(kotlin.math.abs(number("gravity") / scale - 1500f) < 0.1f) { "Android gravity does not match the desktop sprite scale" }
                        result.putString("result", "PASS: desktop physics scale")
                    } catch (error: Throwable) { failure = error }
                }
                failure?.let { throw it }
            } else if (action == "nap") {
                val main = startActivitySync(Intent(targetContext, MainActivity::class.java).putExtra(MainActivity.EXTRA_START_TAB, 0).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) as MainActivity
                var failure: Throwable? = null
                lateinit var pet: DaytiMascotView
                fun call(name: String) = pet.javaClass.getDeclaredMethod(name).apply { isAccessible = true }.invoke(pet)
                fun field(name: String) = pet.javaClass.getDeclaredField(name).apply { isAccessible = true }
                runOnMainSync {
                    try {
                        pet = MainActivity::class.java.getDeclaredField("daytiMascot").apply { isAccessible = true }.get(main) as DaytiMascotView
                        pet.setMotionEnabled(true); pet.show()
                        val button = main.window.decorView.findViewWithTag<View>("home-refresh") ?: error("Measure button missing")
                        val host = pet.parent as android.view.ViewGroup
                        val buttonAt = IntArray(2).also(button::getLocationInWindow)
                        val parentAt = IntArray(2).also(host::getLocationInWindow)
                        field("posX").setFloat(pet, buttonAt[0] - parentAt[0] + button.width / 2f - field("boxWidth").getFloat(pet) / 2f)
                        field("posY").setFloat(pet, buttonAt[1] - parentAt[1] - field("footOffset").getFloat(pet))
                        field("supportId").set(pet, "measure")
                        call("applyPosition"); call("startSleep")
                    } catch (error: Throwable) { failure = error }
                }
                failure?.let { throw it }
                val napDeadline = SystemClock.elapsedRealtime() + 6000L
                var settled = false
                while (!settled && SystemClock.elapsedRealtime() < napDeadline) {
                    SystemClock.sleep(200)
                    runOnMainSync { settled = field("sleepFrame").getInt(pet) == 2 }
                }
                runOnMainSync {
                    try {
                        check(field("state").get(pet).toString() == "SLEEPING")
                        check(field("sleepFrame").getInt(pet) == 2) { "Must finish lying down; frame=${field("sleepFrame").getInt(pet)}" }
                        check(!(field("handler").get(pet) as android.os.Handler).hasCallbacks(field("roamRunnable").get(pet) as Runnable)) { "Old roaming timer must not interrupt a nap" }
                        check(field("sleepBitmap").get(pet) != null)
                        check(!field("isTicking").getBoolean(pet)) { "Sleep cannot run walking physics" }
                    } catch (error: Throwable) { failure = error }
                }
                failure?.let { throw it }
                val image = uiAutomation.takeScreenshot()
                val file = java.io.File(targetContext.getExternalFilesDir(null), "deytty-sleep-qa.png")
                file.outputStream().use { image.compress(android.graphics.Bitmap.CompressFormat.PNG, 100, it) }; image.recycle()
                runOnMainSync {
                    try {
                        val sprite = field("spriteView").get(pet) as View
                        check(sprite.performClick())
                        check(field("state").get(pet).toString() != "SLEEPING") { "Touch must wake the mascot" }
                        call("stopPhysics"); call("roam")
                        check(field("pose").get(pet).toString() == "HAPPY") { "A short reaction precedes roaming" }
                        pet.hide()
                        check(!(field("handler").get(pet) as android.os.Handler).hasCallbacks(field("roamHopRunnable").get(pet) as Runnable))
                        pet.show(); call("startSleep"); pet.setMotionEnabled(false)
                        check(field("sleepAnimation").get(pet) == null) { "Reduced motion cancels breathing" }
                        pet.hide()
                        val handler = field("handler").get(pet) as android.os.Handler
                        for (name in listOf("settleSleepRunnable", "finishSleepRunnable", "wakeSleepRunnable")) {
                            check(!handler.hasCallbacks(field(name).get(pet) as Runnable))
                        }
                    } catch (error: Throwable) { failure = error }
                }
                failure?.let { throw it }
                result.putString("result", "PASS: lying sleep, no walking loop, touch wake, reduced motion and hide cleanup")
                result.putString("image", file.absolutePath)
            } else {
                val main = startActivitySync(Intent(targetContext, MainActivity::class.java).putExtra(MainActivity.EXTRA_START_TAB, 0).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) as MainActivity
                val getter = MainActivity::class.java.getDeclaredMethod("getHomeMetricsCoordinator").apply { isAccessible = true }
                val home = getter.invoke(main) as HomeMetricsCoordinator
                fun onMain(check: () -> Unit) {
                    var failure: Throwable? = null
                    runOnMainSync { try { check() } catch (error: Throwable) { failure = error } }
                    failure?.let { throw it }
                }
                onMain {
                    val button = main.window.decorView.findViewWithTag<View>("connection-action") ?: error("Home action missing")
                    if (VpnStateStore(main).read().phase != VpnPhase.CONNECTED) button.performClick()
                }
                val deadline = SystemClock.elapsedRealtime() + 25_000L
                while (VpnStateStore(main).read().phase != VpnPhase.CONNECTED && SystemClock.elapsedRealtime() < deadline) SystemClock.sleep(200)
                check(VpnStateStore(main).read().phase == VpnPhase.CONNECTED) { "Tunnel did not connect" }
                if (action != "autoSpeed") onMain { home.cancelHomeRouteDownload(); home.homeSpeedAttemptAt = 0L; home.measureSelectedRoute(thenMeasureDownload = true) }
                repeat(4) { index ->
                    SystemClock.sleep(3000)
                    onMain {
                        result.putString("sample_$index", "speed=${home.homeSpeedSample?.second ?: 0};live=${home.homeSpeedProgress?.second ?: 0};inFlight=${home.homeSpeedInFlight};pingInFlight=${home.selectedRouteLatencyInFlight};error=${home.homeSpeedError != null};attempt=${home.homeSpeedAttemptAt > 0};foreground=${home.homeSpeedForeground};home=${home.homeSpeedOnHome};routeMatches=${home.homeSpeedConnectedRouteId == SelectedRouteStore(main).read().id};activeKey=${home.currentHomeRouteMetricKey(SelectedRouteStore(main).read().id) == home.homeSpeedSample?.first}")
                    }
                }
                onMain { check((home.homeSpeedSample?.second ?: 0L) > 0L) { "No home speed result after twelve seconds" } }
                result.putString("result", "PASS: live tunnel speed sample")
            }
            finish(Activity.RESULT_OK, result)
        } catch (error: Throwable) { result.putString("failure", error.toString()); finish(Activity.RESULT_CANCELED, result) }
    }
}
