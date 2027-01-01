package space.deytt.connect

import org.json.JSONArray
import org.json.JSONObject

/** Uses the subscription's bypass list for both DNS and every tunnel transport. */
object SplitTunnelProfile {
    const val AWG_OUTBOUND = "deytt-awg"
    const val OPENFLUX_OUTBOUND = "deytt-openflux"
    const val L3AP_OUTBOUND = "deytt-l3ap"
    private const val GOOGLE_OUTBOUND = "route:DE"
    private const val DEYTT_DOMAIN = "deytt.space"
    private val defaultDirectSuffixes = listOf("ru", "su", "рф", "xn--p1ai", "yccdn.ru")
    private val defaultDirectDomains = listOf("cp.cloudflare.com")
    private val defaultProxyDomains = listOf(DEYTT_DOMAIN)
    private val defaultProxyDnsSuffixes = listOf(DEYTT_DOMAIN, "github.com", "githubusercontent.com", "photon.komoot.io", "ipinfo.io", "api.ipify.org")
    private val googleDomains = listOf(
        "google.com", "googleapis.com", "gstatic.com", "googleusercontent.com", "ggpht.com",
        "google.dev", "googletagmanager.com", "google-analytics.com", "g.co", "goo.gle",
        "deepmind.google", "ai.google", "about.google", "googlemail.com", "googleadservices.com", "recaptcha.net",
    )
    private val domainKeys = listOf("domain", "domain_suffix", "domain_regex", "domain_keyword")

    internal data class ClientPolicy(
        val directSuffixes: List<String> = defaultDirectSuffixes,
        val directDomains: List<String> = defaultDirectDomains,
        val proxyDomains: List<String> = defaultProxyDomains,
        val proxyDnsSuffixes: List<String> = defaultProxyDnsSuffixes,
        val googleOutbound: String = GOOGLE_OUTBOUND,
        val googleDomains: List<String> = SplitTunnelProfile.googleDomains,
        val routeOwnPackage: Boolean = true,
        val clearOnDeviceBlocked: Boolean = true,
    )

    internal fun readClientPolicy(root: JSONObject): ClientPolicy {
        val obj = root.optJSONObject("deytt")?.optJSONObject("client_policy") ?: return ClientPolicy()
        if (obj.optInt("version", 1) != 1) return ClientPolicy()
        fun listOrDefault(key: String, fallback: List<String>): List<String> {
            val arr = obj.optJSONArray(key) ?: return fallback
            return (0 until arr.length()).mapNotNull { i ->
                arr.optString(i).trim().lowercase(java.util.Locale.ROOT).takeIf(String::isNotEmpty)
            }.distinct()
        }
        return ClientPolicy(
            directSuffixes = listOrDefault("direct_suffixes", defaultDirectSuffixes),
            directDomains = listOrDefault("direct_domains", defaultDirectDomains),
            proxyDomains = listOrDefault("proxy_domains", defaultProxyDomains),
            proxyDnsSuffixes = listOrDefault("proxy_dns_suffixes", defaultProxyDnsSuffixes),
            googleOutbound = if (obj.has("google_outbound")) obj.optString("google_outbound").trim() else GOOGLE_OUTBOUND,
            googleDomains = listOrDefault("google_domains", googleDomains),
            routeOwnPackage = if (obj.has("route_own_package")) obj.optBoolean("route_own_package", true) else true,
            clearOnDeviceBlocked = if (obj.has("clear_on_device_blocked")) obj.optBoolean("clear_on_device_blocked", true) else true,
        )
    }

    private fun isBootstrapDirectRule(rule: JSONObject): Boolean {
        if (rule.optString("outbound") != "direct") return false
        if (rule.has("ip_cidr")) return true
        // Preserve CdnLteProfile's direct bootstrap rule for its CDN/domain.
        return listOf("domain", "domain_suffix").any { key ->
            val arr = rule.optJSONArray(key) ?: return@any false
            (0 until arr.length()).any { idx -> isDeyttDomain(arr.optString(idx)) }
        }
    }

    data class LocalGeoRuleSets(val geositePath: String, val geoipPath: String)

    data class AndroidAppFilter(val allowed: Set<String>?, val disallowed: Set<String>)

    fun androidAppFilter(
        providerAllowed: Collection<String>,
        providerDisallowed: Collection<String>,
        selectedPackages: Collection<String>,
        mode: String,
        ownPackage: String = BuildConfig.APPLICATION_ID,
    ): AndroidAppFilter {
        val allowed = providerAllowed.map(String::trim).filter(String::isNotEmpty).toSet()
        val disallowed = providerDisallowed.map(String::trim).filter(String::isNotEmpty).toSet()
        val selected = selectedPackages.map(String::trim).filter(String::isNotEmpty).toSet()
        val own = ownPackage.trim().takeIf(String::isNotEmpty)?.let(::setOf).orEmpty()
        val vpnOnly = mode == UserSplitTunnelStore.MODE_VPN_ONLY

        val included = when {
            vpnOnly && selected.isNotEmpty() -> (allowed - disallowed) + selected
            allowed.isNotEmpty() -> allowed - disallowed - if (vpnOnly) emptySet() else selected
            else -> null
        }
        return if (included != null) AndroidAppFilter(included + own, emptySet())
        else AndroidAppFilter(null, (disallowed + if (vpnOnly) emptySet() else selected) - own)
    }

    fun bypassSites(config: String): List<String> {
        val rules = JSONObject(apply(config)).getJSONObject("dns").getJSONArray("rules")
        val bypassRule = (0 until rules.length()).asSequence()
            .mapNotNull(rules::optJSONObject)
            .firstOrNull { it.optString("server") == "local-dns" }
        val suffixes = bypassRule?.optJSONArray("domain_suffix") ?: JSONArray()
        val activeSuffixes = (0 until suffixes.length()).map { "*.${suffixes.getString(it)}" }.toSet()
        return listOf("*.ru", "*.su", "*.рф", "*.xn--p1ai").filter { it in activeSuffixes }
    }

    fun apply(
        config: String,
        customDomains: Collection<String> = emptyList(),
        customPackages: Collection<String> = emptyList(),
        mode: String = UserSplitTunnelStore.MODE_BYPASS,
        proxyOutbound: String? = null,
        geoRuleSets: LocalGeoRuleSets? = null,
        ownPackage: String? = BuildConfig.APPLICATION_ID,
    ): String {
        val root = JSONObject(config)
        val policy = readClientPolicy(root)
        val route = root.getJSONObject("route")
        val rules = route.getJSONArray("rules")
        val vpnOnly = mode == UserSplitTunnelStore.MODE_VPN_ONLY
        val selectedOutbound = proxyOutbound ?: route.optString("final")
        val isLteRoute = selectedOutbound == CdnLteProfile.ROUTE_TAG
        val googleViaGermany = policy.googleOutbound.isNotBlank() &&
            policy.googleDomains.isNotEmpty() &&
            !isRussianRoute(selectedOutbound) &&
            !isBypassRoute(selectedOutbound) &&
            (hasGermanyRoute(root) || proxyOutbound == null)
        if (googleViaGermany) germanyRouteOutbounds(root)
        // These are the additional explicit rules in the provider's Happ profile.
        val suffixes = linkedSetOf<String>().apply { addAll(policy.directSuffixes) }
        val exact = linkedSetOf<String>().apply { addAll(policy.directDomains) }
        for (index in 0 until rules.length()) {
            val rule = rules.getJSONObject(index)
            if (rule.optString("outbound") != "direct") continue
            // Only copy plain domain rules; adding a DNS match must not widen a
            // rule constrained by an IP, port, application, or other condition.
            if (rule.keys().asSequence().any { it !in domainKeys + listOf("outbound", "action") }) continue
            rule.optJSONArray("domain_suffix")?.let { values ->
                for (i in 0 until values.length()) {
                    val domain = values.getString(i).removePrefix(".")
                    if (!isDeyttDomain(domain)) suffixes += domain
                }
            }
            rule.optJSONArray("domain")?.let { values ->
                for (i in 0 until values.length()) {
                    val domain = values.getString(i)
                    if (!isDeyttDomain(domain)) exact += domain
                }
            }
        }
        val customSuffixes = linkedSetOf<String>()
        val customExact = linkedSetOf<String>()
        for (item in customDomains) {
            val clean = item.trim().lowercase(java.util.Locale.ROOT)
            if (clean.isBlank()) continue
            if (clean.startsWith("*.")) {
                customSuffixes += clean.removePrefix("*.").removePrefix(".")
            } else {
                customExact += clean
            }
        }
        val hasIpv6Reject = (0 until rules.length()).any { index ->
            val rule = rules.optJSONObject(index)
            rule != null && rule.optInt("ip_version") == 6 && rule.optString("action") == "reject"
        }
        val added = JSONArray()
        if (selectedOutbound.isNotBlank() && selectedOutbound != "direct") {
            if (vpnOnly && policy.routeOwnPackage) {
                ownPackage?.trim()?.takeIf(String::isNotEmpty)?.let { packageName ->
                    added.put(JSONObject().put("package_name", JSONArray().put(packageName)).put("outbound", selectedOutbound))
                }
            }
            if (policy.proxyDomains.isNotEmpty()) {
                added.put(JSONObject().put("domain_suffix", JSONArray(policy.proxyDomains)).put("outbound", selectedOutbound))
            }
        }
        if (googleViaGermany) {
            added.put(JSONObject().put("domain_suffix", JSONArray(policy.googleDomains)).put("outbound", policy.googleOutbound))
        }
        added
            .put(JSONObject().put("domain_suffix", JSONArray(suffixes)).put("outbound", "direct"))
            .put(JSONObject().put("domain", JSONArray(exact)).put("outbound", "direct"))
        if (geoRuleSets != null && !vpnOnly) {
            ensureLocalGeoRuleSets(route, geoRuleSets)
            added.put(
                JSONObject()
                    .put("rule_set", JSONArray(listOf("geosite-ru", "geoip-ru")))
                    .put("outbound", "direct"),
            )
        }
        val customRules = JSONArray()
        val customOutbound = if (vpnOnly) selectedOutbound else "direct"
        if (customOutbound.isNotBlank()) {
            if (customSuffixes.isNotEmpty()) customRules.put(JSONObject().put("domain_suffix", JSONArray(customSuffixes)).put("outbound", customOutbound))
            if (customExact.isNotEmpty()) customRules.put(JSONObject().put("domain", JSONArray(customExact)).put("outbound", customOutbound))
        }
        val normalizedPackages = customPackages.map { it.trim() }.filter { it.isNotBlank() }.distinct()
        // In bypass mode excluded packages are enforced at the Android TUN level via exclude_package;
        // emitting package_name rules would trigger findConnectionOwner() Binder IPC on every connection.
        if (vpnOnly && normalizedPackages.isNotEmpty() && selectedOutbound.isNotBlank()) {
            customRules.put(JSONObject().put("package_name", JSONArray(normalizedPackages))
                .put("outbound", selectedOutbound))
        }
        if (!hasIpv6Reject) {
            added.put(JSONObject().put("ip_version", 6).put("action", "reject"))
        }
        // DNS/sniff actions and xray/LTE bootstrap direct rules must stay ahead
        // of ownPackage/domain routing so the local :xray process never loops into TUN.
        val merged = JSONArray()
        var inserted = false
        for (index in 0 until rules.length()) {
            val rule = rules.getJSONObject(index)
            val keepAhead = rule.optString("action") in listOf("sniff", "hijack-dns") ||
                isBootstrapDirectRule(rule)
            if (!inserted && !keepAhead) {
                for (i in 0 until added.length()) merged.put(added.getJSONObject(i))
                inserted = true
            }
            merged.put(rule)
        }
        if (!inserted) for (i in 0 until added.length()) merged.put(added.getJSONObject(i))
        for (i in 0 until customRules.length()) merged.put(customRules.getJSONObject(i))
        route.put("rules", merged)
        if (vpnOnly) route.put("final", "direct")

        val inbounds = root.optJSONArray("inbounds")
        if (inbounds != null) {
            for (index in 0 until inbounds.length()) {
                val inbound = inbounds.optJSONObject(index) ?: continue
                if (inbound.optString("type") == "tun") {
                    val addresses = inbound.optJSONArray("address") ?: JSONArray().also { inbound.put("address", it) }
                    val hasIpv6 = (0 until addresses.length()).any {
                        addresses.optString(it).contains(':')
                    }
                    if (!hasIpv6) {
                        addresses.put("fdfe:dcba:9876::1/126")
                    }
                    inbound.put("auto_route", true)
                    inbound.put("strict_route", true)
                    inbound.put("stack", "mixed")
                    if (normalizedPackages.isNotEmpty() && !vpnOnly) {
                        val currentExclude = inbound.optJSONArray("exclude_package") ?: JSONArray().also { inbound.put("exclude_package", it) }
                        val existingSet = (0 until currentExclude.length()).map { currentExclude.optString(it) }.toMutableSet()
                        normalizedPackages.forEach { pkg ->
                            if (existingSet.add(pkg)) {
                                currentExclude.put(pkg)
                            }
                        }
                    }
                }
            }
        }

        val dns = root.optJSONObject("dns") ?: JSONObject().also { root.put("dns", it) }
        val servers = dns.optJSONArray("servers") ?: JSONArray().also { dns.put("servers", it) }
        if ((0 until servers.length()).none { servers.optJSONObject(it)?.optString("tag") == "local-dns" }) {
            servers.put(JSONObject().put("type", "local").put("tag", "local-dns"))
        }
        dns.put("strategy", "ipv4_only")
        val selectedDnsServer = dns.optString("final").takeIf { it.isNotBlank() && it != "local-dns" } ?: "remote-dns"
        if (selectedOutbound.isNotBlank() && selectedOutbound != "direct") {
            for (i in 0 until servers.length()) {
                val server = servers.getJSONObject(i)
                if (server.optString("tag") == selectedDnsServer) server.put("detour", selectedOutbound)
            }
        }
        val dnsRules = JSONArray()
        val original = dns.optJSONArray("rules") ?: JSONArray()
        if (isLteRoute) {
            for (i in 0 until original.length()) {
                val rule = original.getJSONObject(i)
                if (rule.optString("server") == "local-dns" &&
                    (rule.has("domain") || rule.has("domain_suffix"))
                ) {
                    dnsRules.put(rule)
                }
            }
        }
        if (vpnOnly && policy.routeOwnPackage) {
            ownPackage?.trim()?.takeIf(String::isNotEmpty)?.let { packageName ->
                dnsRules.put(JSONObject().put("package_name", JSONArray().put(packageName)).put("action", "route").put("server", selectedDnsServer))
            }
        }
        if (policy.proxyDnsSuffixes.isNotEmpty()) {
            dnsRules.put(JSONObject().put("domain_suffix", JSONArray(policy.proxyDnsSuffixes)).put("action", "route").put("server", selectedDnsServer))
        }
        dnsRules
            .put(JSONObject().put("domain_suffix", JSONArray(suffixes)).put("action", "route").put("server", "local-dns"))
            .put(JSONObject().put("domain", JSONArray(exact)).put("action", "route").put("server", "local-dns"))
        if (geoRuleSets != null && !vpnOnly) {
            dnsRules.put(
                JSONObject()
                    .put("rule_set", JSONArray(listOf("geosite-ru")))
                    .put("action", "route")
                    .put("server", "local-dns"),
            )
        }
        val customDnsServer = if (vpnOnly) dns.optString("final").ifBlank { "remote-dns" } else "local-dns"
        if (customSuffixes.isNotEmpty()) dnsRules.put(JSONObject().put("domain_suffix", JSONArray(customSuffixes)).put("action", "route").put("server", customDnsServer))
        if (customExact.isNotEmpty()) dnsRules.put(JSONObject().put("domain", JSONArray(customExact)).put("action", "route").put("server", customDnsServer))
        for (i in 0 until original.length()) {
            val rule = original.getJSONObject(i)
            val legacyLocalDomains = rule.optString("server") == "local-dns" &&
                rule.keys().asSequence().all { it in domainKeys + listOf("action", "server") }
            if (!legacyLocalDomains) dnsRules.put(rule)
        }
        dns.put("rules", dnsRules)
        dns.put("reverse_mapping", true)
        return root.toString()
    }

    fun forAwg(
        config: String,
        port: Int,
        username: String,
        password: String,
        customDomains: Collection<String> = emptyList(),
        customPackages: Collection<String> = emptyList(),
        mode: String = UserSplitTunnelStore.MODE_BYPASS,
        geoRuleSets: LocalGeoRuleSets? = null,
        ownPackage: String? = BuildConfig.APPLICATION_ID,
    ): String {
        val root = JSONObject(forLocalProxy(config, port, username, password, AWG_OUTBOUND, customDomains, customPackages, mode, geoRuleSets, ownPackage))
        rewriteUdpDnsToDoh(root, AWG_OUTBOUND)
        return root.toString()
    }

    fun forL3ap(
        config: String,
        port: Int,
        username: String,
        password: String,
        customDomains: Collection<String> = emptyList(),
        customPackages: Collection<String> = emptyList(),
        mode: String = UserSplitTunnelStore.MODE_BYPASS,
        geoRuleSets: LocalGeoRuleSets? = null,
        ownPackage: String? = BuildConfig.APPLICATION_ID,
    ): String {
        val root = JSONObject(forLocalProxy(config, port, username, password, L3AP_OUTBOUND, customDomains, customPackages, mode, geoRuleSets, ownPackage))
        rewriteUdpDnsToDoh(root, L3AP_OUTBOUND)
        return root.toString()
    }

    private fun rewriteUdpDnsToDoh(root: JSONObject, outbound: String) {
        val dns = root.optJSONObject("dns") ?: JSONObject().also { root.put("dns", it) }
        val servers = dns.optJSONArray("servers") ?: JSONArray().also { dns.put("servers", it) }
        for (i in 0 until servers.length()) {
            val server = servers.optJSONObject(i) ?: continue
            val tag = server.optString("tag")
            if (tag == "local-dns") continue
            if (server.optString("type") == "udp") {
                val addr = server.optString("server").ifBlank { "1.1.1.1" }
                servers.put(i, JSONObject().put("type", "https").put("tag", tag)
                    .put("server", addr).put("server_port", 443).put("path", "/dns-query")
                    .put("detour", outbound))
            }
        }
        if ((0 until servers.length()).none { servers.optJSONObject(it)?.optString("tag") != "local-dns" }) {
            servers.put(JSONObject().put("type", "https").put("tag", "remote-dns")
                .put("server", "1.1.1.1").put("server_port", 443).put("path", "/dns-query")
                .put("detour", outbound))
            dns.put("final", "remote-dns")
        }
    }

    fun forOpenFlux(
        config: String,
        port: Int,
        username: String,
        password: String,
        customDomains: Collection<String> = emptyList(),
        customPackages: Collection<String> = emptyList(),
        mode: String = UserSplitTunnelStore.MODE_BYPASS,
        geoRuleSets: LocalGeoRuleSets? = null,
        ownPackage: String? = BuildConfig.APPLICATION_ID,
    ): String {
        val root = JSONObject(forLocalProxy(config, port, username, password, OPENFLUX_OUTBOUND, customDomains, customPackages, mode, geoRuleSets, ownPackage))
        val route = root.getJSONObject("route")
        val original = route.getJSONArray("rules")
        // The carrier exit supports IPv4 TCP. Capture IPv6 in the same TUN and
        // reject it before direct exceptions so Android cannot leak around it.
        val rules = JSONArray().put(JSONObject().put("ip_version", 6).put("action", "reject"))
        for (i in 0 until original.length()) rules.put(original.getJSONObject(i))
        route.put("rules", rules)
        val inbounds = root.getJSONArray("inbounds")
        for (i in 0 until inbounds.length()) {
            val inbound = inbounds.getJSONObject(i)
            if (inbound.optString("type") != "tun") continue
            val addresses = inbound.getJSONArray("address")
            if ((0 until addresses.length()).none { addresses.getString(it).contains(':') }) {
                addresses.put("fdfe:dcba:9876::1/126")
            }
            inbound.put("auto_route", true)
            inbound.remove("route_address")
            inbound.remove("route_exclude_address")
        }
        // TCP DoH uses the encrypted carrier; local DNS remains only for the
        // existing explicit bypass domains. No UDP or direct remote resolver.
        val dns = root.optJSONObject("dns") ?: JSONObject().also { root.put("dns", it) }
        val servers = dns.optJSONArray("servers") ?: JSONArray().also { dns.put("servers", it) }
        if ((0 until servers.length()).none { servers.optJSONObject(it)?.optString("tag") == "local-dns" }) {
            servers.put(JSONObject().put("type", "local").put("tag", "local-dns"))
        }
        dns.put("strategy", "ipv4_only")
        val bypassRules = JSONArray()
        val dnsRules = dns.getJSONArray("rules")
        for (i in 0 until dnsRules.length()) {
            val rule = dnsRules.getJSONObject(i)
            val ownAppRule = ownPackage?.trim()?.takeIf(String::isNotEmpty)?.let { packageName ->
                rule.optJSONArray("package_name")?.let { packages ->
                    (0 until packages.length()).any { packages.optString(it) == packageName }
                } == true
            } == true
            val ownDomainRule = rule.optJSONArray("domain_suffix")?.let { domains ->
                (0 until domains.length()).any { domains.optString(it).equals(DEYTT_DOMAIN, ignoreCase = true) }
            } == true
            if (rule.optString("server") == "local-dns" || ownAppRule || ownDomainRule) bypassRules.put(rule)
        }
        dns.put("rules", bypassRules)
        dns.put("servers", JSONArray()
            .put(JSONObject().put("type", "local").put("tag", "local-dns"))
            .put(JSONObject().put("type", "https").put("tag", "remote-dns")
                .put("server", "1.1.1.1").put("server_port", 443).put("path", "/dns-query")
                .put("detour", OPENFLUX_OUTBOUND)))
        dns.put("final", "remote-dns")
        root.getJSONArray("outbounds").getJSONObject(0).put("domain_resolver", "local-dns")
        root.getJSONArray("outbounds").getJSONObject(1).put("network", "tcp")
        return root.toString()
    }

    private fun forLocalProxy(
        config: String,
        port: Int,
        username: String,
        password: String,
        outbound: String,
        customDomains: Collection<String> = emptyList(),
        customPackages: Collection<String> = emptyList(),
        mode: String,
        geoRuleSets: LocalGeoRuleSets? = null,
        ownPackage: String? = BuildConfig.APPLICATION_ID,
    ): String {
        require(port in 1..65535 && username.isNotBlank() && password.isNotBlank())
        val root = JSONObject(apply(config, customDomains, customPackages, mode, outbound, geoRuleSets, ownPackage))
        val routeRules = root.getJSONObject("route").getJSONArray("rules")
        val googleOutbounds = if ((0 until routeRules.length()).any {
                routeRules.optJSONObject(it)?.optString("outbound") == GOOGLE_OUTBOUND
            } && hasGermanyRoute(root)) germanyRouteOutbounds(root) else emptyList()
        val outbounds = JSONArray()
            .put(JSONObject().put("type", "direct").put("tag", "direct"))
            .put(JSONObject().put("type", "socks").put("tag", outbound)
                .put("server", "127.0.0.1").put("server_port", port).put("version", "5")
                .put("username", username).put("password", password))
        googleOutbounds.forEach(outbounds::put)
        root.put("outbounds", outbounds)
        root.remove("endpoints")
        val route = root.getJSONObject("route")
        val original = route.getJSONArray("rules")
        val rules = JSONArray()
        for (i in 0 until original.length()) {
            val rule = original.getJSONObject(i)
            if (rule.optString("action") in listOf("sniff", "hijack-dns") ||
                rule.optString("outbound") in listOf("direct", outbound, GOOGLE_OUTBOUND)) rules.put(rule)
        }
        route.put("rules", rules).put("final", if (mode == UserSplitTunnelStore.MODE_VPN_ONLY) "direct" else outbound)
        val servers = root.getJSONObject("dns").getJSONArray("servers")
        for (i in 0 until servers.length()) {
            val server = servers.getJSONObject(i)
            if (server.optString("tag") != "local-dns") server.put("detour", outbound)
        }
        return root.toString()
    }

    private fun ensureLocalGeoRuleSets(route: JSONObject, geoRuleSets: LocalGeoRuleSets) {
        val ruleSets = route.optJSONArray("rule_set") ?: JSONArray().also { route.put("rule_set", it) }
        val localEntries = listOf("geosite-ru" to geoRuleSets.geositePath, "geoip-ru" to geoRuleSets.geoipPath)
        val localTags = localEntries.map { it.first }.toSet()
        val updated = JSONArray()
        for (i in 0 until ruleSets.length()) {
            val existing = ruleSets.optJSONObject(i)
            if (existing != null && existing.optString("tag") in localTags) continue
            updated.put(ruleSets.get(i))
        }
        localEntries.forEach { (tag, path) ->
            updated.put(
                JSONObject()
                    .put("tag", tag)
                    .put("type", "local")
                    .put("format", "binary")
                    .put("path", path),
            )
        }
        route.put("rule_set", updated)
    }

    private fun isDeyttDomain(value: String): Boolean {
        val domain = value.trim().lowercase(java.util.Locale.ROOT).removePrefix(".")
        return domain == DEYTT_DOMAIN || domain.endsWith(".$DEYTT_DOMAIN")
    }

    private fun isRussianRoute(tag: String): Boolean =
        tag.equals("route:RU", ignoreCase = true) || tag.startsWith("route:RU:", ignoreCase = true)

    private fun isBypassRoute(tag: String): Boolean =
        tag == CdnLteProfile.ROUTE_TAG || tag == OPENFLUX_OUTBOUND || tag == L3AP_OUTBOUND

    private fun hasGermanyRoute(root: JSONObject): Boolean {
        val source = root.optJSONArray("outbounds") ?: return false
        val group = (0 until source.length()).mapNotNull(source::optJSONObject)
            .singleOrNull { it.optString("tag") == GOOGLE_OUTBOUND } ?: return false
        if (group.optString("type") != "selector") return false
        val members = group.optJSONArray("outbounds") ?: return false
        if (members.length() == 0) return false
        val tags = (0 until members.length()).map { members.getString(it) }
        if (tags.distinct().size != tags.size) return false
        val required = tags.toSet() + GOOGLE_OUTBOUND
        val retained = (0 until source.length()).mapNotNull(source::optJSONObject)
            .filter { it.optString("tag") in required }
        return retained.size == required.size
    }

    private fun germanyRouteOutbounds(root: JSONObject): List<JSONObject> {
        val source = root.optJSONArray("outbounds")
            ?: throw IllegalArgumentException("Подписка не содержит немецкий маршрут для Google")
        val group = (0 until source.length()).mapNotNull(source::optJSONObject)
            .singleOrNull { it.optString("tag") == GOOGLE_OUTBOUND }
        require(group?.optString("type") == "selector") {
            "Подписка не содержит немецкий маршрут для Google"
        }
        val members = group!!.optJSONArray("outbounds")
        require(members != null && members.length() > 0) {
            "Подписка не содержит транспортов немецкого маршрута для Google"
        }
        val tags = (0 until members!!.length()).map { members.getString(it) }
        require(tags.distinct().size == tags.size) { "Немецкий маршрут Google содержит повторяющиеся транспорты" }
        val required = tags.toSet() + GOOGLE_OUTBOUND
        val retained = (0 until source.length()).mapNotNull(source::optJSONObject)
            .filter { it.optString("tag") in required }
        require(retained.size == required.size) { "Немецкий маршрут Google ссылается на отсутствующий транспорт" }
        return retained
    }
}
