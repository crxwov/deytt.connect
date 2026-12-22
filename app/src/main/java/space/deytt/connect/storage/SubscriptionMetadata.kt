package space.deytt.connect

import android.content.Context
import androidx.core.content.edit

data class SubscriptionMetadata(
    val title: String = "deytt",
    val uploadBytes: Long = 0,
    val downloadBytes: Long = 0,
    val totalBytes: Long = 0,
    val expiresAtSeconds: Long? = null,
    val lteUsedBytes: Long? = null,
    val lteLimitBytes: Long? = null,
) {
    val usedBytes: Long get() {
        val upload = uploadBytes.coerceAtLeast(0)
        val download = downloadBytes.coerceAtLeast(0)
        return if (upload > Long.MAX_VALUE - download) Long.MAX_VALUE else upload + download
    }

    companion object {
        private val LTE_ANNOUNCE_REGEX = Regex(
            """белые списки\s+LTE:\s*([0-9]+(?:\.[0-9]+)?)\s*/\s*([0-9]+(?:\.[0-9]+)?)\s*ГБ""",
            RegexOption.IGNORE_CASE,
        )

        fun parse(title: String?, userInfo: String?, announce: String? = null): SubscriptionMetadata {
            val fields = userInfo.orEmpty().split(';').mapNotNull { part ->
                val pair = part.trim().split('=', limit = 2)
                if (pair.size == 2) pair[0].trim().lowercase() to pair[1].trim() else null
            }.toMap()
            val (lteUsed, lteLimit) = parseLteAnnounce(announce)
            return SubscriptionMetadata(
                title = title?.trim()?.takeIf(String::isNotBlank) ?: "deytt",
                uploadBytes = fields["upload"]?.toLongOrNull()?.coerceAtLeast(0) ?: 0,
                downloadBytes = fields["download"]?.toLongOrNull()?.coerceAtLeast(0) ?: 0,
                totalBytes = fields["total"]?.toLongOrNull()?.coerceAtLeast(0) ?: 0,
                expiresAtSeconds = fields["expire"]?.toLongOrNull()?.takeIf { it > 0 },
                lteUsedBytes = lteUsed,
                lteLimitBytes = lteLimit,
            )
        }

        private fun parseLteAnnounce(announce: String?): Pair<Long?, Long?> {
            val raw = announce?.trim()?.takeIf(String::isNotEmpty) ?: return null to null
            val text = if (raw.startsWith("base64:", ignoreCase = true)) {
                val payload = raw.substringAfter(':').trim()
                runCatching { String(LocalBase64.decode(payload), Charsets.UTF_8) }.getOrNull() ?: return null to null
            } else {
                raw
            }
            val match = LTE_ANNOUNCE_REGEX.find(text) ?: return null to null
            val usedGb = match.groupValues[1].toDoubleOrNull() ?: return null to null
            val limitGb = match.groupValues[2].toDoubleOrNull() ?: return null to null
            if (limitGb <= 0.0) return null to null
            val usedBytes = Math.round(usedGb.coerceAtLeast(0.0) * 1_000_000_000.0)
            val limitBytes = Math.round(limitGb * 1_000_000_000.0)
            return usedBytes to limitBytes
        }
    }
}

class SubscriptionMetadataStore(context: Context) {
    private val preferences = context.getSharedPreferences("subscription_metadata", Context.MODE_PRIVATE)

    fun save(metadata: SubscriptionMetadata) {
        preferences.edit {
            putString("title", metadata.title)
            putLong("upload", metadata.uploadBytes)
            putLong("download", metadata.downloadBytes)
            putLong("total", metadata.totalBytes)
            metadata.expiresAtSeconds?.let { putLong("expire", it) } ?: remove("expire")
            metadata.lteUsedBytes?.let { putLong("lte_used_bytes", it) } ?: remove("lte_used_bytes")
            metadata.lteLimitBytes?.let { putLong("lte_limit_bytes", it) } ?: remove("lte_limit_bytes")
        }
    }

    fun read(): SubscriptionMetadata {
        // Preferences are optional display data; old or damaged field types must not break setup.
        val values = runCatching { preferences.all }.getOrDefault(emptyMap<String, Any>())
        return SubscriptionMetadata(
            title = (values["title"] as? String)?.takeIf(String::isNotBlank) ?: "deytt",
            uploadBytes = (values["upload"] as? Long)?.coerceAtLeast(0) ?: 0,
            downloadBytes = (values["download"] as? Long)?.coerceAtLeast(0) ?: 0,
            totalBytes = (values["total"] as? Long)?.coerceAtLeast(0) ?: 0,
            expiresAtSeconds = (values["expire"] as? Long)?.takeIf { it > 0 },
            lteUsedBytes = (values["lte_used_bytes"] as? Long)?.coerceAtLeast(0),
            lteLimitBytes = (values["lte_limit_bytes"] as? Long)?.takeIf { it > 0 },
        )
    }

    fun clear() {
        preferences.edit { clear() }
    }
}
