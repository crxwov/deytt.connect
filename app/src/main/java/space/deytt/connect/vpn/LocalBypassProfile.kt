package space.deytt.connect

import org.json.JSONArray
import org.json.JSONObject

object LocalBypassProfile {
    const val ROUTE_ID = "local:zapret"
    const val DEFAULT_STRATEGY = "split"
    private val youtubeDomains = listOf("youtube.com", "googlevideo.com", "ytimg.com", "youtu.be", "ggpht.com",
        "youtubei.googleapis.com", "youtube.googleapis.com", "youtubeembeddedplayer.googleapis.com", "youtube-nocookie.com")
    private val youtubeHosts = listOf("--hosts", youtubeDomains.joinToString(" ", prefix = ":"))
    private val youtubeOobRecord = listOf("-o1", "-r-5+se")
    fun hasActiveSubscription(hasProfile: Boolean, expiresAtSeconds: Long?, nowSeconds: Long, accountActive: Boolean? = null): Boolean =
        hasProfile && (accountActive ?: (expiresAtSeconds != null && expiresAtSeconds > nowSeconds))
    val strategies = linkedMapOf(
        "youtube-oob-record" to listOf("-s1"),
        "youtube-disoob" to listOf("-s1"),
        "youtube-tls-record" to listOf("-s1"),
        "youtube-sni-split" to listOf("-s1"),
        "split" to listOf("--split", "1"),
        "disorder" to listOf("--disorder", "1"),
        "disorder-tls" to listOf("--disorder", "1", "--tlsrec", "1+s"),
        "oob" to listOf("--oob", "1"),
        "fake" to listOf("--fake", "1", "--ttl", "8"),
        // SNI-relative positions from the pinned ByeDPI/ByeByeDPI references.
        "sni-split" to listOf("--split", "1+s", "--disorder", "3+s"),
        "sni-disorder" to listOf("--disorder", "1+s", "--split", "50+s"),
        "tls-record" to listOf("--tlsrec", "3+s"),
        "adaptive" to listOf("-o1", "-a1", "-At,r,s,c", "-s1", "-s5+s", "-s10+s", "-s15+s", "-s20+s", "-r1+s", "-a1"),
    ).mapValues { (strategy, otherHosts) ->
        // Android community presets from ByeDPIAndroid #437, scoped to YouTube.
        val youtube = when (strategy) {
            "youtube-tls-record" -> listOf("-s1", "-r0+sm")
            "youtube-disoob" -> listOf("-q1+s", "-o5+s", "-s25+s")
            "youtube-sni-split" -> listOf("-s1", "-s1+s", "-r0+sm")
            else -> youtubeOobRecord
        }
        youtubeHosts + youtube + "--auto=none" + otherHosts
    }

    fun build(port: Int): String {
        require(port in 1..65535)
        // AndroidNetworkBridge resolves on the current physical Network after handover.
        val servers = JSONArray().put(JSONObject().put("type", "local").put("tag", "physical"))
        return JSONObject().put("log", JSONObject().put("level", "warn"))
            .put("dns", JSONObject().put("servers", servers).put("final", "physical")
                .put("strategy", "ipv4_only").put("reverse_mapping", true))
            .put("inbounds", JSONArray().put(JSONObject().put("type", "tun").put("tag", "local-tun")
                .put("address", JSONArray(listOf("172.19.0.1/30", "fdfe:dcba:9876::1/126")))
                .put("auto_route", true).put("stack", "mixed").put("mtu", 1500)))
            .put("outbounds", JSONArray()
                .put(JSONObject().put("type", "socks").put("tag", "local-byedpi")
                    .put("server", "127.0.0.1").put("server_port", port).put("version", "5")))
            .put("route", JSONObject().put("auto_detect_interface", true)
                .put("default_domain_resolver", "physical")
                .put("rules", JSONArray().put(JSONObject().put("action", "sniff"))
                    .put(JSONObject().put("protocol", "dns").put("action", "hijack-dns"))
                    // YouTube clients can retry over TCP and use the selected TLS strategy.
                    .put(JSONObject().put("network", "udp").put("port", 443)
                        .put("domain_suffix", JSONArray(youtubeDomains)).put("action", "reject").put("no_drop", true)))
                .put("final", "local-byedpi")).toString()
    }
}
