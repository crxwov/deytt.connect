package space.deytt.connect

import android.content.BroadcastReceiver
import android.content.IntentFilter
import android.content.Context
import android.content.Intent
import android.net.Network
import android.net.VpnService
import android.os.Build
import android.os.SystemClock
import android.util.Base64
import org.json.JSONArray
import org.json.JSONObject
import java.io.BufferedInputStream
import java.io.InputStream
import java.io.IOException
import java.io.OutputStream
import java.net.InetSocketAddress
import java.net.Proxy
import java.net.ServerSocket
import java.net.Socket
import java.net.SocketTimeoutException
import java.net.URL
import java.util.concurrent.ExecutionException
import java.util.concurrent.FutureTask
import java.util.concurrent.RejectedExecutionException
import java.util.concurrent.SynchronousQueue
import java.util.concurrent.ThreadPoolExecutor
import java.util.concurrent.TimeUnit
import java.util.concurrent.TimeoutException
import java.util.concurrent.atomic.AtomicReference
import javax.net.ssl.HttpsURLConnection
import javax.net.ssl.SSLPeerUnverifiedException
import javax.net.ssl.SSLSocket
import javax.net.ssl.SSLSocketFactory

enum class RouteProbeMethod(val wireValue: String, val title: String) {
    HEAD("HEAD", "HEAD"),
    GET("GET", "GET"),
}

object RouteProbePreferences {
    private const val PREFS = "route_probe"
    private const val METHOD = "method"
    private const val MEASURE_PING = "measure_ping"
    private const val MEASURE_SPEED = "measure_speed"

    fun method(context: Context): RouteProbeMethod = runCatching {
        RouteProbeMethod.valueOf(
            context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).getString(METHOD, "HEAD") ?: "HEAD",
        )
    }.getOrDefault(RouteProbeMethod.HEAD)

    fun saveMethod(context: Context, method: RouteProbeMethod) {
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit()
            .putString(METHOD, method.name)
            .apply()
    }

    fun measurePing(context: Context): Boolean =
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).getBoolean(MEASURE_PING, true)

    fun measureSpeed(context: Context): Boolean =
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).getBoolean(MEASURE_SPEED, true)

    fun hasMeasureChoice(context: Context): Boolean {
        val prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
        return prefs.contains(MEASURE_PING) || prefs.contains(MEASURE_SPEED)
    }

    fun hasMeasureSpeedChoice(context: Context): Boolean = hasMeasureChoice(context)

    fun saveMeasureSpeed(context: Context, enabled: Boolean) {
        saveMeasurementIndicators(context, ping = true, speed = enabled)
    }

    fun saveMeasurementIndicators(context: Context, ping: Boolean, speed: Boolean) {
        val safePing = if (!ping && !speed) true else ping
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit()
            .putBoolean(MEASURE_PING, safePing)
            .putBoolean(MEASURE_SPEED, speed)
            .apply()
    }
}

data class RouteProbeSession(
    val port: Int,
    val username: String,
    val password: String,
    val socks5: Boolean = false,
) {
    fun configuration(config: String, routeTag: String): String =
        RouteProxyProbe.configuration(config, routeTag, port, username, password)
}

internal data class LatencyProbeEndpoint(
    val host: String,
    val path: String,
)

/** Excludes TCP slow-start ramp-up and initial pre-buffered bytes for steady-state speed. */
internal class DownloadThroughputTracker(
    private val startedAtMillis: Long,
    private val warmupMillis: Long = RouteProxyProbe.DOWNLOAD_WARMUP_MILLIS,
    private val minSteadyMillis: Long = RouteProxyProbe.DOWNLOAD_MIN_STEADY_MILLIS,
) {
    private var warmupEndedAt: Long? = null
    private var warmupBytes: Long = 0L

    fun record(totalBytes: Long, nowMillis: Long) {
        if (warmupEndedAt == null && nowMillis - startedAtMillis >= warmupMillis) {
            warmupEndedAt = nowMillis
            warmupBytes = totalBytes
        }
    }

    fun bytesPerSecond(totalBytes: Long, nowMillis: Long): Long {
        if (totalBytes <= 0L) return 0L
        val steadyStart = warmupEndedAt
        if (steadyStart != null) {
            val steadyElapsed = nowMillis - steadyStart
            val steadyBytes = totalBytes - warmupBytes
            if (steadyElapsed >= minSteadyMillis) {
                return steadyBytes.coerceAtLeast(0L) * 1_000L / steadyElapsed
            }
        }
        val totalElapsed = (nowMillis - startedAtMillis).coerceAtLeast(1L)
        return totalBytes * 1_000L / totalElapsed
    }
}

