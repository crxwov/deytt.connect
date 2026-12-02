package space.deytt.connect

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Test

class RouteQualityStoreTest {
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
