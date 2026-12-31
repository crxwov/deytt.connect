package space.deytt.connect

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Test
import space.deytt.connect.storage.L3apProfileStore

class L3apRouteCatalogTest {
    @Test
    fun parsesDeyttL3apRoutesAsDirectSpeedRoutes() {
        val psk = "a".repeat(64)
        val json = """
            {
              "inbounds": [{"type": "tun", "address": ["172.19.0.1/30"]}],
              "outbounds": [
                {"type": "urltest", "tag": "автоподбор", "outbounds": ["route:FI:HYSTERIA2"]},
                {"type": "hysteria2", "tag": "route:FI:HYSTERIA2", "server": "fl.deytt.space", "server_port": 8443},
                {"type": "direct", "tag": "direct"}
              ],
              "route": {"final": "автоподбор", "rules": []},
              "deytt": {
                "l3ap_routes": {
                  "route:FI:L3AP": {
                    "server_addr": "fl.deytt.space:18443",
                    "server_name": "fl.deytt.space",
                    "psk_hex": "$psk",
                    "hop_ports": [18450, 18451]
                  },
                  "route:DE:L3AP": {
                    "server_addr": "de.deytt.space:18443",
                    "psk_hex": "bad"
                  }
                }
              }
            }
        """.trimIndent()

        val parsed = L3apProfileStore.parseSubscriptionRoutes(json)
        assertEquals(listOf("route:FI:L3AP"), parsed.keys.toList())
        assertNotNull(parsed["route:FI:L3AP"])

        val routes = RouteCatalog.from(json, awgProfiles = emptyList())
        val l3 = routes.single { it.protocol == RouteProtocol.L3AP }
        assertEquals("route:FI:L3AP", l3.id)
        assertEquals("FI", l3.countryCode)
        assertEquals(TunnelEngine.L3AP, l3.engine)
        assertEquals("l3ap", l3.transportLabel)
        assertFalse(l3.isCascadeRoute())
        assertTrue(l3.configTag == "route:FI:L3AP")
    }
}
