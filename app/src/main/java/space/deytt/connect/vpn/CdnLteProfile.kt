package space.deytt.connect

import org.json.JSONArray
import org.json.JSONObject
import java.net.Inet4Address
import java.net.InetAddress
import java.net.ServerSocket
import java.util.UUID

internal object CdnLteProfile {
    const val ROUTE_TAG = "route:DE:LTE"
    private const val HOST = "front.deytt.space"
    private const val SOCKS_TAG = ROUTE_TAG
    private val deyttHost = Regex("(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\\.)*deytt\\.space")

    fun attach(profile: String, encodedMetadata: String?): String {
        if (encodedMetadata.isNullOrBlank()) return profile
        require(encodedMetadata.length <= 8192) { "Метаданные LTE-маршрута слишком велики" }
        val metadata = JSONObject(String(LocalBase64.decode(encodedMetadata), Charsets.UTF_8))
        require(metadata.optInt("version") == 1) { "Неизвестная версия LTE-маршрута" }
        val outbound = metadata.getJSONObject("outbound")
        validateOutbound(outbound)

        val root = JSONObject(profile)
        val outbounds = root.getJSONArray("outbounds")
        require((0 until outbounds.length()).none {
            outbounds.optJSONObject(it)?.optString("tag") == ROUTE_TAG
        }) { "LTE-маршрут уже присутствует в профиле" }
        val extension = root.optJSONObject("deytt") ?: JSONObject()
        require(!extension.has("cdn_lte")) { "LTE-метаданные уже присутствуют в профиле" }
        extension.put("cdn_lte", outbound)
        root.put("deytt", extension)

        val sock = JSONObject()
            .put("type", "socks")
            .put("tag", SOCKS_TAG)
            .put("server", "127.0.0.1")
            .put("server_port", 1)
        val updated = JSONArray()
        var inserted = false
        for (index in 0 until outbounds.length()) {
            val item = outbounds.getJSONObject(index)
            updated.put(item)
            if (!inserted && item.optString("tag").contains("автоподбор", ignoreCase = true)) {
                require(item.optString("type") in setOf("urltest", "selector")) {
                    "Автоподбор в подписке имеет неверный формат"
                }
                updated.put(sock)
                inserted = true
            }
        }
        require(inserted) { "В подписке отсутствует автоподбор" }
        root.put("outbounds", updated)
        return root.toString()
    }

    fun hasValidMetadata(profile: String): Boolean = runCatching { readOutbound(profile) }.isSuccess

    fun allocateSocksPort(): Int = ServerSocket(0, 0, java.net.InetAddress.getByName("127.0.0.1")).use {
        it.localPort
    }

    fun resolveIps(profile: String, resolve: (String) -> Array<InetAddress>): List<String> {
        val outbound = readOutbound(profile)
        val server = outbound.getJSONObject("settings").getJSONArray("vnext").getJSONObject(0)
        val host = server.optString("address").ifBlank { HOST }
        return runCatching {
            // The TUN rejects IPv6. An AAAA result must not displace a usable IPv4 front.
            resolve(host).filterIsInstance<Inet4Address>()
                .mapNotNull { it.hostAddress?.takeIf(String::isNotBlank) }
                .distinct()
        }.getOrNull()?.takeIf { it.isNotEmpty() } ?: listOf("188.72.103.4")
    }

    fun buildXrayConfig(profile: String, socksPort: Int, resolvedIps: List<String>): String {
        require(socksPort in 1..65535)
        val outbound = readOutbound(profile)
        val server = outbound.getJSONObject("settings").getJSONArray("vnext").getJSONObject(0)
        val resolvedIp = resolvedIps.first()
        server.put("address", resolvedIp)
        return JSONObject()
            .put("log", JSONObject().put("loglevel", "warning"))
            .put("dns", JSONObject().put("servers", JSONArray()
                .put("77.88.8.8")
                .put("8.8.8.8")
                .put("localhost")))
            .put("inbounds", JSONArray().put(
                JSONObject()
                    .put("listen", "127.0.0.1")
                    .put("port", socksPort)
                    .put("protocol", "socks")
                    .put("settings", JSONObject().put("auth", "noauth").put("udp", true)),
            ))
            .put("outbounds", JSONArray().put(outbound))
            .toString()
    }

    fun useSocksPort(profile: String, socksPort: Int, resolvedIps: List<String>): String {
        require(socksPort in 1..65535)
        val root = JSONObject(profile)
        val outbounds = root.getJSONArray("outbounds")
        val socks = (0 until outbounds.length())
            .mapNotNull(outbounds::optJSONObject)
            .firstOrNull { it.optString("tag") == SOCKS_TAG }
            ?: throw IllegalArgumentException("В профиле отсутствует локальный LTE-маршрут")
        require(socks.optString("type") == "socks" && socks.optString("server") == "127.0.0.1")
        socks.put("server_port", socksPort)

        // Ensure Xray's upstream connection to the Yandex Cloud CDN distribution
        // and its DNS queries are routed directly, avoiding circular routing inside sing-box TUN.
        val routeObj = root.optJSONObject("route")
        val rules = routeObj?.optJSONArray("rules")
        val lteHost = runCatching {
            readOutbound(profile).getJSONObject("settings").getJSONArray("vnext").getJSONObject(0).optString("address")
        }.getOrNull()?.takeIf(String::isNotBlank) ?: HOST
        if (rules != null) {
            val directCidrSet = linkedSetOf(
                "188.72.103.0/24",
                "77.88.8.8/32",
                "8.8.8.8/32",
            )
            resolvedIps.forEach { ip ->
                val prefix = if (ip.contains(':')) 128 else 32
                directCidrSet.add("$ip/$prefix")
            }
            val directIps = JSONArray(directCidrSet.toList())
            val directDomainRule = JSONObject()
                .put("domain", JSONArray().put(lteHost))
                .put("domain_suffix", JSONArray().put(".yccdn.ru"))
                .put("outbound", "direct")
            val directIpRule = JSONObject()
                .put("ip_cidr", directIps)
                .put("outbound", "direct")
            val updatedRules = JSONArray().put(directDomainRule).put(directIpRule)
            for (i in 0 until rules.length()) {
                updatedRules.put(rules.get(i))
            }
            routeObj.put("rules", updatedRules)
        }

        val dnsObj = root.optJSONObject("dns")
        val dnsRules = dnsObj?.optJSONArray("rules")
        if (dnsRules != null) {
            val localDnsRule = JSONObject()
                .put("domain", JSONArray().put(lteHost))
                .put("domain_suffix", JSONArray().put(".yccdn.ru"))
                .put("action", "route")
                .put("server", "local-dns")
            val updatedDnsRules = JSONArray().put(localDnsRule)
            for (i in 0 until dnsRules.length()) {
                updatedDnsRules.put(dnsRules.get(i))
            }
            dnsObj.put("rules", updatedDnsRules)
        }

        return root.toString()
    }

    private fun readOutbound(profile: String): JSONObject {
        val outbound = JSONObject(profile).optJSONObject("deytt")
            ?.optJSONObject("cdn_lte")
            ?: throw IllegalArgumentException("Сервер не выдал LTE-маршрут для этой подписки")
        validateOutbound(outbound)
        return JSONObject(outbound.toString())
    }

    private fun validateOutbound(outbound: JSONObject) {
        require(outbound.optString("tag") == ROUTE_TAG && outbound.optString("protocol") == "vless")
        val server = outbound.getJSONObject("settings").getJSONArray("vnext").getJSONObject(0)
        val address = server.optString("address")
        require(deyttHost.matches(address) && server.optInt("port") in 1..65535)
        val users = server.getJSONArray("users")
        require(users.length() == 1)
        val user = users.getJSONObject(0)
        val id = user.optString("id")
        UUID.fromString(id)
        require(user.optString("encryption") == "none")
        val stream = outbound.getJSONObject("streamSettings")
        require(stream.optString("network") == "xhttp" && stream.optString("security") == "tls")
        val tls = stream.getJSONObject("tlsSettings")
        val fp = tls.optString("fingerprint")
        require(deyttHost.matches(tls.optString("serverName")) && fp.matches(Regex("[a-z0-9_]{1,32}")))
        val alpn = tls.getJSONArray("alpn")
        require(alpn.length() in 1..3 && (0 until alpn.length()).all { alpn.optString(it) in setOf("h2", "http/1.1", "h3") })
        val xhttp = stream.getJSONObject("xhttpSettings")
        require(xhttp.optString("mode") in setOf("auto", "packet-up", "stream-up", "stream-one"))
        // The server rotates the xhttp route to keep it out of public configs, so
        // validate the path shape instead of pinning a secret constant in the client.
        requireValidXhttpPath(xhttp.optString("path"))
        val extra = xhttp.optJSONObject("extra")
        if (extra != null) {
            require(extra.optString("uplinkHTTPMethod").isNotBlank())
            require(extra.optString("uplinkDataPlacement").isNotBlank())
            require(extra.optString("uplinkDataKey").isNotBlank())
            require(extra.optInt("scMaxEachPostBytes", 1) > 0)
            require(extra.optInt("scMinPostsIntervalMs", 0) >= 0)
            require(extra.optInt("serverMaxHeaderBytes", 1) > 0)
        }
    }

    private fun requireValidXhttpPath(path: String) {
        require(path.length in 2..256 && path.startsWith("/")) {
            "LTE-маршрут имеет недопустимый путь"
        }
    }
}
