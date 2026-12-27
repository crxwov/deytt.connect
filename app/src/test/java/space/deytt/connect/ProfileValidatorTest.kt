package space.deytt.connect

import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class ProfileValidatorTest {
    @Test
    fun exposesAnyTlsFromAnImportedSubscription() {
        val tag = "route:IT:ANYTLS"
        val profile = validProfile()
        val outbounds = profile.getJSONArray("outbounds")
        outbounds.getJSONObject(0).getJSONArray("outbounds").put(tag)
        outbounds.put(JSONObject()
            .put("type", "anytls")
            .put("tag", tag)
            .put("server", "edge.example.invalid")
            .put("server_port", 443)
            .put("password", "test-only")
            .put("tls", JSONObject().put("enabled", true)))
        val source = profile.toString()

        assertTrue("anytls" in SubscriptionClient.validateDownloadedProfile(source).protocols)
        val route = RouteCatalog.from(source, emptyList()).single { it.id == tag }
        assertEquals(RouteProtocol.ANYTLS, route.protocol)
        assertEquals(TunnelEngine.LIBBOX, route.engine)
        assertEquals(tag, ProfileRoutes.selected(ProfileRoutes.select(source, route.configTag)))
    }

    @Test
    fun acceptsCurrentModernProfileWithAutomaticRoutesAndWireguardEndpoint() {
        val summary = SubscriptionClient.validateDownloadedProfile(validProfile().toString())
        assertTrue(summary.hasTunInbound)
        assertEquals(setOf("vless", "trojan", "hysteria2", "wireguard"), summary.protocols)
    }

    @Test
    fun acceptsTuicRouteInAutomaticSelection() {
        val profile = validProfile()
        profile.getJSONArray("outbounds").getJSONObject(0).getJSONArray("outbounds").put("route:NL:TUIC")
        profile.getJSONArray("outbounds").put(JSONObject()
            .put("type", "tuic")
            .put("tag", "route:NL:TUIC")
            .put("server", "edge.example.invalid")
            .put("server_port", 18444)
            .put("uuid", "00000000-0000-0000-0000-000000000002")
            .put("password", "test-only")
            .put("congestion_control", "bbr")
            .put("udp_relay_mode", "native")
            .put("tls", JSONObject().put("enabled", true).put("server_name", "edge.example.invalid")))

        val summary = SubscriptionClient.validateDownloadedProfile(profile.toString())

        assertTrue(summary.protocols.contains("tuic"))
    }

    @Test
    fun rejectsUiIncompatibleMissingAutoBeforeCommit() {
        val profile = validProfile()
        profile.getJSONArray("outbounds").getJSONObject(0).put("tag", "ordinary-selector")
        profile.getJSONObject("route").put("final", "ordinary-selector")
        // Structural engine validation alone previously accepted this profile,
        // then the main-thread success callback crashed after persisting it.
        ProfileValidator.validate(profile.toString())
        assertPayloadRejected(profile)
    }

    @Test
    fun emptySelectorsCannotPretendToBeNetworkConnectivity() {
        val profile = validProfile().removeEndpoints()
        profile.put("outbounds", JSONArray().put(JSONObject()
            .put("type", "urltest").put("tag", "🇪🇺 автоподбор").put("outbounds", JSONArray())))
        assertPayloadRejected(profile)
    }

    @Test
    fun rejectsUnknownFinalTagAndDuplicateOrMissingOutboundTags() {
        assertPayloadRejected(validProfile().apply { getJSONObject("route").put("final", "missing") })
        assertPayloadRejected(validProfile().apply { getJSONArray("outbounds").getJSONObject(1).remove("tag") })
        assertPayloadRejected(validProfile().apply { getJSONArray("outbounds").getJSONObject(1).put("tag", JSONObject.NULL) })
        assertPayloadRejected(validProfile().apply { getJSONArray("outbounds").getJSONObject(1).put("tag", "🇪🇺 автоподбор") })
        assertPayloadRejected(validProfile().apply { getJSONArray("endpoints").getJSONObject(0).put("tag", "route:NL:VLESS") })
    }

    @Test
    fun allowsFinalToReferenceModernWireguardEndpoint() {
        SubscriptionClient.validateDownloadedProfile(validProfile().apply {
            getJSONObject("route").put("final", "vpn основной (amneziawg)")
        }.toString())
    }

    @Test
    fun rejectsUnknownProtocolsBeforeTheyReachTheEngine() {
        assertPayloadRejected(validProfile().apply {
            getJSONArray("outbounds").getJSONObject(1).put("type", "future-network-protocol")
        })
    }

    @Test
    fun acceptsSupportedShadowsocksNetworkType() {
        SubscriptionClient.validateDownloadedProfile(validProfile().apply {
            getJSONArray("outbounds").getJSONObject(1).put("type", "shadowsocks")
        }.toString())
    }

    private fun assertPayloadRejected(profile: JSONObject) {
        assertTrue(runCatching { SubscriptionClient.validateDownloadedProfile(profile.toString()) }
            .exceptionOrNull() is SubscriptionPayloadException)
    }

    private fun JSONObject.removeEndpoints() = apply { remove("endpoints") }

    private fun validProfile() = JSONObject("""
        {
          "inbounds": [{"type":"tun","tag":"tun-in","address":["172.19.0.1/30"],"auto_route":true}],
          "outbounds": [
            {"type":"urltest","tag":"🇪🇺 автоподбор","outbounds":["route:NL:VLESS","route:NL:TROJAN","route:NL:HYSTERIA2"]},
            {"type":"vless","tag":"route:NL:VLESS","server":"edge.example.invalid","server_port":443,"uuid":"00000000-0000-0000-0000-000000000001","tls":{"enabled":true,"server_name":"edge.example.invalid"}},
            {"type":"trojan","tag":"route:NL:TROJAN","server":"edge.example.invalid","server_port":443,"password":"test-only"},
            {"type":"hysteria2","tag":"route:NL:HYSTERIA2","server":"edge.example.invalid","server_port":443,"password":"test-only"},
            {"type":"direct","tag":"direct"}
          ],
          "endpoints": [{"type":"wireguard","tag":"vpn основной (amneziawg)"}],
          "dns": {"servers":[{"type":"https","tag":"remote-dns","server":"resolver.example.invalid"},{"type":"local","tag":"local-dns"}]},
          "route": {"final":"🇪🇺 автоподбор","rules":[{"protocol":"dns","action":"hijack-dns"}]}
        }
    """.trimIndent())
}
