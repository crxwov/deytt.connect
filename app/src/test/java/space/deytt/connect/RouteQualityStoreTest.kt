package space.deytt.connect

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Test

class RouteQualityStoreTest {
    @Test
    fun metricCacheKeyRemainsCompatibleWithExistingMeasurements() {
        assertEquals(
            "metric:7ec80eb114c90c1638152fa59e3a19760a2edf06f4c8860e7480ded03fc2ad49",
            RouteQualityStore.cacheKey("route:DE", "configuration", "session"),
        )
    }

    @Test
    fun selectingRouteDoesNotChangeTheProfileFingerprint() {
        assertEquals(
            RouteQualityStore.configurationFingerprint(config),
            RouteQualityStore.configurationFingerprint(ProfileRoutes.select(config, "route:DE")),
        )
    }

    @Test
    fun localDnsDetourRemainsPartOfTheProfileFingerprint() {
        val changed = JSONObject(config).apply {
            getJSONObject("dns").getJSONArray("servers").getJSONObject(1).put("detour", "route:DE")
        }.toString()

        assertNotEquals(
            RouteQualityStore.configurationFingerprint(config),
            RouteQualityStore.configurationFingerprint(changed),
        )
    }

    private val config = """
        {
          "outbounds": [{"tag":"route:NL"},{"tag":"route:DE"}],
          "route": {"final":"route:NL"},
          "dns": {"servers": [
            {"tag":"remote-dns","detour":"route:NL"},
            {"tag":"local-dns","detour":"direct"}
          ]}
        }
    """.trimIndent()
}
