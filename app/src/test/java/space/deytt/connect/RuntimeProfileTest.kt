package space.deytt.connect

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class RuntimeProfileTest {
    @Test
    fun addsAndroidCacheAndRepairsDnsBootstrapWithoutChangingSelectedRoute() {
        val result = RuntimeProfile.withPrivateCacheFile(
            """{
                "inbounds":[{"type":"tun","address":["172.19.0.1/30"]}],
                "dns":{"servers":[
                    {"type":"https","tag":"remote-dns","server":"1.1.1.1"},
                    {"type":"local","tag":"local-dns","detour":"direct"}
                ]},
                "route":{"final":"🇪🇺 автоподбор"},
                "outbounds":[]
            }""",
            "/data/user/0/space.deytt.connect/no_backup/sing-box/cache.db",
        )
        val root = JSONObject(result)
        val cache = root.getJSONObject("experimental").getJSONObject("cache_file")
        val route = root.getJSONObject("route")
        val tun = root.getJSONArray("inbounds").getJSONObject(0)
        val localDns = root.getJSONObject("dns").getJSONArray("servers").getJSONObject(1)

        assertEquals("🇪🇺 автоподбор", route.getString("final"))
        assertEquals("local-dns", route.getString("default_domain_resolver"))
        assertEquals("hijack", tun.getString("dns_mode"))
        assertEquals("mixed", tun.getString("stack"))
        assertTrue(tun.getBoolean("strict_route"))
        val addresses = (0 until tun.getJSONArray("address").length()).map { tun.getJSONArray("address").getString(it) }
        assertTrue(addresses.contains("172.19.0.1/30"))
        assertTrue(addresses.contains("fdfe:dcba:9876::1/126"))
        assertEquals("ipv4_only", root.getJSONObject("dns").getString("strategy"))
        val rules = route.getJSONArray("rules")
        assertEquals(6, rules.getJSONObject(0).getInt("ip_version"))
        assertEquals("reject", rules.getJSONObject(0).getString("action"))
        assertEquals("quic", rules.getJSONObject(1).getString("protocol"))
        assertEquals("reject", rules.getJSONObject(1).getString("action"))
        assertEquals("local", localDns.getString("type"))
        assertFalse(localDns.has("server"))
        assertFalse(localDns.has("server_port"))
        assertFalse(localDns.has("detour"))
        assertEquals("/data/user/0/space.deytt.connect/no_backup/sing-box/cache.db", cache.getString("path"))
        assertTrue(cache.getBoolean("enabled"))
        assertFalse(cache.getBoolean("store_fakeip"))
        assertFalse(cache.getBoolean("store_dns"))
    }

    @Test
    fun addsBootstrapResolverWhenOlderProfileHasNone() {
        val result = RuntimeProfile.withPrivateCacheFile(
            """{
                "inbounds":[{"type":"tun"}],
                "dns":{"servers":[{"type":"https","tag":"remote-dns","server":"1.1.1.1"}]},
                "route":{"final":"proxy"}
            }""",
            "/data/user/0/space.deytt.connect/no_backup/sing-box/cache.db",
        )
        val servers = JSONObject(result).getJSONObject("dns").getJSONArray("servers")

        assertEquals(2, servers.length())
        assertEquals("local-dns", servers.getJSONObject(1).getString("tag"))
    }

    @Test
    fun sanitizesHysteriaConflictingServerPortsWhenServerPortPresent() {
        val result = RuntimeProfile.withPrivateCacheFile(
            """{
                "inbounds":[{"type":"tun"}],
                "dns":{"servers":[{"type":"local","tag":"local-dns"}]},
                "route":{"final":"route:NL:HYSTERIA2"},
                "outbounds":[{
                    "type":"hysteria2",
                    "tag":"route:NL:HYSTERIA2",
                    "server":"example.com",
                    "server_port":8443,
                    "server_ports":["8443", "20000:50000"],
                    "hop_interval":"30s"
                }]
            }""",
            "/data/user/0/space.deytt.connect/no_backup/sing-box/cache.db",
        )
        val outbound = JSONObject(result).getJSONArray("outbounds").getJSONObject(0)
        assertEquals(8443, outbound.getInt("server_port"))
        assertFalse(outbound.has("server_ports"))
        assertFalse(outbound.has("hop_interval"))
    }

    @Test
    fun normalizesHysteriaPortRangesWhenOnlyServerPortsPresent() {
        val result = RuntimeProfile.withPrivateCacheFile(
            """{
                "inbounds":[{"type":"tun"}],
                "dns":{"servers":[{"type":"local","tag":"local-dns"}]},
                "route":{"final":"route:NL:HYSTERIA2"},
                "outbounds":[{
                    "type":"hysteria2",
                    "tag":"route:NL:HYSTERIA2",
                    "server":"example.com",
                    "server_ports":["8443", "20000-50000"],
                    "hop_interval":"30s"
                }]
            }""",
            "/data/user/0/space.deytt.connect/no_backup/sing-box/cache.db",
        )
        val outbound = JSONObject(result).getJSONArray("outbounds").getJSONObject(0)
        assertFalse(outbound.has("server_port"))
        val ports = outbound.getJSONArray("server_ports")
        assertEquals(2, ports.length())
        assertEquals("8443:8443", ports.getString(0))
        assertEquals("20000:50000", ports.getString(1))
    }

    @Test
    fun clampsAggressiveUrltestTuicAndAnyTlsIntervals() {
        val result = RuntimeProfile.withPrivateCacheFile(
            """{
                "log":{"level":"info"},
                "inbounds":[{"type":"tun"}],
                "dns":{"servers":[{"type":"local","tag":"local-dns"}]},
                "route":{"final":"auto-fast"},
                "outbounds":[
                    {"type":"urltest","tag":"auto-fast","outbounds":["route:NL"],"interval":"30s","idle_timeout":"30s"},
                    {"type":"urltest","tag":"auto-slow","outbounds":["route:NL"],"interval":"15m","idle_timeout":"15m"},
                    {"type":"urltest","tag":"auto-hour","outbounds":["route:NL"],"interval":"1h","idle_timeout":"30m"},
                    {"type":"tuic","tag":"route:NL:TUIC","heartbeat":"10s"},
                    {"type":"tuic","tag":"route:DE:TUIC"},
                    {"type":"tuic","tag":"route:IT:TUIC","heartbeat":"90s"},
                    {"type":"anytls","tag":"route:FI:ANYTLS","idle_session_check_interval":"15s","min_idle_session":2},
                    {"type":"anytls","tag":"route:NL:ANYTLS"},
                    {"type":"hysteria2","tag":"route:NL:HY2","server_ports":["20000:50000"],"hop_interval":"30s"}
                ],
                "endpoints":[
                    {"type":"wireguard","tag":"awg-legacy","persistent_keepalive_interval":25,"peers":[{"persistent_keepalive_interval":25}]}
                ]
            }""",
            "/data/user/0/space.deytt.connect/no_backup/sing-box/cache.db",
        )
        val root = JSONObject(result)
        assertEquals("warn", root.getJSONObject("log").getString("level"))
        val outbounds = root.getJSONArray("outbounds")
        assertEquals("30m", outbounds.getJSONObject(0).getString("interval"))
        assertEquals("30m", outbounds.getJSONObject(0).getString("idle_timeout"))
        assertEquals("30m", outbounds.getJSONObject(1).getString("interval"))
        assertEquals("30m", outbounds.getJSONObject(1).getString("idle_timeout"))
        assertEquals("1h", outbounds.getJSONObject(2).getString("interval"))
        assertEquals("60m", outbounds.getJSONObject(2).getString("idle_timeout"))
        assertEquals("60s", outbounds.getJSONObject(3).getString("heartbeat"))
        assertEquals("60s", outbounds.getJSONObject(4).getString("heartbeat"))
        assertEquals("90s", outbounds.getJSONObject(5).getString("heartbeat"))
        assertEquals("120s", outbounds.getJSONObject(6).getString("idle_session_check_interval"))
        assertEquals(0, outbounds.getJSONObject(6).getInt("min_idle_session"))
        assertEquals("120s", outbounds.getJSONObject(7).getString("idle_session_check_interval"))
        assertEquals(0, outbounds.getJSONObject(7).getInt("min_idle_session"))
        assertEquals("120s", outbounds.getJSONObject(8).getString("hop_interval"))
        val endpoint = root.getJSONArray("endpoints").getJSONObject(0)
        assertEquals(60, endpoint.getInt("persistent_keepalive_interval"))
        assertEquals(60, endpoint.getJSONArray("peers").getJSONObject(0).getInt("persistent_keepalive_interval"))
    }

    @Test
    fun prunesUnreachableOutboundsAndEndpoints() {
        val pruned = JSONObject(RuntimeProfile.pruneUnused(
            """{
                "inbounds":[{"type":"tun"}],
                "dns":{"servers":[{"type":"local","tag":"local-dns"},{"type":"https","tag":"remote-dns","detour":"route:DE:HYSTERIA2"}]},
                "route":{"final":"route:DE:HYSTERIA2","rules":[{"domain_suffix":["google.com"],"outbound":"route:DE"}]},
                "outbounds":[
                    {"type":"urltest","tag":"auto","outbounds":["route:NL:TUIC"]},
                    {"type":"selector","tag":"route:DE","outbounds":["route:DE:VLESS"]},
                    {"type":"vless","tag":"route:DE:VLESS"},
                    {"type":"hysteria2","tag":"route:DE:HYSTERIA2"},
                    {"type":"tuic","tag":"route:NL:TUIC"},
                    {"type":"direct","tag":"direct"}
                ],
                "endpoints":[{"type":"wireguard","tag":"awg-legacy","persistent_keepalive_interval":25}]
            }"""
        ))
        val tags = (0 until pruned.getJSONArray("outbounds").length())
            .map { pruned.getJSONArray("outbounds").getJSONObject(it).getString("tag") }
            .toSet()
        assertEquals(setOf("route:DE", "route:DE:VLESS", "route:DE:HYSTERIA2", "direct"), tags)
        assertFalse(pruned.has("endpoints"))
    }

    @Test
    fun clampsAwgUserspaceKeepaliveWithoutTouchingZero() {
        val input = "private_key=abc\npersistent_keepalive_interval=25\npersistent_keepalive_interval=0\npersistent_keepalive_interval=120\n"
        val output = RuntimeProfile.clampAwgKeepalive(input)
        assertEquals("private_key=abc\npersistent_keepalive_interval=60\npersistent_keepalive_interval=0\npersistent_keepalive_interval=120\n", output)
    }
}
