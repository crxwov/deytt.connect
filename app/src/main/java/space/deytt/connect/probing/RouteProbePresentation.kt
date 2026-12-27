package space.deytt.connect

import java.io.EOFException
import java.io.IOException
import java.net.SocketException
import java.net.SocketTimeoutException
import java.net.UnknownHostException
import java.util.Locale

internal data class HomeRouteMetricKey(
    val routeId: String,
    val sessionToken: String?,
    val configTag: String,
    val activeAutoRouteKey: String?,
    val activeAutoOutboundTag: String?,
    val connectionGeneration: Long,
    val configurationFingerprint: String = "",
    val uplinkGeneration: Long = 0L,
)

internal object HomeMetricPresentation {
    private const val AMBER_LATENCY_THRESHOLD_MS = 350L

    fun latencyColor(milliseconds: Long): Int = when {
        milliseconds >= 1_000L -> DeyttUi.CORAL
        milliseconds >= AMBER_LATENCY_THRESHOLD_MS -> DeyttUi.AMBER
        else -> DeyttUi.MINT
    }

    // A cold or congested tunnel can give one slow pair that would otherwise last the entire session.
    fun shouldConfirmSlowPair(latencyMs: Long?, bytesPerSecond: Long?, elapsedMs: Long, alreadyChecked: Boolean): Boolean =
        !alreadyChecked && elapsedMs >= 5_000L && latencyMs != null && latencyMs >= AMBER_LATENCY_THRESHOLD_MS &&
            bytesPerSecond != null && bytesPerSecond in 1L..250_000L

    fun retryDelayMillis(failures: Int): Long = when {
        failures <= 1 -> 5_000L
        failures == 2 -> 15_000L
        else -> 60_000L
    }

    fun shouldRefresh(hasFreshValue: Boolean, inFlight: Boolean, force: Boolean,
        attemptedAt: Long, now: Long, retryMillis: Long): Boolean =
        !inFlight && (force || !hasFreshValue && (attemptedAt == 0L || now - attemptedAt >= retryMillis))

    fun speedNeedsLogin(connected: Boolean, key: HomeRouteMetricKey?): Boolean =
        connected && key != null && key.sessionToken.isNullOrBlank()

    fun bypassLabel(english: Boolean): String = if (english) "vpn bypassed" else "в обход vpn"

    fun markStale(value: String, stale: Boolean, english: Boolean): String =
        if (stale) "$value · ${if (english) "stale" else "устар."}" else value

    fun latencyLabel(milliseconds: Long?, bypassed: Boolean, failed: Boolean, english: Boolean): String = when {
        bypassed -> bypassLabel(english)
        milliseconds != null -> if (english) "$milliseconds\u00A0ms" else "$milliseconds\u00A0мс"
        failed -> if (english) "no response" else "нет ответа"
        else -> "—"
    }

    fun speedLabel(bytesPerSecond: Long?, bypassed: Boolean, needsLogin: Boolean, failed: Boolean, english: Boolean): String = when {
        bypassed -> bypassLabel(english)
        needsLogin -> if (english) "sign in" else "войдите"
        bytesPerSecond != null -> {
            val bitsPerSecond = bytesPerSecond.coerceAtLeast(0L) * 8.0
            if (bitsPerSecond >= 1_000_000.0) {
                String.format(Locale.US, if (english) "%.1f\u00A0Mbps" else "%.1f\u00A0Мбит/с", bitsPerSecond / 1_000_000.0)
            } else {
                String.format(Locale.US, if (english) "%.0f\u00A0Kbps" else "%.0f\u00A0Кбит/с", bitsPerSecond / 1_000.0)
            }
        }
        failed -> if (english) "unavailable" else "недоступна"
        else -> "—"
    }

    fun ownsRequest(requestGeneration: Int, currentGeneration: Int): Boolean = requestGeneration == currentGeneration

    fun isCurrent(connected: Boolean, currentKey: HomeRouteMetricKey?, sampleKey: HomeRouteMetricKey?): Boolean =
        connected && currentKey != null && currentKey == sampleKey

    fun <T> value(
        connected: Boolean,
        currentKey: HomeRouteMetricKey?,
        sampleKey: HomeRouteMetricKey?,
        value: T?,
    ): T? = value.takeIf { isCurrent(connected, currentKey, sampleKey) }
}

internal object RouteProbePresentation {
    fun speedProgress(latency: String?, english: Boolean, bytesPerSecond: Long? = null): String {
        val measuredResponse = latency?.takeIf(String::isNotBlank)?.let {
            if (english) "Response: $it" else "Отклик: $it"
        } ?: if (english) "Response: —" else "Отклик: —"
        val separator = " · "
        val liveRate = bytesPerSecond?.takeIf { it > 0L }?.let { formatSpeed(it, english) }
        return when {
            english && liveRate != null -> measuredResponse + separator + "Speed: ↓ $liveRate"
            english -> measuredResponse + separator + "Speed: —"
            liveRate != null -> measuredResponse + separator + "Скорость: ↓ $liveRate"
            else -> measuredResponse + separator + "Скорость: —"
        }
    }

    fun failure(error: Throwable, english: Boolean): String {
        val causes = generateSequence(error) { it.cause }.toList()
        val messages = causes.mapNotNull { it.message }
        return failureMessage(messages.joinToString(" "), english, causes)
    }

    fun failureMessage(message: String, english: Boolean): String = failureMessage(message, english, emptyList())

    fun shouldRetryHomeDownload(error: Throwable): Boolean {
        val causes = generateSequence(error) { it.cause }.toList()
        val status = causes.firstNotNullOfOrNull {
            HTTP_STATUS.find(it.message.orEmpty())?.groupValues?.getOrNull(1)?.toIntOrNull()
        }
        return if (status != null) status == 408 || status in 500..599
        else causes.any {
            it is SocketException || it is SocketTimeoutException || it is UnknownHostException || it is EOFException
        }
    }

    private fun failureMessage(message: String, english: Boolean, causes: List<Throwable>): String {
        val status = HTTP_STATUS.find(message)?.groupValues?.getOrNull(1)?.toIntOrNull()
        return when {
            status == 401 || message.contains("отклонил вход", ignoreCase = true) ->
                if (english) "Reconnect your Telegram account to measure speed" else "Обновите вход через Telegram для замера скорости"
            status == 403 || message.contains("запретил замер", ignoreCase = true) ->
                if (english) "Speed test access was denied" else "Сервер не разрешил замер скорости"
            (status != null && status >= 500) || message.contains("временно недоступен", ignoreCase = true) ->
                if (english) "Speed server is temporarily unavailable" else "Сервер скорости временно недоступен"
            causes.any { it is SocketTimeoutException } || message.contains("тайм-аут", ignoreCase = true) ||
                message.contains("timed out", ignoreCase = true) ->
                if (english) "server timed out" else "сервер не ответил вовремя"
            causes.any { it is UnknownHostException } || message.contains("unknownhost", ignoreCase = true) ->
                if (english) "server address could not be resolved" else "не удалось найти сервер"
            causes.any { it is IOException } || message.contains("http", ignoreCase = true) ->
                if (english) "no response from server" else "нет ответа от сервера"
            message.contains("не ответил", ignoreCase = true) ||
                message.contains("did not respond", ignoreCase = true) ->
                if (english) "route did not respond" else "маршрут не ответил"
            message.contains("не удалось запустить", ignoreCase = true) ||
                message.contains("сбой запуска", ignoreCase = true) ->
                if (english) "failed to start probe" else "сбой запуска проверки"
            else -> if (english) "speed unavailable" else "скорость недоступна"
        }
    }

    fun formatSpeed(bytesPerSecond: Long, english: Boolean): String {
        val bitsPerSecond = bytesPerSecond.coerceAtLeast(0L) * 8.0
        return if (bitsPerSecond >= 1_000_000.0) {
            String.format(Locale.US, if (english) "%.1f\u00A0Mbps" else "%.1f\u00A0Мбит/с", bitsPerSecond / 1_000_000.0)
        } else {
            String.format(Locale.US, if (english) "%.0f\u00A0Kbps" else "%.0f\u00A0Кбит/с", bitsPerSecond / 1_000.0)
        }
    }

    private val HTTP_STATUS = Regex("HTTP\\s+(\\d{3})", RegexOption.IGNORE_CASE)
}
