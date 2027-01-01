package space.deytt.connect.storage

import android.content.Context
import org.json.JSONException
import org.json.JSONObject
import space.deytt.connect.AtomicSubscriptionFile
import space.deytt.connect.LocalSecretCipher
import java.io.File
import java.net.InetAddress
import java.net.UnknownHostException

/** Stores validated l3ap/2 profile JSON encrypted at rest for the embedded :l3ap-tunnel backend. */
object L3apProfileStore {
    private const val FILE_NAME = "l3ap-profile.json"
    private const val MAX_PAYLOAD_BYTES = 64 * 1024

    private fun storeFile(context: Context): File = File(File(context.filesDir, "subscription"), FILE_NAME)

    fun save(context: Context, profileJson: String) = synchronized(AtomicSubscriptionFile.lock) {
        validate(profileJson)
        val file = storeFile(context)
        file.parentFile?.mkdirs()
        AtomicSubscriptionFile.writeEncrypted(file, profileJson)
    }

    fun load(context: Context): String? = synchronized(AtomicSubscriptionFile.lock) {
        val file = storeFile(context)
        runCatching {
            file.parentFile?.let { AtomicSubscriptionFile.recover(it) }
            val raw = file.takeIf { it.isFile && it.length() in 1..(MAX_PAYLOAD_BYTES * 2L) }
                ?.readText(Charsets.UTF_8) ?: return@runCatching null
            require(raw.startsWith(LocalSecretCipher.PREFIX)) { "Encrypted profile required" }
            val plain = LocalSecretCipher.decryptOrPlaintext(raw)
            validate(plain)
            plain
        }.getOrNull()
    }

    fun clear(context: Context) = synchronized(AtomicSubscriptionFile.lock) {
        val file = storeFile(context)
        if (file.exists()) {
            file.delete()
        }
    }

    fun validate(profileJson: String) {
        require(profileJson.toByteArray(Charsets.UTF_8).size <= MAX_PAYLOAD_BYTES) {
            "l3ap profile exceeds maximum size"
        }
        val obj = try {
            JSONObject(profileJson)
        } catch (err: JSONException) {
            throw IllegalArgumentException("Malformed l3ap profile JSON", err)
        }
        val serverAddr = obj.opt("server_addr") as? String
        require(!serverAddr.isNullOrBlank()) { "server_addr must be a non-empty string" }
        val psk = obj.opt("psk_hex") as? String
        require(psk != null && psk.length == 64 && psk.all { it.isDigit() || it in 'a'..'f' || it in 'A'..'F' }) {
            "psk_hex must be 64 hex chars"
        }
        require(!obj.optBoolean("insecure_tls", false)) {
            "insecure_tls must be false in stored profiles"
        }
        for (forbidden in listOf("socks_addr", "username", "password")) {
            require(!obj.has(forbidden)) { "$forbidden must not be stored in profile JSON" }
        }
    }

    /** Pre-resolves domain endpoints to numeric IPs while preserving TLS SNI / Host fields. */
    fun resolveEndpoints(profileJson: String, resolve: (String) -> InetAddress): String {
        val obj = JSONObject(profileJson)
        val pairs = listOf(
            "server_addr" to "server_name",
            "cascade_addr" to "cascade_sni",
            "whitelist_addr" to "whitelist_sni",
        )
        for ((addrKey, sniKey) in pairs) {
            val rawAddr = obj.optString(addrKey).trim()
            if (rawAddr.isEmpty()) continue
            val (host, port) = splitHostPort(rawAddr) ?: continue
            if (host.isEmpty() || isIpLiteral(host)) continue
            if (obj.optString(sniKey).trim().isEmpty()) {
                obj.put(sniKey, host)
            }
            val ip = resolve(host).hostAddress ?: throw UnknownHostException(host)
            val resolvedAddr = if (ip.contains(':')) "[$ip]:$port" else "$ip:$port"
            obj.put(addrKey, resolvedAddr)
        }
        return obj.toString()
    }

    private fun splitHostPort(addr: String): Pair<String, String>? {
        if (addr.startsWith('[')) {
            val close = addr.indexOf(']')
            if (close < 0 || close + 1 >= addr.length || addr[close + 1] != ':') return null
            val port = addr.substring(close + 2)
            if (port.isEmpty()) return null
            return addr.substring(1, close) to port
        }
        val colon = addr.lastIndexOf(':')
        if (colon <= 0 || colon + 1 >= addr.length || addr.indexOf(':') != colon) return null
        return addr.substring(0, colon) to addr.substring(colon + 1)
    }

    private fun isIpLiteral(host: String): Boolean {
        if (host.contains(':')) return true
        val parts = host.split('.')
        if (parts.size != 4) return false
        return parts.all { part ->
            part.isNotEmpty() && part.length <= 3 && part.all(Char::isDigit) && part.toInt() in 0..255
        }
    }

    /** Extracts validated `route:<CC>:L3AP` entries from `deytt.l3ap_routes` inside a subscription JSON. */
    fun parseSubscriptionRoutes(subscriptionJson: String): Map<String, String> {
        val result = linkedMapOf<String, String>()
        runCatching {
            val root = JSONObject(subscriptionJson)
            val routes = root.optJSONObject("deytt")?.optJSONObject("l3ap_routes") ?: return result
            val keys = routes.keys()
            while (keys.hasNext()) {
                val tag = keys.next()
                if (!tag.startsWith("route:") || !tag.endsWith(":L3AP")) continue
                val obj = routes.optJSONObject(tag) ?: continue
                val raw = obj.toString()
                if (runCatching { validate(raw) }.isSuccess) {
                    result[tag] = raw
                }
            }
        }
        return result
    }
}
