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

object RouteProbeClient {
    const val ACTION_RESULT = "space.deytt.connect.action.ROUTE_PROBE_RESULT"
    const val EXTRA_REQUEST_ID = "request_id"
    const val EXTRA_ROUTE_TAG = "route_tag"
    const val EXTRA_MILLISECONDS = "milliseconds"
    const val EXTRA_ERROR = "probe_error"
    const val EXTRA_COMPLETE = "complete"
    const val EXTRA_STAGE = "probe_stage"
    const val EXTRA_BYTES_PER_SECOND = "bytes_per_second"
    const val EXTRA_SAMPLE_INDEX = "sample_index"
    const val EXTRA_TOKEN = "session_token"
    const val EXTRA_MEASURE_PING = "measure_ping"
    const val EXTRA_AWG_ROUTE_IDS = "awg_route_ids"
    const val EXTRA_L3AP_ROUTE_TAGS = "l3ap_route_tags"
    const val EXTRA_REQUEST_STARTED_AT = "request_started_at_elapsed_ms"
    const val EXTRA_ELAPSED_MILLIS = "elapsed_millis"
    @Volatile
    private var activeRequestId: String? = null

    private var completionReceiverRegistered = false

    @Synchronized
    private fun ensureCompletionReceiver(context: Context) {
        if (completionReceiverRegistered) return
        val app = context.applicationContext
        val receiver = object : BroadcastReceiver() {
            override fun onReceive(context: Context, intent: Intent) {
                if (intent.getBooleanExtra(EXTRA_COMPLETE, false)) {
                    clear(app, intent.getStringExtra(EXTRA_REQUEST_ID).orEmpty())
                }
            }
        }
        // Cancellation acknowledgements must survive Activity.onStop and recreation.
        // Keep the receiver for the application process lifetime, without retaining an Activity.
        androidx.core.content.ContextCompat.registerReceiver(
            app,
            receiver,
            IntentFilter(ACTION_RESULT),
            androidx.core.content.ContextCompat.RECEIVER_NOT_EXPORTED,
        )
        completionReceiverRegistered = true
    }

    fun start(
        context: Context,
        config: String,
        routeTags: List<String>,
        method: RouteProbeMethod,
        token: String?,
        latencyOnly: Boolean = false,
        measurePing: Boolean = true,
        awgRouteIds: List<String> = emptyList(),
        l3apRouteTags: List<String> = emptyList(),
    ): String {
        require(routeTags.isNotEmpty() || awgRouteIds.isNotEmpty() || l3apRouteTags.isNotEmpty()) { "Не выбраны маршруты для проверки" }
        require(token == null || token.length in 32..256) { "Invalid Telegram session" }
        check(VpnService.prepare(context) == null) { "Нужно системное разрешение VPN для диагностики маршрутов" }
        check(activeRequestId == null) { "Проверка маршрутов уже выполняется" }
        ensureCompletionReceiver(context)
        val requestId = java.util.UUID.randomUUID().toString()
        val intent = Intent(context, RouteProbeVpnService::class.java)
            .setAction(ConnectVpnService.ACTION_ROUTE_PROBE)
            .putExtra(EXTRA_REQUEST_ID, requestId)
            .putExtra("config", config)
            .putStringArrayListExtra("route_tags", ArrayList(routeTags))
            .putStringArrayListExtra(EXTRA_AWG_ROUTE_IDS, ArrayList(awgRouteIds))
            .putStringArrayListExtra(EXTRA_L3AP_ROUTE_TAGS, ArrayList(l3apRouteTags))
            .putExtra("method", method.name)
            .putExtra(EXTRA_TOKEN, if (latencyOnly) "" else token.orEmpty())
            .putExtra(EXTRA_MEASURE_PING, measurePing)
            .putExtra(EXTRA_REQUEST_STARTED_AT, SystemClock.elapsedRealtime())
        activeRequestId = requestId
        try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) context.startForegroundService(intent)
            else context.startService(intent)
        } catch (error: Throwable) {
            activeRequestId = null
            throw error
        }
        return requestId
    }

    fun isRunning(context: Context): Boolean = activeRequestId != null

    fun clear(context: Context, requestId: String) {
        if (activeRequestId == requestId) activeRequestId = null
    }

    fun clearAll() {
        activeRequestId = null
    }

    fun cancel(context: Context, requestId: String? = activeRequestId) {
        if (requestId == null || activeRequestId != requestId) return
        runCatching {
            context.startService(Intent(context, RouteProbeVpnService::class.java)
                .setAction(ConnectVpnService.ACTION_CANCEL_ROUTE_PROBE)
                .putExtra(EXTRA_REQUEST_ID, requestId))
        }.onFailure {
            clear(context, requestId)
        }
    }
}
