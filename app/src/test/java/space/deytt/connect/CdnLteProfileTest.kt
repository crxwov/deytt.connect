package space.deytt.connect

import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertTrue
import org.junit.Test

class CdnLteProfileTest {
    private fun metadata(path: String): String {
        val outbound = JSONObject()
            .put("tag", "route:DE:LTE")
            .put("protocol", "vless")
            .put(
                "settings",
                JSONObject().put(
                    "vnext",
                    JSONArray().put(
                        JSONObject()
                            .put("address", "front.deytt.space")
                            .put("port", 443)
                            .put(
                                "users",
                                JSONArray().put(
                                    JSONObject()
                                        .put("id", "12345678-1234-1234-1234-123456789abc")
                                        .put("encryption", "none"),
                                ),
                            ),
                    ),
                ),
            )
            .put(
                "streamSettings",
                JSONObject()
                    .put("network", "xhttp")
                    .put("security", "tls")
                    .put(
                        "tlsSettings",
                        JSONObject()
                            .put("serverName", "front.deytt.space")
                            .put("alpn", JSONArray().put("h2").put("http/1.1"))
                            .put("fingerprint", "firefox"),
                    )
                    .put(
                        "xhttpSettings",
                        JSONObject()
                            .put("path", path)
                            .put("mode", "packet-up")
                            .put(
                                "extra",
                                JSONObject()
                                    .put("uplinkHTTPMethod", "GET")
                                    .put("uplinkDataPlacement", "header")
                                    .put("uplinkDataKey", "data")
                                    .put("noSSEHeader", true)
                                    .put("scMaxEachPostBytes", 4096)
                                    .put("scMinPostsIntervalMs", 30)
                                    .put("serverMaxHeaderBytes", 32768),
                            ),
                    ),
            )
        return LocalBase64.encode(
            JSONObject().put("version", 1).put("outbound", outbound).toString().toByteArray(),
        )
    }

    private fun profile(): String = JSONObject()
        .put(
            "outbounds",
            JSONArray().put(JSONObject().put("type", "selector").put("tag", "автоподбор")),
        )
        .toString()

    @Test fun acceptsRotatedServerPath() {
        val updated = CdnLteProfile.attach(
            profile(),
            metadata("/assets/e3a1c9f047bc6d82a5710fb4c3928e65/stream/"),
        )
        assertTrue(JSONObject(updated).optJSONObject("deytt")?.has("cdn_lte") == true)
    }

    @Test fun stillAcceptsLegacyPath() {
        CdnLteProfile.attach(profile(), metadata("/api/v2/cdn-lte-stream/"))
    }

    @Test fun rejectsMalformedPath() {
        listOf("", "/", "assets/stream/", "/x".repeat(129)).forEach { path ->
            assertTrue(
                "path must be rejected: $path",
                runCatching { CdnLteProfile.attach(profile(), metadata(path)) }.isFailure,
            )
        }
    }

    @Test fun rejectsMetadataTwice() {
        val withLte = CdnLteProfile.attach(profile(), metadata("/assets/abc/stream/"))
        assertTrue(runCatching { CdnLteProfile.attach(withLte, metadata("/assets/abc/stream/")) }.isFailure)
    }

    @Test fun usesOnlyReachableAddressFamilyFromTheUnderlyingNetworkInResolverOrder() {
        val base = CdnLteProfile.attach(profile(), metadata("/sample/stream/"))
        var calls = 0
        val addresses = CdnLteProfile.resolveIps(base) { host ->
            assertTrue(host == "front.deytt.space")
            calls++
            arrayOf("2001:db8::1", "192.0.2.2", "192.0.2.1", "192.0.2.2").map {
                java.net.InetAddress.getByName(it)
            }.toTypedArray()
        }
        assertTrue(calls == 1)
        assertTrue(addresses == listOf("192.0.2.2", "192.0.2.1"))
        val alternate = JSONObject(CdnLteProfile.buildXrayConfig(base, 12345, addresses.drop(1)))
        val outbound = alternate.getJSONArray("outbounds").getJSONObject(0)
        assertTrue(outbound.getJSONObject("settings").getJSONArray("vnext").getJSONObject(0)
            .getString("address") == "192.0.2.1")
        assertTrue(outbound.getJSONObject("streamSettings").getJSONObject("tlsSettings")
            .getString("serverName") == "front.deytt.space")
    }

    @Test fun onlyTheLteFrontUsesDirectBootstrapNotTheClientOrMeasurementApi() {
        val base = JSONObject(CdnLteProfile.attach(profile(), metadata("/sample/stream/")))
            .put("route", JSONObject().put("rules", JSONArray()).put("final", CdnLteProfile.ROUTE_TAG))
            .put("dns", JSONObject().put("rules", JSONArray()))
            .toString()
        val routed = JSONObject(SplitTunnelProfile.apply(CdnLteProfile.useSocksPort(base, 12345, listOf("192.0.2.1"))))
        for (section in listOf("route", "dns")) {
            val rules = routed.getJSONObject(section).getJSONArray("rules")
            val local = (0 until rules.length()).map(rules::getJSONObject).filter {
                it.optString("outbound") == "direct" || it.optString("server") == "local-dns"
            }
            assertTrue(local.any { it.optJSONArray("domain")?.toString()?.contains("front.deytt.space") == true })
            assertTrue("Unexpected catch-all in $section", local.none {
                it.optJSONArray("domain_suffix")?.toString()?.contains("deytt.space") == true
            })
        }
    }

    @Test fun reusesResolvedIpsAndBypassesFallbackDns() {
        val base = JSONObject(CdnLteProfile.attach(profile(), metadata("/assets/abc/stream/")))
            .put("route", JSONObject().put("rules", JSONArray()))
            .put("dns", JSONObject().put("rules", JSONArray()))
            .toString()
        val resolved = listOf("203.0.113.10")
        val xray = JSONObject(CdnLteProfile.buildXrayConfig(base, 10808, resolved))
        val xrayAddress = xray.getJSONArray("outbounds").getJSONObject(0)
            .getJSONObject("settings").getJSONArray("vnext").getJSONObject(0).getString("address")
        assertTrue(xrayAddress == "203.0.113.10")
        val singbox = JSONObject(CdnLteProfile.useSocksPort(base, 10808, resolved))
        val rules = singbox.getJSONObject("route").getJSONArray("rules")
        val directCidrs = (0 until rules.length())
            .mapNotNull(rules::optJSONObject)
            .firstOrNull { it.has("ip_cidr") }
            ?.getJSONArray("ip_cidr")
            ?.let { arr -> (0 until arr.length()).map(arr::getString).toSet() }
            .orEmpty()
        assertTrue("203.0.113.10/32" in directCidrs)
        assertTrue("77.88.8.8/32" in directCidrs)
        assertTrue("8.8.8.8/32" in directCidrs)
    }
}
