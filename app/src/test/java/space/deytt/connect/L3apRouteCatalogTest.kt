package space.deytt.connect

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Test
import space.deytt.connect.storage.L3apProfileStore
import java.net.InetAddress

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

    @Test
    fun resolvesDomainEndpointsWhilePreservingOrPopulatingSni() {
        val calls = mutableListOf<String>()
        val fakeDns = mapOf(
            "fl.deytt.space" to InetAddress.getByName("198.51.100.10"),
            "ru.deytt.space" to InetAddress.getByName("203.0.113.20"),
            "wl.deytt.space" to InetAddress.getByName("192.0.2.30"),
        )
        val resolver: (String) -> InetAddress = { host ->
            calls += host
            fakeDns.getValue(host)
        }

        val withExplicitSni = JSONObject()
            .put("server_addr", "fl.deytt.space:18443")
            .put("server_name", "edge-fi.deytt.space")
            .put("cascade_addr", "ru.deytt.space:18444")
            .put("cascade_sni", "edge-ru.deytt.space")
            .put("whitelist_addr", "wl.deytt.space:18445")
            .toString()

        val resolved = JSONObject(L3apProfileStore.resolveEndpoints(withExplicitSni, resolver))
        assertEquals("198.51.100.10:18443", resolved.getString("server_addr"))
        assertEquals("edge-fi.deytt.space", resolved.getString("server_name"))
        assertEquals("203.0.113.20:18444", resolved.getString("cascade_addr"))
        assertEquals("edge-ru.deytt.space", resolved.getString("cascade_sni"))
        assertEquals("192.0.2.30:18445", resolved.getString("whitelist_addr"))
        assertEquals("wl.deytt.space", resolved.getString("whitelist_sni"))
        assertEquals(listOf("fl.deytt.space", "ru.deytt.space", "wl.deytt.space"), calls)

        calls.clear()
        val missingServerName = JSONObject()
            .put("server_addr", "fl.deytt.space:18443")
            .toString()
        val resolvedMissing = JSONObject(L3apProfileStore.resolveEndpoints(missingServerName, resolver))
        assertEquals("198.51.100.10:18443", resolvedMissing.getString("server_addr"))
        assertEquals("fl.deytt.space", resolvedMissing.getString("server_name"))
        assertEquals(listOf("fl.deytt.space"), calls)

        calls.clear()
        val literals = JSONObject()
            .put("server_addr", "1.2.3.4:18443")
            .put("cascade_addr", "[2001:db8::1]:18443")
            .toString()
        val resolvedLiterals = JSONObject(L3apProfileStore.resolveEndpoints(literals, resolver))
        assertEquals("1.2.3.4:18443", resolvedLiterals.getString("server_addr"))
        assertEquals("[2001:db8::1]:18443", resolvedLiterals.getString("cascade_addr"))
        assertTrue(calls.isEmpty())
    }
}
