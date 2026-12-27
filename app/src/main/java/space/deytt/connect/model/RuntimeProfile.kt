package space.deytt.connect

import org.json.JSONArray
import org.json.JSONObject

/** Adds Android-only paths without persisting device-specific data in the subscription. */
object RuntimeProfile {
    // Strip subscription listeners first. Only the app can add authenticated loopback listeners.
    internal fun forTunnel(config: String, cachePath: String, health: RouteProbeSession? = null): String {
        val sanitized = withPrivateCacheFile(pruneUnused(config), cachePath)
        return if (health == null) sanitized else RouteProxyProbe.withHealthCheck(sanitized, health)
    }

    internal fun forProbes(config: String, cachePath: String, sessions: Map<String, RouteProbeSession>): String =
        RouteProxyProbe.batchConfiguration(withPrivateCacheFile(config, cachePath), sessions)

    fun withPrivateCacheFile(config: String, absoluteCachePath: String): String {
        require(absoluteCachePath.startsWith('/')) { "Путь к cache-file должен быть абсолютным" }
        val root = try {
            JSONObject(config)
        } catch (error: Exception) {
            throw IllegalArgumentException("Сохранённый профиль повреждён", error)
        }
        root.remove("deytt")
        root.remove("certificate")
        root.remove("services")
        root.put("log", JSONObject().apply {
            put("disabled", false)
            put("level", "warn")
        })
        val cacheFile = JSONObject().apply {
            put("enabled", true)
            put("path", absoluteCachePath)
            put("store_fakeip", false)
            put("store_dns", false)
        }
        root.put("experimental", JSONObject().apply {
            put("cache_file", cacheFile)
        })

        val inbounds = root.optJSONArray("inbounds")
            ?: throw IllegalArgumentException("В профиле отсутствуют входящие подключения")
        val filteredInbounds = JSONArray()
        for (index in 0 until inbounds.length()) {
            val inbound = inbounds.optJSONObject(index) ?: continue
            if (inbound.optString("type") == "tun") {
                inbound.put("dns_mode", "hijack")
                val addresses = inbound.optJSONArray("address")
                    ?: JSONArray().also { inbound.put("address", it) }
                val hasIpv6 = (0 until addresses.length()).any {
                    addresses.optString(it).contains(':')
                }
                if (!hasIpv6) {
                    addresses.put("fdfe:dcba:9876::1/126")
                }
                inbound.put("auto_route", true)
                inbound.put("strict_route", true)
                inbound.put("stack", "mixed")
                filteredInbounds.put(inbound)
            }
        }
        require(filteredInbounds.length() > 0) { "В профиле отсутствует TUN-подключение" }
        root.put("inbounds", filteredInbounds)

        sanitizeOutbounds(root.optJSONArray("outbounds"))
        sanitizeOutbounds(root.optJSONArray("endpoints"))

        val dns = root.optJSONObject("dns")
            ?: throw IllegalArgumentException("В профиле отсутствуют настройки DNS")
        dns.put("strategy", "ipv4_only")
        val servers = dns.optJSONArray("servers")
            ?: throw IllegalArgumentException("В профиле отсутствуют DNS-серверы")
        var bootstrapFound = false
        for (index in 0 until servers.length()) {
            val server = servers.optJSONObject(index) ?: continue
            if (server.optString("tag") != "local-dns") continue
            server.put("type", "local")
            server.remove("server")
            server.remove("server_port")
            server.remove("detour")
            server.remove("path")
            server.remove("tls")
            bootstrapFound = true
        }
        if (!bootstrapFound) {
            servers.put(
                JSONObject()
                    .put("type", "local")
                    .put("tag", "local-dns"),
            )
        }
        val route = root.optJSONObject("route")
            ?: throw IllegalArgumentException("В профиле отсутствуют правила маршрутизации")
        val isBypassRoute = route.optString("final") == SplitTunnelProfile.OPENFLUX_OUTBOUND ||
            route.optString("final") == CdnLteProfile.ROUTE_TAG
        route.put("default_domain_resolver", if (isBypassRoute) {
            "remote-dns"
        } else "local-dns")

        val rules = route.optJSONArray("rules") ?: JSONArray().also { route.put("rules", it) }
        val hasIpv6Reject = (0 until rules.length()).any { index ->
            val rule = rules.optJSONObject(index)
            rule != null && rule.optInt("ip_version") == 6 && rule.optString("action") == "reject"
        }
        val hasQuicReject = (0 until rules.length()).any { index ->
            val rule = rules.optJSONObject(index)
            if (rule == null || rule.optString("action") != "reject") return@any false
            val protocolArray = rule.optJSONArray("protocol")
            rule.optString("protocol") == "quic" ||
                (protocolArray != null && (0 until protocolArray.length()).any { protocolArray.optString(it) == "quic" })
        }
        if (!hasIpv6Reject || !hasQuicReject) {
            val mergedRules = JSONArray()
            var inserted = false
            val missingRules = buildList {
                if (!hasIpv6Reject) add(JSONObject().put("ip_version", 6).put("action", "reject"))
                // Reject sniffed client QUIC entering TUN so HTTP/3 falls back to TCP HTTP/2 without gVisor/SOCKS UDP overhead.
                if (!hasQuicReject) add(JSONObject().put("protocol", "quic").put("action", "reject"))
            }
            for (index in 0 until rules.length()) {
                val rule = rules.optJSONObject(index) ?: continue
                if (!inserted && rule.optString("action") !in listOf("sniff", "hijack-dns")) {
                    missingRules.forEach(mergedRules::put)
                    inserted = true
                }
                mergedRules.put(rule)
            }
            if (!inserted) {
                missingRules.forEach(mergedRules::put)
            }
            route.put("rules", mergedRules)
        }

        return root.toString()
    }

    fun sanitizeOutbounds(items: org.json.JSONArray?) {
        if (items == null) return
        for (index in 0 until items.length()) {
            val item = items.optJSONObject(index) ?: continue
            sanitizeOutbound(item)
        }
    }

    private fun parseDurationSeconds(raw: String): Long? {
        val trimmed = raw.trim().lowercase()
        val match = Regex("^(\\d+)([smh])$").matchEntire(trimmed) ?: return null
        val value = match.groupValues[1].toLongOrNull() ?: return null
        return when (match.groupValues[2]) {
            "s" -> value
            "m" -> value * 60L
            "h" -> value * 3600L
            else -> null
        }
    }

    fun sanitizeOutbound(outbound: JSONObject) {
        when (outbound.optString("type")) {
            "urltest" -> {
                val intervalSec = parseDurationSeconds(outbound.optString("interval"))
                val effectiveIntervalSec = if (intervalSec == null || intervalSec < 1800L) {
                    outbound.put("interval", "30m")
                    1800L
                } else intervalSec
                val idleTimeoutSec = parseDurationSeconds(outbound.optString("idle_timeout"))
                if (idleTimeoutSec == null || idleTimeoutSec < effectiveIntervalSec) {
                    outbound.put("idle_timeout", "${effectiveIntervalSec / 60L}m")
                }
            }
            "tuic" -> {
                val heartbeatSec = parseDurationSeconds(outbound.optString("heartbeat"))
                if (heartbeatSec == null || heartbeatSec < 60L) {
                    outbound.put("heartbeat", "60s")
                }
            }
            "anytls" -> {
                val checkSec = parseDurationSeconds(outbound.optString("idle_session_check_interval"))
                if (checkSec == null || checkSec < 120L) {
                    outbound.put("idle_session_check_interval", "120s")
                }
                outbound.put("min_idle_session", 0)
            }
            "wireguard" -> {
                val keepalive = outbound.optInt("persistent_keepalive_interval", 0)
                if (keepalive in 1..59) {
                    outbound.put("persistent_keepalive_interval", 60)
                }
                val peers = outbound.optJSONArray("peers")
                if (peers != null) {
                    for (i in 0 until peers.length()) {
                        val peer = peers.optJSONObject(i) ?: continue
                        val peerKeepalive = peer.optInt("persistent_keepalive_interval", 0)
                        if (peerKeepalive in 1..59) {
                            peer.put("persistent_keepalive_interval", 60)
                        }
                    }
                }
            }
        }
        val serverPorts = outbound.optJSONArray("server_ports") ?: return
        val hasServerPort = outbound.has("server_port") && outbound.optInt("server_port") > 0
        val validRanges = org.json.JSONArray()
        for (i in 0 until serverPorts.length()) {
            val entry = serverPorts.optString(i).trim()
            if (entry.isEmpty()) continue
            if (entry.all { it.isDigit() }) {
                validRanges.put("$entry:$entry")
            } else if (entry.contains(":") || entry.contains("-")) {
                validRanges.put(entry.replace("-", ":"))
            }
        }
        if (hasServerPort) {
            outbound.remove("server_ports")
            outbound.remove("hop_interval")
            outbound.remove("hop_interval_max")
        } else if (validRanges.length() > 0) {
            outbound.put("server_ports", validRanges)
            if (outbound.optString("type") == "hysteria2") {
                val hopSec = parseDurationSeconds(outbound.optString("hop_interval"))
                if (hopSec == null || hopSec < 120L) {
                    outbound.put("hop_interval", "120s")
                }
            }
        } else {
            outbound.remove("server_ports")
            outbound.remove("hop_interval")
            outbound.remove("hop_interval_max")
        }
    }

    /** Removes unreachable outbounds and endpoints (such as unused urltest/wireguard keepalives). */
    fun pruneUnused(config: String): String {
        val root = JSONObject(config)
        val outbounds = root.optJSONArray("outbounds") ?: return config
        val endpoints = root.optJSONArray("endpoints")
        val byTag = HashMap<String, JSONObject>()
        for (i in 0 until outbounds.length()) {
            val item = outbounds.optJSONObject(i) ?: continue
            val tag = item.optString("tag").trim()
            if (tag.isNotEmpty()) byTag[tag] = item
        }
        if (endpoints != null) {
            for (i in 0 until endpoints.length()) {
                val item = endpoints.optJSONObject(i) ?: continue
                val tag = item.optString("tag").trim()
                if (tag.isNotEmpty()) byTag[tag] = item
            }
        }
        val queue = ArrayDeque<String>()
        val reachable = HashSet<String>()
        fun enqueue(tag: String?) {
            val clean = tag?.trim().orEmpty()
            if (clean.isNotEmpty() && reachable.add(clean)) queue.add(clean)
        }
        enqueue("direct")
        enqueue("block")
        root.optJSONObject("route")?.let { route ->
            enqueue(route.optString("final"))
            val rules = route.optJSONArray("rules")
            if (rules != null) {
                for (i in 0 until rules.length()) {
                    enqueue(rules.optJSONObject(i)?.optString("outbound"))
                }
            }
        }
        root.optJSONObject("dns")?.optJSONArray("servers")?.let { servers ->
            for (i in 0 until servers.length()) {
                enqueue(servers.optJSONObject(i)?.optString("detour"))
            }
        }
        while (queue.isNotEmpty()) {
            val current = byTag[queue.removeFirst()] ?: continue
            enqueue(current.optString("detour"))
            if (current.optString("type") in setOf("selector", "urltest")) {
                val members = current.optJSONArray("outbounds")
                if (members != null) {
                    for (i in 0 until members.length()) {
                        enqueue(members.optString(i))
                    }
                }
            }
        }
        val filteredOutbounds = JSONArray()
        for (i in 0 until outbounds.length()) {
            val item = outbounds.optJSONObject(i) ?: continue
            val tag = item.optString("tag").trim()
            if (tag.isEmpty() || tag in reachable) filteredOutbounds.put(item)
        }
        root.put("outbounds", filteredOutbounds)
        if (endpoints != null) {
            val filteredEndpoints = JSONArray()
            for (i in 0 until endpoints.length()) {
                val item = endpoints.optJSONObject(i) ?: continue
                val tag = item.optString("tag").trim()
                if (tag.isEmpty() || tag in reachable) filteredEndpoints.put(item)
            }
            if (filteredEndpoints.length() > 0) {
                root.put("endpoints", filteredEndpoints)
            } else {
                root.remove("endpoints")
            }
        }
        return root.toString()
    }

    /** Raises non-zero WireGuard/AmneziaWG PersistentKeepalive intervals to protect mobile battery. */
    fun clampAwgKeepalive(userspaceConfig: String, minSeconds: Int = 60): String =
        Regex("^(\\s*persistent_keepalive_interval\\s*=\\s*)(\\d+)(\\s*)$", setOf(RegexOption.MULTILINE, RegexOption.IGNORE_CASE))
            .replace(userspaceConfig) { match ->
                val value = match.groupValues[2].toIntOrNull() ?: return@replace match.value
                if (value in 1 until minSeconds) "${match.groupValues[1]}$minSeconds${match.groupValues[3]}" else match.value
            }
}
