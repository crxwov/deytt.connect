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
            } else if (action == "walk") {
                var failure: Throwable? = null
                runOnMainSync {
                    try {
                        val pet = DaytiMascotView(targetContext)
                        val type = pet.javaClass
                        fun field(name: String) = type.getDeclaredField(name).apply { isAccessible = true }
                        fun set(name: String, value: Any?) = field(name).set(pet, value)
                        val scale = field("physicsScale").getFloat(pet)
                        val parent = FrameLayout(targetContext)
                        parent.layout(0, 0, (360 * scale).toInt(), (700 * scale).toInt())
                        parent.addView(pet)
                        pet.measure(View.MeasureSpec.makeMeasureSpec(field("boxWidth").getFloat(pet).toInt(), View.MeasureSpec.EXACTLY), View.MeasureSpec.makeMeasureSpec(field("boxHeight").getFloat(pet).toInt(), View.MeasureSpec.EXACTLY))
                        pet.layout(0, 0, pet.measuredWidth, pet.measuredHeight)
                        val stateType = field("state").type
                        set("state", stateType.enumConstants.first { it.toString() == "WALKING" })
                        val sprite = field("spriteView").get(pet) as View
                        val eyes = (0..1).map { frame ->
                            field("strideFrame").setInt(pet, frame)
                            val bitmap = android.graphics.Bitmap.createBitmap(pet.width, pet.height, android.graphics.Bitmap.Config.ARGB_8888)
                            sprite.draw(android.graphics.Canvas(bitmap))
                            var left = pet.width
                            for (y in (pet.height*.1f).toInt() until (pet.height*.4f).toInt()) {
                                for (x in (pet.width*.52f).toInt() until (pet.width*.82f).toInt()) {
                                    val color=bitmap.getPixel(x,y)
                                    if (android.graphics.Color.alpha(color)>200 && minOf(android.graphics.Color.red(color),android.graphics.Color.green(color),android.graphics.Color.blue(color))>200) left=minOf(left,x)
                                }
                            }
                            bitmap.recycle(); check(left<pet.width) { "Eye pixels missing from walking fixture" }; left
                        }
                        check(kotlin.math.abs(eyes[0]-eyes[1])<=1) { "Walking head jitters between frames: $eyes" }
                        pet.setMotionEnabled(false)
                        val surface=type.declaredClasses.first { it.simpleName=="Surface" }.declaredConstructors.first { it.parameterCount==4 }.apply { isAccessible=true }
                        val wide=surface.newInstance("wide",20f*scale,parent.width-20f*scale,280f*scale)
                        val floor=surface.newInstance("floor",0f,parent.width.toFloat(),600f*scale)
                        set("cachedSurfaces",listOf(wide,floor))
                        val step=type.getDeclaredMethod("advancePhysics",Float::class.javaPrimitiveType).apply { isAccessible=true }
                        for (direction in listOf(-1,1)) {
                            val margin=field("marginPx").getFloat(pet)
                            field("posX").setFloat(pet,if(direction>0)parent.width-field("boxWidth").getFloat(pet)-margin-2*scale else margin+2*scale)
                            field("posY").setFloat(pet,280f*scale-field("footOffset").getFloat(pet))
                            field("velX").setFloat(pet,115f*direction*scale);field("velY").setFloat(pet,0f);set("supportId","wide")
                            repeat(120) { if(field("supportId").get(pet)=="wide") step.invoke(pet,1f/60f) }
                            check(field("supportId").get(pet)!="wide") { "Wide button traps the walker at a viewport wall" }
                            repeat(180) { if(field("supportId").get(pet)!="floor") step.invoke(pet,1f/60f) }
                            check(field("supportId").get(pet)=="floor") { "Wide-button exit must reach the floor" }
                        }
                        pet.hide()
                        result.putString("result","PASS: stable walking head and wide-button exits in both directions")
                    } catch (error: Throwable) { failure=error }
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
