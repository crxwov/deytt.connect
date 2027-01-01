package space.deytt.connect

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import android.view.MotionEvent

class RouteGlobeViewTest {
    @Test
    fun liveAndRestoredAutoRoutesAcceptNewCountriesAndCascade() {
        assertEquals("pl", RouteGlobeView.autoRouteKey("PL"))
        assertEquals("ca", RouteGlobeView.autoRouteKey("ca"))
        assertEquals("ru-de", RouteGlobeView.autoRouteKey("ru-de"))
        assertNull(RouteGlobeView.autoRouteKey("auto"))
        assertNull(RouteGlobeView.autoRouteKey(null))
    }

    @Test
    fun parentInterceptFollowsTouchOriginThroughTheWholeGesture() {
        assertEquals(true, RouteGlobeView.parentInterceptPolicy(MotionEvent.ACTION_DOWN, true))
        assertEquals(true, RouteGlobeView.parentInterceptPolicy(MotionEvent.ACTION_MOVE, true))
        assertEquals(true, RouteGlobeView.parentInterceptPolicy(MotionEvent.ACTION_POINTER_DOWN, true))
        assertEquals(true, RouteGlobeView.parentInterceptPolicy(MotionEvent.ACTION_POINTER_UP, true))
        assertEquals(false, RouteGlobeView.parentInterceptPolicy(MotionEvent.ACTION_UP, true))
        assertEquals(false, RouteGlobeView.parentInterceptPolicy(MotionEvent.ACTION_CANCEL, true))
        assertEquals(false, RouteGlobeView.parentInterceptPolicy(MotionEvent.ACTION_DOWN, false))
        assertEquals(false, RouteGlobeView.parentInterceptPolicy(MotionEvent.ACTION_MOVE, false))
        assertEquals(false, RouteGlobeView.parentInterceptPolicy(MotionEvent.ACTION_POINTER_DOWN, false))
        assertEquals(false, RouteGlobeView.parentInterceptPolicy(MotionEvent.ACTION_POINTER_UP, false))
        assertNull(RouteGlobeView.parentInterceptPolicy(MotionEvent.ACTION_HOVER_MOVE, false))
    }

    @Test
    fun globeHitTestUsesTheVisibleDiskAndCurrentZoom() {
        fun inside(x: Float, y: Float, radius: Float = 400f) =
            RouteGlobeView.isTouchInsideGlobe(x, y, 1000, 1200, radius)
        assertTrue(inside(500f, 600f))
        assertTrue(inside(900f, 600f))
        assertFalse(inside(901f, 600f))
        assertFalse(inside(180f, 280f))
        assertFalse(inside(500f, 600f, 0f))
        assertFalse(inside(800f, 600f, 200f))
        assertTrue(inside(180f, 280f, 500f))
    }

    @Test
    fun mapsPersistedProfileIdsToTheirRoute() {
        assertEquals("de", RouteGlobeView.routeKeyFor("route:DE:VLESS"))
        assertEquals("de", RouteGlobeView.routeKeyFor("openflux:DE"))
        assertEquals("nl", RouteGlobeView.routeKeyFor("route:NL:HYSTERIA"))
        assertEquals("fi", RouteGlobeView.routeKeyFor("route:FI:TROJAN"))
        assertEquals("ru", RouteGlobeView.routeKeyFor("route:RU:AWG31"))
        assertEquals("it", RouteGlobeView.routeKeyFor("awg15:IT"))
        assertEquals("ru-de", RouteGlobeView.routeKeyFor("route:RU-DE:DOUBLE"))
        assertEquals("ru-de", RouteGlobeView.routeKeyFor("route:DE:LTE"))
        assertEquals("auto", RouteGlobeView.routeKeyFor("auto"))
    }
}
