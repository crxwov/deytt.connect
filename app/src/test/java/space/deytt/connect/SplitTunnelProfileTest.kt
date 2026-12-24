package space.deytt.connect

import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class SplitTunnelProfileTest {
    private val config = """{
      "inbounds":[{"type":"tun","address":["172.19.0.1/30"]}],
      "outbounds":[{"type":"direct","tag":"direct"},{"type":"vless","tag":"selected"},
        {"type":"selector","tag":"route:DE","outbounds":["route:DE:VLESS"],"default":"route:DE:VLESS"},
        {"type":"vless","tag":"route:DE:VLESS"}],
      "dns":{"servers":[{"type":"local","tag":"local-dns"},{"type":"https","tag":"remote-dns","detour":"selected"}],"final":"remote-dns"},
      "route":{"final":"selected","rules":[
        {"action":"sniff"},{"protocol":"dns","action":"hijack-dns"},
        {"ip_is_private":true,"outbound":"direct"},
        {"domain_suffix":["yandex.net","vk.com","st.ozone.ru"],"outbound":"direct"},
        {"domain_suffix":["restricted.example"],"port":443,"outbound":"direct"},
        {"domain_suffix":["discord.com"],"outbound":"selected"}
      ]}
    }"""

    @Test fun androidAppFilterKeepsAllowedAndBypassedPackagesInOneList() {
        val bypass = SplitTunnelProfile.androidAppFilter(
            providerAllowed = listOf("browser", "chat", "mail"),
            providerDisallowed = listOf("chat"),
            selectedPackages = listOf("browser", "video"),
            mode = UserSplitTunnelStore.MODE_BYPASS,
            ownPackage = "space.deytt.connect",
        )
        assertEquals(setOf("mail", "space.deytt.connect"), bypass.allowed)
        assertTrue(bypass.disallowed.isEmpty())

        val vpnOnly = SplitTunnelProfile.androidAppFilter(
            providerAllowed = listOf("browser"),
            providerDisallowed = listOf("browser", "space.deytt.connect"),
            selectedPackages = listOf("video"),
            mode = UserSplitTunnelStore.MODE_VPN_ONLY,
            ownPackage = "space.deytt.connect",
        )
        assertEquals(setOf("video", "space.deytt.connect"), vpnOnly.allowed)
        assertTrue(vpnOnly.disallowed.isEmpty())

        val bypassWithoutProviderAllowList = SplitTunnelProfile.androidAppFilter(
            providerAllowed = emptyList(),
            providerDisallowed = listOf("space.deytt.connect", "blocked"),
            selectedPackages = listOf("space.deytt.connect", "video"),
            mode = UserSplitTunnelStore.MODE_BYPASS,
            ownPackage = "space.deytt.connect",
        )
        assertNull(bypassWithoutProviderAllowList.allowed)
        assertEquals(setOf("blocked", "video"), bypassWithoutProviderAllowList.disallowed)
    }

    @Test fun bypassDnsMatchesTrafficAndPreservesSelectedTransport() {
        val root = JSONObject(SplitTunnelProfile.apply(config))
        assertEquals("selected", root.getJSONObject("route").getString("final"))
        val rules = root.getJSONObject("route").getJSONArray("rules")
        assertEquals("sniff", rules.getJSONObject(0).getString("action"))
        assertEquals("hijack-dns", rules.getJSONObject(1).getString("action"))
        assertFalse((0 until rules.length()).any { rules.getJSONObject(it).has("package_name") })
        val deytt = rules.getJSONObject(2)
        assertEquals("selected", deytt.getString("outbound"))
        assertEquals("[\"deytt.space\"]", deytt.getJSONArray("domain_suffix").toString())
        val google = rules.getJSONObject(3)
        assertEquals("route:DE", google.getString("outbound"))
        assertTrue(google.getJSONArray("domain_suffix").toString().contains("google.com"))
        val suffixes = rules.getJSONObject(4).getJSONArray("domain_suffix")
        val domains = (0 until suffixes.length()).map(suffixes::getString).toSet()
        assertEquals(setOf("ru", "su", "рф", "xn--p1ai", "yccdn.ru", "yandex.net", "vk.com", "st.ozone.ru"), domains)
        assertEquals(listOf("*.ru", "*.su", "*.рф", "*.xn--p1ai"), SplitTunnelProfile.bypassSites(config))
        assertFalse(domains.contains("ozone.ru"))
        assertFalse(domains.contains("discord.com"))
        assertFalse(domains.contains("restricted.example"))
        val dns = root.getJSONObject("dns")
        assertFalse((0 until dns.getJSONArray("rules").length()).any { dns.getJSONArray("rules").getJSONObject(it).has("package_name") })
        assertEquals("deytt.space", dns.getJSONArray("rules").getJSONObject(0).getJSONArray("domain_suffix").getString(0))
        assertEquals("remote-dns", dns.getJSONArray("rules").getJSONObject(0).getString("server"))
        assertEquals(suffixes.toString(), dns.getJSONArray("rules").getJSONObject(1).getJSONArray("domain_suffix").toString())
        assertEquals("local-dns", dns.getJSONArray("rules").getJSONObject(1).getString("server"))
        assertTrue(dns.getBoolean("reverse_mapping"))
        assertEquals("cp.cloudflare.com", rules.getJSONObject(5).getJSONArray("domain").getString(0))
    }

    @Test fun applyEnforcesIpv6ProtectionMixedStackAndIpv4OnlyDns() {
        val root = JSONObject(SplitTunnelProfile.apply(config))
        val inbounds = root.getJSONArray("inbounds")
        val tun = inbounds.getJSONObject(0)
        assertEquals("mixed", tun.getString("stack"))
        assertTrue(tun.getBoolean("strict_route"))
        val addresses = (0 until tun.getJSONArray("address").length()).map { tun.getJSONArray("address").getString(it) }
        assertTrue(addresses.contains("172.19.0.1/30"))
        assertTrue(addresses.contains("fdfe:dcba:9876::1/126"))

        assertEquals("ipv4_only", root.getJSONObject("dns").getString("strategy"))

        val rules = root.getJSONObject("route").getJSONArray("rules")
        var foundReject = false
        for (i in 0 until rules.length()) {
            val rule = rules.getJSONObject(i)
            if (rule.optInt("ip_version") == 6 && rule.optString("action") == "reject") {
                foundReject = true
                break
            }
        }
        assertTrue(foundReject)
    }

    @Test fun russianRouteKeepsGoogleOnTheSelectedRoute() {
        val russian = config.replace("\"final\":\"selected\"", "\"final\":\"route:RU\"")
        val rules = JSONObject(SplitTunnelProfile.apply(russian)).getJSONObject("route").getJSONArray("rules")
        assertFalse((0 until rules.length()).any { rules.getJSONObject(it).optString("outbound") == "route:DE" })
    }

    @Test fun lteWhitelistRouteKeepsGoogleOnTheSelectedRoute() {
        val lte = config.replace("\"final\":\"selected\"", "\"final\":\"${CdnLteProfile.ROUTE_TAG}\"")
        val rules = JSONObject(SplitTunnelProfile.apply(lte)).getJSONObject("route").getJSONArray("rules")
        assertFalse((0 until rules.length()).any { rules.getJSONObject(it).optString("outbound") == "route:DE" })
    }

    @Test fun russianToGermanyRouteUsesGermanGoogleEgress() {
        val chain = config.replace("\"final\":\"selected\"", "\"final\":\"route:RU-DE:CHAIN\"")
        val rules = JSONObject(SplitTunnelProfile.apply(chain)).getJSONObject("route").getJSONArray("rules")
        assertTrue((0 until rules.length()).any { rules.getJSONObject(it).optString("outbound") == "route:DE" })
    }

    @Test fun supportedRouteRequiresGermanGoogleOutbound() {
        val incomplete = JSONObject(config)
        incomplete.getJSONArray("outbounds").remove(2)
        incomplete.getJSONArray("outbounds").remove(2)
        assertThrows(IllegalArgumentException::class.java) { SplitTunnelProfile.apply(incomplete.toString()) }
    }

    @Test fun everySupportedCountryAndTransportRoutesGoogleThroughGermany() {
        for (country in listOf("NL", "DE", "FI", "IT")) {
            for (protocol in listOf("VLESS", "TROJAN", "HYSTERIA2", "TUIC")) {
                val profile = config.replace("\"final\":\"selected\"", "\"final\":\"route:$country:$protocol\"")
                val rules = JSONObject(SplitTunnelProfile.apply(profile)).getJSONObject("route").getJSONArray("rules")
                assertTrue("$country/$protocol must use Germany for Google", (0 until rules.length()).any {
                    rules.getJSONObject(it).optString("outbound") == "route:DE"
                })
            }
        }
    }

    @Test fun awgRoutesGoogleThroughGermanyAndPreservesTheSelectedTransport() {
        val ownPackage = "space.deytt.connect"
        val root = JSONObject(SplitTunnelProfile.forAwg(
            config, 23456, "random-user", "random-password", ownPackage = ownPackage,
        ))
        val outbounds = root.getJSONArray("outbounds")
        assertEquals(listOf("direct", SplitTunnelProfile.AWG_OUTBOUND, "route:DE", "route:DE:VLESS"),
            (0 until outbounds.length()).map { outbounds.getJSONObject(it).getString("tag") })
        val socks = outbounds.getJSONObject(1)
        assertEquals("socks", socks.getString("type"))
        assertEquals("127.0.0.1", socks.getString("server"))
        assertEquals(23456, socks.getInt("server_port"))
        assertEquals("random-password", socks.getString("password"))
        assertEquals(SplitTunnelProfile.AWG_OUTBOUND, root.getJSONObject("route").getString("final"))
        val rules = root.getJSONObject("route").getJSONArray("rules")
        assertTrue((0 until rules.length()).any { index ->
            rules.getJSONObject(index).optString("outbound") == "route:DE" &&
                rules.getJSONObject(index).optJSONArray("domain_suffix")?.toString()?.contains("google.com") == true
        })
        assertFalse((0 until rules.length()).any { index ->
            rules.getJSONObject(index).has("package_name")
        })
        assertTrue((0 until rules.length()).any { index ->
            val rule = rules.getJSONObject(index)
            rule.optString("outbound") == SplitTunnelProfile.AWG_OUTBOUND &&
                rule.optJSONArray("domain_suffix")?.toString() == "[\"deytt.space\"]"
        })
        for (i in 0 until rules.length()) {
            val rule = rules.getJSONObject(i)
            if (rule.has("outbound") && rule.optString("outbound") !in setOf("route:DE", SplitTunnelProfile.AWG_OUTBOUND))
                assertEquals("direct", rule.getString("outbound"))
        }
        assertEquals(SplitTunnelProfile.AWG_OUTBOUND,
            root.getJSONObject("dns").getJSONArray("servers").getJSONObject(1).getString("detour"))
        assertEquals("remote-dns", root.getJSONObject("dns").getJSONArray("rules").getJSONObject(0).getString("server"))
        ProfileValidator.validate(root.toString())
    }

    @Test fun openFluxCapturesAndRejectsIpv6AndUsesTcpDnsInsideCarrier() {
        val ownPackage = "space.deytt.connect"
        val root = JSONObject(SplitTunnelProfile.forOpenFlux(
            config, 23456, "random-user", "random-password", ownPackage = ownPackage,
        ))
        assertEquals(SplitTunnelProfile.OPENFLUX_OUTBOUND, root.getJSONObject("route").getString("final"))
        val rules = root.getJSONObject("route").getJSONArray("rules")
        assertEquals(6, rules.getJSONObject(0).getInt("ip_version"))
        assertEquals("reject", rules.getJSONObject(0).getString("action"))
        assertEquals("sniff", rules.getJSONObject(1).getString("action"))
        assertEquals("hijack-dns", rules.getJSONObject(2).getString("action"))
        assertFalse((0 until rules.length()).any { index ->
            rules.getJSONObject(index).has("package_name")
        })
        assertTrue((0 until rules.length()).any { index ->
            val rule = rules.getJSONObject(index)
            rule.optString("outbound") == SplitTunnelProfile.OPENFLUX_OUTBOUND &&
                rule.optJSONArray("domain_suffix")?.toString() == "[\"deytt.space\"]"
        })
        val inbound = root.getJSONArray("inbounds").getJSONObject(0)
        assertTrue(inbound.getBoolean("auto_route"))
        assertTrue(inbound.getJSONArray("address").toString().contains("fdfe:"))
        val socks = root.getJSONArray("outbounds").getJSONObject(1)
        assertEquals("tcp", socks.getString("network"))
        assertEquals("127.0.0.1", socks.getString("server"))
        assertEquals("random-password", socks.getString("password"))
        val dns = root.getJSONObject("dns")
        assertEquals("ipv4_only", dns.getString("strategy"))
        val remote = dns.getJSONArray("servers").getJSONObject(1)
        assertEquals("https", remote.getString("type"))
        assertEquals(SplitTunnelProfile.OPENFLUX_OUTBOUND, remote.getString("detour"))
        assertEquals("remote-dns", dns.getJSONArray("rules").getJSONObject(0).getString("server"))
        assertFalse((0 until rules.length()).any { index -> rules.getJSONObject(index).optString("outbound") == "route:DE" })
        assertFalse(root.has("endpoints"))
        val runtime = JSONObject(RuntimeProfile.withPrivateCacheFile(root.toString(), "/private/test/cache.db"))
        assertEquals("remote-dns", runtime.getJSONObject("route").getString("default_domain_resolver"))
        assertEquals("local-dns", runtime.getJSONArray("outbounds").getJSONObject(0).getString("domain_resolver"))
        ProfileValidator.validate(root.toString())
    }

    @Test fun applyIncludesCustomDomainsAndPackagesAndPreservesBaseRules() {
        val customDomains = listOf("custom.example.com", "*.customwild.org")
        val customPackages = listOf("org.telegram.messenger", "com.google.android.youtube")
        val root = JSONObject(SplitTunnelProfile.apply(config, customDomains, customPackages))

        val routeRules = root.getJSONObject("route").getJSONArray("rules")
        val suffixes = (0 until routeRules.length()).flatMap { ruleIndex ->
            routeRules.optJSONObject(ruleIndex)?.optJSONArray("domain_suffix")?.let { values ->
                (0 until values.length()).map(values::getString)
            }.orEmpty()
        }.toSet()
        assertTrue(suffixes.contains("ru"))
        assertTrue(suffixes.contains("xn--p1ai"))
        assertTrue(suffixes.contains("customwild.org"))

        val exact = (0 until routeRules.length()).flatMap { ruleIndex ->
            routeRules.optJSONObject(ruleIndex)?.optJSONArray("domain")?.let { values ->
                (0 until values.length()).map(values::getString)
            }.orEmpty()
        }.toSet()
        assertTrue(exact.contains("cp.cloudflare.com"))
        assertTrue(exact.contains("custom.example.com"))

        assertFalse((0 until routeRules.length()).any { routeRules.getJSONObject(it).has("package_name") })

        val tunInbound = root.getJSONArray("inbounds").getJSONObject(0)
        val tunExcluded = tunInbound.getJSONArray("exclude_package")
        val tunExcludedSet = (0 until tunExcluded.length()).map(tunExcluded::getString).toSet()
        assertTrue(tunExcludedSet.contains("org.telegram.messenger"))
        assertTrue(tunExcludedSet.contains("com.google.android.youtube"))

        ProfileValidator.validate(root.toString())
    }

    @Test fun ownAppAndDeyttSubdomainsOverrideProviderAndUserBypasses() {
        val ownPackage = "space.deytt.connect"
        val source = JSONObject(config)
        source.getJSONObject("route").getJSONArray("rules").put(
            JSONObject().put("domain_suffix", JSONArray().put("api.deytt.space")).put("outbound", "direct"),
        )
        val root = JSONObject(SplitTunnelProfile.apply(
            source.toString(),
            customDomains = listOf("*.deytt.space"),
            customPackages = listOf(ownPackage, "com.example.bypass"),
            mode = UserSplitTunnelStore.MODE_BYPASS,
            ownPackage = ownPackage,
        ))
        val routeRules = root.getJSONObject("route").getJSONArray("rules")
        assertFalse((0 until routeRules.length()).any { routeRules.getJSONObject(it).has("package_name") })
        val ownDomainIndex = (0 until routeRules.length()).first { index ->
            val rule = routeRules.getJSONObject(index)
            rule.optJSONArray("domain_suffix")?.toString() == "[\"deytt.space\"]" && rule.optString("outbound") == "selected"
        }
        val providerDirectIndex = (0 until routeRules.length()).first { index ->
            val rule = routeRules.getJSONObject(index)
            rule.optJSONArray("domain_suffix")?.toString() == "[\"api.deytt.space\"]" && rule.optString("outbound") == "direct"
        }
        assertTrue(ownDomainIndex < providerDirectIndex)
        assertTrue((0 until routeRules.length()).any { index ->
            val rule = routeRules.getJSONObject(index)
            rule.optJSONArray("domain_suffix")?.toString()?.contains("yandex.net") == true && rule.optString("outbound") == "direct"
        })

        val dnsRules = root.getJSONObject("dns").getJSONArray("rules")
        assertEquals("deytt.space", dnsRules.getJSONObject(0).getJSONArray("domain_suffix").getString(0))
        assertEquals("remote-dns", dnsRules.getJSONObject(0).getString("server"))
        assertEquals("local-dns", dnsRules.getJSONObject(1).getString("server"))

        val runtime = JSONObject(RuntimeProfile.withPrivateCacheFile(root.toString(), "/private/test/cache.db"))
        assertEquals("local-dns", runtime.getJSONObject("route").getString("default_domain_resolver"))
        assertEquals("remote-dns", runtime.getJSONObject("dns").getJSONArray("rules").getJSONObject(0).getString("server"))
        assertEquals("local", runtime.getJSONObject("dns").getJSONArray("servers").getJSONObject(0).getString("type"))
    }

    @Test fun userSplitTunnelStoreNormalizesDomainsCorrectly() {
        assertEquals("example.com", UserSplitTunnelStore.normalizeDomain("https://example.com/path?arg=1"))
        assertEquals("example.com", UserSplitTunnelStore.normalizeDomain("http://Example.COM:8080/"))
        assertEquals("*.example.com", UserSplitTunnelStore.normalizeDomain("*.EXAMPLE.com"))
        assertEquals("*.example.com", UserSplitTunnelStore.normalizeDomain(".example.com"))
        assertNull(UserSplitTunnelStore.normalizeDomain("not a domain"))
        assertNull(UserSplitTunnelStore.normalizeDomain(""))
        assertNull(UserSplitTunnelStore.normalizeDomain("http://"))

        assertTrue(UserSplitTunnelStore.isValidPackage("org.telegram.messenger"))
        assertTrue(UserSplitTunnelStore.isValidPackage("com.example.app_1"))
        assertFalse(UserSplitTunnelStore.isValidPackage("invalid package"))
        assertFalse(UserSplitTunnelStore.isValidPackage("1com.example"))
    }

    @Test fun vpnOnlyRoutesSelectedRulesAndOwnAppThroughProxyAndEverythingElseDirect() {
        val ownPackage = "space.deytt.connect"
        val root = JSONObject(SplitTunnelProfile.apply(
            config, listOf("custom.example.com", "*.customwild.org", "yandex.net"), listOf("org.telegram.messenger"),
            UserSplitTunnelStore.MODE_VPN_ONLY, ownPackage = ownPackage,
        ))
        val route = root.getJSONObject("route")
        assertEquals("direct", route.getString("final"))
        val rules = route.getJSONArray("rules")
        assertTrue((0 until rules.length()).any { index ->
            val rule = rules.getJSONObject(index)
            rule.optString("outbound") == "selected" &&
                rule.optJSONArray("domain")?.toString()?.contains("custom.example.com") == true
        })
        assertTrue((0 until rules.length()).any { index ->
            val rule = rules.getJSONObject(index)
            rule.optString("outbound") == "selected" &&
                rule.optJSONArray("package_name")?.toString()?.contains("org.telegram.messenger") == true
        })
        assertTrue((0 until rules.length()).any { index ->
            val rule = rules.getJSONObject(index)
            rule.optString("outbound") == "selected" &&
                rule.optJSONArray("package_name")?.toString() == "[\"$ownPackage\"]"
        })
        assertTrue((0 until rules.length()).any { index ->
            val rule = rules.getJSONObject(index)
            rule.optString("outbound") == "selected" &&
                rule.optJSONArray("domain_suffix")?.toString() == "[\"deytt.space\"]"
        })
        val dns = root.getJSONObject("dns").getJSONArray("rules")
        assertTrue((0 until dns.length()).any { index ->
            val rule = dns.getJSONObject(index)
            rule.optString("server") == "remote-dns" &&
                rule.optJSONArray("domain")?.toString()?.contains("custom.example.com") == true
        })
        val tun = root.getJSONArray("inbounds").getJSONObject(0)
        assertFalse(tun.has("exclude_package"))
        val baseDirectIndex = (0 until rules.length()).first { index ->
            val rule = rules.getJSONObject(index)
            rule.optString("outbound") == "direct" &&
                rule.optJSONArray("domain_suffix")?.toString()?.contains("yandex.net") == true
        }
        val selectedIndex = (0 until rules.length()).first { index ->
            val rule = rules.getJSONObject(index)
            rule.optString("outbound") == "selected" &&
                rule.optJSONArray("domain")?.toString()?.contains("yandex.net") == true
        }
        assertTrue("Subscription bypass must keep precedence over custom rules", baseDirectIndex < selectedIndex)
        ProfileValidator.validate(root.toString())
    }

    @Test fun vpnOnlyAwgKeepsOwnAppAndCustomRulesOnAwgOutbound() {
        val ownPackage = "space.deytt.connect"
        val root = JSONObject(SplitTunnelProfile.forAwg(
            config, 23456, "random-user", "random-password",
            listOf("custom.example.com"), listOf("org.telegram.messenger"),
            UserSplitTunnelStore.MODE_VPN_ONLY,
            ownPackage = ownPackage,
        ))
        val route = root.getJSONObject("route")
        assertEquals("direct", route.getString("final"))
        val rules = route.getJSONArray("rules")
        assertTrue((0 until rules.length()).any { rules.getJSONObject(it).optString("outbound") == SplitTunnelProfile.AWG_OUTBOUND })
        assertTrue((0 until rules.length()).any { index ->
            val rule = rules.getJSONObject(index)
            rule.optString("outbound") == SplitTunnelProfile.AWG_OUTBOUND &&
                rule.optJSONArray("package_name")?.toString() == "[\"$ownPackage\"]"
        })
        assertFalse(root.getJSONArray("inbounds").getJSONObject(0).has("exclude_package"))
        ProfileValidator.validate(root.toString())
    }

    @Test fun vpnOnlyOpenFluxKeepsSelectedRulesInsideCarrier() {
        val ownPackage = "space.deytt.connect"
        val root = JSONObject(SplitTunnelProfile.forOpenFlux(
            config, 23456, "random-user", "random-password",
            listOf("custom.example.com"), listOf("org.telegram.messenger"),
            UserSplitTunnelStore.MODE_VPN_ONLY,
            ownPackage = ownPackage,
        ))
        val route = root.getJSONObject("route")
        assertEquals("direct", route.getString("final"))
        val rules = route.getJSONArray("rules")
        assertTrue((0 until rules.length()).any { rules.getJSONObject(it).optString("outbound") == SplitTunnelProfile.OPENFLUX_OUTBOUND })
        assertTrue((0 until rules.length()).any { index ->
            val rule = rules.getJSONObject(index)
            rule.optString("outbound") == SplitTunnelProfile.OPENFLUX_OUTBOUND &&
                rule.optJSONArray("package_name")?.toString() == "[\"$ownPackage\"]"
        })
        assertTrue((0 until rules.length()).any { index ->
            val rule = rules.getJSONObject(index)
            rule.optString("outbound") == SplitTunnelProfile.OPENFLUX_OUTBOUND &&
                rule.optJSONArray("domain_suffix")?.toString() == "[\"deytt.space\"]"
        })
        assertFalse(root.getJSONArray("inbounds").getJSONObject(0).has("exclude_package"))
        assertEquals(SplitTunnelProfile.OPENFLUX_OUTBOUND,
            root.getJSONObject("dns").getJSONArray("servers").getJSONObject(1).getString("detour"))
        ProfileValidator.validate(root.toString())
    }

    @Test fun localGeoRuleSetsAreAddedInBypassAndOmittedInVpnOnly() {
        val geo = SplitTunnelProfile.LocalGeoRuleSets("/data/geo/geosite-ru.srs", "/data/geo/geoip-ru.srs")
        val bypass = JSONObject(SplitTunnelProfile.apply(config, geoRuleSets = geo))
        val route = bypass.getJSONObject("route")
        val ruleSets = route.getJSONArray("rule_set")
        assertEquals(2, ruleSets.length())
        assertEquals("geosite-ru", ruleSets.getJSONObject(0).getString("tag"))
        assertEquals("local", ruleSets.getJSONObject(0).getString("type"))
        assertEquals("binary", ruleSets.getJSONObject(0).getString("format"))
        assertEquals("/data/geo/geosite-ru.srs", ruleSets.getJSONObject(0).getString("path"))
        assertEquals("geoip-ru", ruleSets.getJSONObject(1).getString("tag"))

        val rules = route.getJSONArray("rules")
        val apexIdx = (0 until rules.length()).firstOrNull { idx ->
            val r = rules.getJSONObject(idx)
            r.optString("outbound") == "selected" &&
                r.optJSONArray("domain_suffix")?.toString() == "[\"deytt.space\"]"
        } ?: -1
        val geoIdx = (0 until rules.length()).firstOrNull { idx ->
            val r = rules.getJSONObject(idx)
            r.optString("outbound") == "direct" &&
                r.optJSONArray("rule_set")?.toString() == "[\"geosite-ru\",\"geoip-ru\"]"
        } ?: -1
        assertTrue(apexIdx >= 0)
        assertTrue(geoIdx > apexIdx)
        val dnsRules = bypass.getJSONObject("dns").getJSONArray("rules")
        assertTrue((0 until dnsRules.length()).any { idx ->
            val r = dnsRules.getJSONObject(idx)
            r.optString("server") == "local-dns" &&
                r.optJSONArray("rule_set")?.toString() == "[\"geosite-ru\"]"
        })

        val awgBypass = JSONObject(SplitTunnelProfile.forAwg(config, 23456, "u", "p", geoRuleSets = geo))
        assertTrue(awgBypass.getJSONObject("route").has("rule_set"))

        val openFluxBypass = JSONObject(SplitTunnelProfile.forOpenFlux(config, 23456, "u", "p", geoRuleSets = geo))
        assertTrue(openFluxBypass.getJSONObject("route").has("rule_set"))

        val vpnOnly = JSONObject(SplitTunnelProfile.apply(config, mode = UserSplitTunnelStore.MODE_VPN_ONLY, geoRuleSets = geo))
        assertFalse(vpnOnly.getJSONObject("route").has("rule_set"))

        val withRemote = JSONObject(config).apply {
            getJSONObject("route").put(
                "rule_set",
                org.json.JSONArray()
                    .put(JSONObject().put("tag", "geosite-ru").put("type", "remote").put("format", "binary").put("url", "https://example.invalid/geosite-ru.srs"))
                    .put(JSONObject().put("tag", "geoip-ru").put("type", "remote").put("format", "binary").put("url", "https://example.invalid/geoip-ru.srs")),
            )
        }
        val overridden = JSONObject(SplitTunnelProfile.apply(withRemote.toString(), geoRuleSets = geo))
        val overriddenSets = overridden.getJSONObject("route").getJSONArray("rule_set")
        assertEquals(2, overriddenSets.length())
        for (i in 0 until overriddenSets.length()) {
            val item = overriddenSets.getJSONObject(i)
            assertEquals("local", item.getString("type"))
            assertFalse(item.has("url"))
        }
        assertEquals("/data/geo/geosite-ru.srs", overriddenSets.getJSONObject(0).getString("path"))
        assertEquals("/data/geo/geoip-ru.srs", overriddenSets.getJSONObject(1).getString("path"))
    }

    @Test fun xrayBootstrapIpBypassStaysAheadOfOwnPackageRule() {
        val withXray = JSONObject(config).apply {
            val rules = getJSONObject("route").getJSONArray("rules")
            val updated = JSONArray()
                .put(JSONObject().put("ip_cidr", JSONArray().put("89.223.121.95/32")).put("action", "route").put("outbound", "direct"))
            for (i in 0 until rules.length()) updated.put(rules.get(i))
            getJSONObject("route").put("rules", updated)
            getJSONObject("route").put("final", "route:DE:VLESS")
        }
        val rules = JSONObject(SplitTunnelProfile.apply(
            withXray.toString(),
            mode = UserSplitTunnelStore.MODE_VPN_ONLY,
            ownPackage = "space.deytt.connect",
        )).getJSONObject("route").getJSONArray("rules")
        val directIpIdx = (0 until rules.length()).first { i ->
            rules.getJSONObject(i).optString("outbound") == "direct" && rules.getJSONObject(i).has("ip_cidr")
        }
        val ownPkgIdx = (0 until rules.length()).first { i ->
            rules.getJSONObject(i).optJSONArray("package_name")?.toString() == "[\"space.deytt.connect\"]"
        }
        assertTrue("ip_cidr direct bypass must run before ownPackage rule to prevent :xray loop", directIpIdx < ownPkgIdx)
    }

    @Test fun bypassModeEmitsNoPackageNameRulesToAvoidBinderIpc() {
        val root = JSONObject(SplitTunnelProfile.apply(
            config,
            customPackages = listOf("org.telegram.messenger"),
            mode = UserSplitTunnelStore.MODE_BYPASS,
            ownPackage = "space.deytt.connect",
        ))
        val routeRules = root.getJSONObject("route").getJSONArray("rules")
        val dnsRules = root.getJSONObject("dns").getJSONArray("rules")
        assertFalse((0 until routeRules.length()).any { routeRules.getJSONObject(it).has("package_name") })
        assertFalse((0 until dnsRules.length()).any { dnsRules.getJSONObject(it).has("package_name") })
        val excluded = root.getJSONArray("inbounds").getJSONObject(0).getJSONArray("exclude_package")
        assertTrue((0 until excluded.length()).any { excluded.getString(it) == "org.telegram.messenger" })
    }

    @Test fun clientPolicyOverridesRoutingDefaultsWithoutAppUpdate() {
        val withPolicy = JSONObject(config).apply {
            put("deytt", JSONObject().put("client_policy", JSONObject()
                .put("version", 1)
                .put("direct_suffixes", JSONArray().put("example.ru"))
                .put("direct_domains", JSONArray().put("check.example"))
                .put("proxy_domains", JSONArray().put("custom.example"))
                .put("proxy_dns_suffixes", JSONArray().put("custom.example"))
                .put("google_outbound", "")
                .put("route_own_package", false)
                .put("clear_on_device_blocked", false)))
        }
        val root = JSONObject(SplitTunnelProfile.apply(withPolicy.toString(), ownPackage = "space.deytt.connect"))
        val rules = root.getJSONObject("route").getJSONArray("rules")
        assertFalse((0 until rules.length()).any { i ->
            rules.getJSONObject(i).optJSONArray("package_name")?.toString() == "[\"space.deytt.connect\"]"
        })
        assertFalse((0 until rules.length()).any { i ->
            rules.getJSONObject(i).optString("outbound") == "route:DE"
        })
        assertTrue((0 until rules.length()).any { i ->
            rules.getJSONObject(i).optJSONArray("domain_suffix")?.toString() == "[\"custom.example\"]"
        })
        assertFalse(SplitTunnelProfile.readClientPolicy(root).clearOnDeviceBlocked)
    }
}
