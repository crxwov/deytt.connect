package space.deytt.connect

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import org.json.JSONObject

class ProfileRoutesTest {
    @Test
    fun exposesSeparateTrialRoutesWithNormalProtocolsAndStableSelection() {
        val root = JSONObject(config)
        root.getJSONArray("outbounds")
            .put(JSONObject().put("type", "hysteria2").put("tag", "route:DE:TRIAL_HYSTERIA2"))
            .put(JSONObject().put("type", "trojan").put("tag", "route:DE:TRIAL_TROJAN"))
        val source = root.toString()
        val trials = RouteCatalog.from(source, emptyList()).filter { it.id.contains(":TRIAL_") }

        assertEquals(listOf(RouteProtocol.HYSTERIA2, RouteProtocol.TROJAN), trials.map { it.protocol })
        assertEquals(listOf("DE", "DE"), trials.map { it.countryCode })
        assertEquals(listOf("de-2 · trial", "de-2 · trial"), trials.map { it.profileName })
        assertEquals("route:DE:TRIAL_HYSTERIA2", ProfileRoutes.selected(
            ProfileRoutes.select(source, "route:DE:TRIAL_HYSTERIA2")))
        assertEquals(1, RouteCatalog.from(source, emptyList()).count { it.id == "route:DE:HYSTERIA2" })
    }

    private val config = """
        {
          "outbounds": [
            {"type": "urltest", "tag": "🇪🇺 автоподбор"},
            {"type": "urltest", "tag": "route:DE", "outbounds": ["de • обход 1"]},
            {"type": "vless", "tag": "route:DE:VLESS"},
            {"type": "trojan", "tag": "route:DE:TROJAN"},
            {"type": "hysteria2", "tag": "route:DE:HYSTERIA2"},
            {"type": "tuic", "tag": "route:DE:TUIC"},
            {"type": "trojan", "tag": "route:RU-DE:CHAIN", "server": "chain.example.com", "server_port": 443},
            {"type": "hysteria2", "tag": "nl • обход 1"},
            {"type": "hysteria2", "tag": "Авито прокси"},
            {"type": "direct", "tag": "direct"}
          ],
          "endpoints": [{"type": "wireguard", "tag": "vpn основной (amneziawg)"}],
          "dns": {"servers": [
            {"tag": "remote-dns", "detour": "🇪🇺 автоподбор"},
            {"tag": "local-dns"}
          ]},
          "route": {"final": "🇪🇺 автоподбор"}
        }
    """.trimIndent()

    @Test
    fun listsOnlyExplicitUserRoutes() {
        val routes = ProfileRoutes.options(config)

        assertEquals(
            listOf("🇪🇺 автоподбор", "route:DE"),
            routes.map(RouteOption::tag),
        )
        assertEquals("автоподбор", routes.first().label)
        assertEquals("самый быстрый доступный маршрут", routes.first().detail)
        assertEquals("германия", routes[1].label)
        assertEquals("vless · trojan · hysteria 2", routes[1].detail)
        assertEquals("🇩🇪", routes[1].flag)
    }

    @Test
    fun changesDefaultRouteAndRemoteDnsDetour() {
        val selected = ProfileRoutes.select(config, "route:DE")
        val servers = JSONObject(selected).getJSONObject("dns").getJSONArray("servers")

        assertEquals("route:DE", ProfileRoutes.selected(selected))
        assertEquals("route:DE", servers.getJSONObject(0).getString("detour"))
        assertFalse(servers.getJSONObject(1).has("detour"))
    }

    @Test
    fun selectsTuicLeafRoute() {
        val selected = ProfileRoutes.select(config, "route:DE:TUIC")

        assertEquals("route:DE:TUIC", ProfileRoutes.selected(selected))
    }

    @Test
    fun exposesEveryFirstPartyProtocolWithoutInternalNames() {
        val routes = RouteCatalog.from(
            config,
            listOf(
                AwgProfile("awg15", "15", "Основной", "RU", "valid-awg15"),
                AwgProfile("awg31", "31", "Основной", "RU", "valid-awg31"),
            ),
        )

        assertEquals(
            listOf(
                RouteProtocol.AUTO,
                RouteProtocol.LOCAL,
                RouteProtocol.VLESS,
                RouteProtocol.TROJAN,
                RouteProtocol.HYSTERIA2,
                RouteProtocol.TUIC,
                RouteProtocol.AWG15,
                RouteProtocol.AWG31,
            ),
            routes.map(DeyttRoute::protocol),
        )
        assertFalse(routes.any { it.id.contains("Авито") || it.id.contains("vpn основной") })
    }

    @Test(expected = IllegalArgumentException::class)
    fun rejectsInternalOutboundSelection() {
        ProfileRoutes.select(config, "Авито прокси")
    }

    @Test
    fun ignoresUnsupportedAwgVersionsAndExposesBothGenerationsAndItalianServers() {
        val profiles = listOf(
            AwgProfile("awg15:nl", "15", "Амстердам 01", "NL", "valid-awg15"),
            AwgProfile("awg15:it", "15", "Милан 01", "IT", "valid-awg15-italy"),
            AwgProfile("awg31:de", "31", "Франкфурт 02", "DE", "valid-awg31"),
            AwgProfile("awg31:it", "31", "Милан 01", "IT", "valid-awg31-italy"),
            AwgProfile("awg31:unknown", "31", "Unknown 03", "edge-03", "valid-awg31-unknown"),
            AwgProfile("awg20:ru", "20", "Москва", "RU", "unsupported"),
        )

        val routes = RouteCatalog.from(config, profiles).filter { it.engine == TunnelEngine.AMNEZIAWG }

        assertEquals(listOf("awg15:nl", "awg15:it", "awg31:de", "awg31:it", "awg31:unknown"), routes.map(DeyttRoute::id))
        assertEquals(listOf("нидерланды", "италия", "германия", "италия", "регион не указан"), routes.map(DeyttRoute::country))
        assertEquals(listOf("🇳🇱", "🇮🇹", "🇩🇪", "🇮🇹", "AWG_MARK"), routes.map(DeyttRoute::flag))
        assertEquals(listOf("NL", "IT", "DE", "IT", "AWG_UNKNOWN"), routes.map(DeyttRoute::countryCode))
        assertEquals(
            listOf(RouteProtocol.AWG15, RouteProtocol.AWG15, RouteProtocol.AWG31, RouteProtocol.AWG31, RouteProtocol.AWG31),
            routes.map(DeyttRoute::protocol),
        )
    }

    @Test
    fun exposesItalianOutboundsFromTheSubscription() {
        val italianConfig = config.replace(
            "\"type\": \"vless\", \"tag\": \"route:DE:VLESS\"",
            "\"type\": \"vless\", \"tag\": \"route:IT:VLESS\"",
        )

        val italy = RouteCatalog.from(italianConfig, emptyList()).single { it.countryCode == "IT" }

        assertEquals("италия", italy.country)
        assertEquals("🇮🇹", italy.flag)
        assertEquals(RouteProtocol.VLESS, italy.protocol)
    }

    @Test
    fun marksServerCascadedRoutesAsCascadeAndDirectRoutesAsDirect() {
        val cascaded = listOf(
            DeyttRoute("de-vless", "DE", "германия", "🇩🇪", RouteProtocol.VLESS, TunnelEngine.LIBBOX, "route:DE:VLESS", isCascade = true),
            DeyttRoute("de-awg15", "DE", "германия", "🇩🇪", RouteProtocol.AWG15, TunnelEngine.AMNEZIAWG, "", isCascade = true),
        )
        assertTrue(cascaded.all { it.isCascadeRoute() })

        val deTrial = DeyttRoute("route:DE:TRIAL_HYSTERIA2", "DE", "германия", "🇩🇪", RouteProtocol.HYSTERIA2, TunnelEngine.LIBBOX, "route:DE:TRIAL_HYSTERIA2")
        assertFalse(deTrial.isCascadeRoute())

        val direct = listOf(
            DeyttRoute("de-hy2", "DE", "германия", "🇩🇪", RouteProtocol.HYSTERIA2, TunnelEngine.LIBBOX, "route:DE:HYSTERIA2", isCascade = false),
            DeyttRoute("de-tuic", "DE", "германия", "🇩🇪", RouteProtocol.TUIC, TunnelEngine.LIBBOX, "route:DE:TUIC", isCascade = false),
            DeyttRoute("de-anytls", "DE", "германия", "🇩🇪", RouteProtocol.ANYTLS, TunnelEngine.LIBBOX, "route:DE:ANYTLS", isCascade = false),
            DeyttRoute("it-anytls", "IT", "италия", "🇮🇹", RouteProtocol.ANYTLS, TunnelEngine.LIBBOX, "route:IT:ANYTLS"),
            DeyttRoute("nl-hy2", "NL", "нидерланды", "🇳🇱", RouteProtocol.HYSTERIA2, TunnelEngine.LIBBOX, "route:NL:HYSTERIA2"),
            DeyttRoute("fi-awg31", "FI", "финляндия", "🇫🇮", RouteProtocol.AWG31, TunnelEngine.AMNEZIAWG, "", isCascade = false),
            DeyttRoute("ru-vless", "RU", "россия", "🇷🇺", RouteProtocol.VLESS, TunnelEngine.LIBBOX, "route:RU:VLESS"),
        )
        assertTrue(direct.none { it.isCascadeRoute() })
    }
}
