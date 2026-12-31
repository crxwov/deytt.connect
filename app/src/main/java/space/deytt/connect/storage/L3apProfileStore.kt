package space.deytt.connect.storage

import android.content.Context
import org.json.JSONException
import org.json.JSONObject
import space.deytt.connect.AtomicSubscriptionFile
import space.deytt.connect.LocalSecretCipher
import java.io.File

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
