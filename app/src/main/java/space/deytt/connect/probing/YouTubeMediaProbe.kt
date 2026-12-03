package space.deytt.connect

import android.os.SystemClock
import java.io.ByteArrayOutputStream
import java.io.InputStream
import java.net.Proxy
import java.net.URI
import java.net.URL
import java.util.concurrent.ScheduledExecutorService
import java.util.concurrent.TimeUnit
import javax.net.ssl.HttpsURLConnection
import org.json.JSONException
import org.json.JSONObject

internal object YouTubeMediaProbe {
    private const val PLAYER_LIMIT = 256 * 1024
    internal const val MEDIA_BYTES = 192 * 1024
    private const val TIMEOUT_MS = 6_000L
    private const val REDIRECT_LIMIT = 3
    private val playerEndpoint = URL("https://www.youtube.com/youtubei/v1/player?prettyPrint=false")
    // The public Android VR player returns direct media URLs for this unauthenticated sample.
    private const val USER_AGENT = "com.google.android.apps.youtube.vr.oculus/1.65.10 (Linux; U; Android 12L; eureka-user Build/SQ3A.220605.009.A1) gzip"
    private val playerRequest = """
        {"context":{"client":{"clientName":"ANDROID_VR","clientVersion":"1.65.10","deviceMake":"Oculus",
        "deviceModel":"Quest 3","androidSdkVersion":32,"osName":"Android","osVersion":"12L","hl":"en"}},"videoId":"dQw4w9WgXcQ"}
    """.trimIndent().toByteArray(Charsets.UTF_8)

    fun check(
        proxy: Proxy,
        deadlines: ScheduledExecutorService,
        track: (HttpsURLConnection, Boolean) -> Unit,
    ): LocalResourceResult {
        val started = SystemClock.elapsedRealtime()
        val deadline = started + TIMEOUT_MS
        val name = LocalStrategyProbe.YOUTUBE_VIDEO

        fun <T> request(url: URL, read: (HttpsURLConnection) -> T): T {
            val remaining = (deadline - SystemClock.elapsedRealtime()).coerceAtLeast(1)
            val connection = url.openConnection(proxy) as HttpsURLConnection
            track(connection, true)
            val timeout = deadlines.schedule({ connection.disconnect() }, remaining, TimeUnit.MILLISECONDS)
            try {
                connection.connectTimeout = minOf(2_000, remaining.toInt())
                connection.readTimeout = remaining.toInt()
                connection.instanceFollowRedirects = false
                connection.useCaches = false
                connection.setRequestProperty("User-Agent", USER_AGENT)
                return read(connection)
            } finally {
                timeout.cancel(false)
                connection.disconnect()
                track(connection, false)
            }
        }

        try {
            val media = request(playerEndpoint) { connection ->
                connection.requestMethod = "POST"
                connection.doOutput = true
                connection.setRequestProperty("Content-Type", "application/json")
                connection.setFixedLengthStreamingMode(playerRequest.size)
                connection.outputStream.use { it.write(playerRequest) }
                if (connection.responseCode != 200) null
                else connection.inputStream.use { input -> mediaUrl(input.readPrefix(PLAYER_LIMIT).toString(Charsets.UTF_8)) }
            } ?: return LocalResourceResult(name, false, null, "unverified", http = "unverified")
            var url = media
            repeat(REDIRECT_LIMIT + 1) {
                var redirect: URL? = null
                val result = request(url) { connection ->
                    connection.setRequestProperty("Range", "bytes=0-${MEDIA_BYTES - 1}")
                    val status = connection.responseCode
                    if (status in setOf(301, 302, 303, 307, 308)) {
                        redirect = connection.getHeaderField("Location")?.let { location ->
                            runCatching { mediaEndpoint(url.toURI().resolve(location)) }.getOrNull()
                        }
                    }
                    val dataResponse = status == 200 || status == 206
                    val available = dataResponse && connection.contentType.orEmpty().startsWith("video/", ignoreCase = true) &&
                        connection.inputStream.use { isVideoChunk(it.readPrefix(MEDIA_BYTES)) }
                    val error = if (available) null else if (dataResponse) "incomplete" else "http $status"
                    LocalResourceResult(name, available, if (available) SystemClock.elapsedRealtime() - started else null,
                        error, status, error ?: "ok")
                }
                url = redirect ?: return result
            }
            return LocalResourceResult(name, false, null, "redirect", http = "redirect")
        } catch (_: java.io.IOException) {
            val error = if (SystemClock.elapsedRealtime() >= deadline) "timeout" else "network"
            return LocalResourceResult(name, false, null, error, http = error)
        }
    }

    internal fun mediaUrl(response: String): URL? {
        val player = try { JSONObject(response) } catch (_: JSONException) { return null }
        val streaming = player.optJSONObject("streamingData") ?: return null
        var best: URL? = null
        var bitrate = Long.MAX_VALUE
        for (key in listOf("adaptiveFormats", "formats")) {
            val formats = streaming.optJSONArray(key) ?: continue
            for (index in 0 until formats.length()) {
                val format = formats.optJSONObject(index) ?: continue
                if (!format.optString("mimeType").startsWith("video/mp4")) continue
                if (format.optLong("contentLength", MEDIA_BYTES.toLong()) < MEDIA_BYTES) continue
                val rate = format.optLong("bitrate", Long.MAX_VALUE - 1)
                if (rate >= bitrate) continue
                val candidate = runCatching { mediaEndpoint(URI(format.optString("url"))) }.getOrNull() ?: continue
                best = candidate
                bitrate = rate
            }
        }
        return best
    }

    private fun mediaEndpoint(uri: URI): URL? =
        uri.takeIf {
            it.scheme == "https" && it.host.orEmpty().endsWith(".googlevideo.com", ignoreCase = true) &&
                (it.port == -1 || it.port == 443) && it.rawUserInfo == null && it.path == "/videoplayback"
        }?.toURL()

    internal fun isVideoChunk(bytes: ByteArray): Boolean {
        if (bytes.size < MEDIA_BYTES) return false
        val mp4 = bytes.copyOfRange(4, 8).contentEquals("ftyp".toByteArray(Charsets.US_ASCII))
        val webm = bytes.copyOfRange(0, 4).contentEquals(byteArrayOf(0x1a, 0x45, 0xdf.toByte(), 0xa3.toByte()))
        return mp4 || webm
    }

    private fun InputStream.readPrefix(limit: Int): ByteArray {
        val result = ByteArrayOutputStream()
        val buffer = ByteArray(8192)
        while (result.size() < limit) {
            val count = read(buffer, 0, minOf(buffer.size, limit - result.size()))
            if (count < 0) break
            result.write(buffer, 0, count)
        }
        return result.toByteArray()
    }
}
