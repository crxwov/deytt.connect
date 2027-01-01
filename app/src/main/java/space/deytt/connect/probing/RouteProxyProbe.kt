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
import java.util.concurrent.Executors
import java.util.concurrent.FutureTask
import java.util.concurrent.RejectedExecutionException
import java.util.concurrent.SynchronousQueue
import java.util.concurrent.ThreadPoolExecutor
import java.util.concurrent.TimeUnit
import java.util.concurrent.TimeoutException
import java.util.concurrent.atomic.AtomicLong
import java.util.concurrent.atomic.AtomicReference
import javax.net.ssl.HttpsURLConnection
import javax.net.ssl.SSLPeerUnverifiedException
import javax.net.ssl.SSLSocket
import javax.net.ssl.SSLSocketFactory

/** Runs a bounded GET/HEAD check through a loopback-only proxy (sing-box HTTP or AWG SOCKS5). */
object RouteProxyProbe {
    const val TIMEOUT_MILLIS = 4_500
    const val QUICK_DOWNLOAD_MILLIS = 1_500
    const val HOME_DOWNLOAD_MILLIS = 2_200
    const val LATENCY_SAMPLE_COUNT = 2
    const val HOME_LATENCY_SAMPLE_COUNT = 3
    internal const val DOWNLOAD_WARMUP_MILLIS = 350L
    internal const val DOWNLOAD_MIN_STEADY_MILLIS = 200L
    private const val DOWNLOAD_PROGRESS_INTERVAL_MILLIS = 250L
    private const val DOWNLOAD_BUFFER_BYTES = 64 * 1024
    internal const val DOWNLOAD_SOCKET_RCVBUF_BYTES = 256 * 1024
    private const val SO_TIMEOUT_UPDATE_INTERVAL_MILLIS = 150L
    internal const val MAX_DOWNLOAD_BYTES = 32L * 1024 * 1024
    internal const val DOWNLOAD_CONNECT_TIMEOUT_MILLIS = 2_500
    internal const val SYSTEM_DOWNLOAD_CLEANUP_MILLIS = 1_000L
    private const val SYSTEM_DOWNLOAD_STREAMS = 3
    internal val systemVpnProbeExecutor = ThreadPoolExecutor(
        0,
        4,
        30L,
        TimeUnit.SECONDS,
        SynchronousQueue(),
        { task -> Thread(task, "deytt-route-probe").apply { isDaemon = true } },
        ThreadPoolExecutor.AbortPolicy(),
    )
    internal const val PROBE_INBOUND = "deytt-route-probe"
    // Neither host is bypassed by SplitTunnelProfile direct rules (cp.cloudflare.com)
    // or pinned to route:DE (googleDomains), so probes always traverse the selected tunnel.
    internal val LATENCY_ENDPOINTS = listOf(
        LatencyProbeEndpoint("1.1.1.1", "/cdn-cgi/trace"),
        LatencyProbeEndpoint("deytt.space", "/generate_204"),
    )
    internal const val PROBE_PORT = 443
    internal const val HTTP_OK = 200
    private const val HTTP_NO_CONTENT = 204
    private const val PRIMARY_DOWNLOAD_HOST = "speed.cloudflare.com"
    private const val PRIMARY_DOWNLOAD_PATH = "/__down?bytes=33554432"
    internal const val PRIMARY_DOWNLOAD_CONNECT_TIMEOUT_MILLIS = 2_500
    private const val DOWNLOAD_HOST = "deytt.space"
    private const val DOWNLOAD_PATH = "/api/tg/mobile/probe/download"
    internal const val MAX_HTTP_LINE_BYTES = 8_192
    internal const val MAX_HTTP_HEADERS = 64
    internal const val MAX_HTTP_HEADER_BYTES = 32_768
    internal val HTTP_STATUS_LINE = Regex("^HTTP/\\d(?:\\.\\d)?\\s+(\\d{3})(?:\\s.*)?$")

    internal fun measureProxyOnEndpoint(
        session: RouteProbeSession,
        endpoint: LatencyProbeEndpoint,
        method: RouteProbeMethod,
        deadline: Long,
        cancellation: RouteProbeCancellation?,
        sampleCount: Int = LATENCY_SAMPLE_COUNT,
        onSample: (index: Int, milliseconds: Long?) -> Unit,
    ): Long {
        val count = sampleCount.coerceAtLeast(1)
        val samples = ArrayList<Long>(count)
        var lastFailure: Exception? = null
        var tls: SSLSocket? = null
        var input: BufferedInputStream? = null
        fun closeConnection() {
            runCatching { tls?.close() }
            tls?.let { cancellation?.release(it) }
            tls = null
            input = null
        }
        try {
            for (index in 1..count) {
                cancellation?.check()
                if (SystemClock.elapsedRealtime() >= deadline) break
                try {
                    val activeTls = tls?.takeIf { !it.isClosed && it.isConnected } ?: run {
                        closeConnection()
                        openTlsTunnel(session, endpoint.host, deadline, cancellation).also { opened ->
                            tls = opened
                            input = BufferedInputStream(opened.inputStream, 8 * 1024)
                        }
                    }
                    val activeInput = input ?: BufferedInputStream(activeTls.inputStream, 8 * 1024).also { input = it }
                    val isLast = index == count
                    val sample = measureProbeHttpRoundTrip(
                        activeTls,
                        activeInput,
                        method,
                        deadline,
                        keepAlive = !isLast,
                        endpoint = endpoint,
                    )
                    if (RouteProbeStatistics.isValidLatencyMillis(sample)) {
                        samples += sample
                        onSample(index, sample)
                    }
                } catch (failure: Exception) {
                    cancellation?.check()
                    if (Thread.currentThread().isInterrupted) throw failure
                    lastFailure = failure
                    closeConnection()
                    onSample(index, null)
                }
            }
        } finally {
            closeConnection()
        }
        return RouteProbeStatistics.medianLatencyMillis(samples)
            ?: throw (lastFailure ?: SocketTimeoutException("Проверка маршрута превысила лимит времени"))
    }

    internal fun measureProbeHttpRoundTrip(
        socket: SSLSocket,
        input: InputStream,
        method: RouteProbeMethod,
        deadline: Long,
        keepAlive: Boolean = false,
        endpoint: LatencyProbeEndpoint = LATENCY_ENDPOINTS[0],
    ): Long {
        val request = buildString {
            append(method.wireValue).append(' ').append(endpoint.path).append(" HTTP/1.1\r\n")
            append("Host: ").append(endpoint.host).append("\r\n")
            append("User-Agent: deytt-connect/1\r\n")
            append("Cache-Control: no-cache\r\n")
            if (keepAlive) {
                append("Connection: keep-alive\r\n\r\n")
            } else {
                append("Connection: close\r\n\r\n")
            }
        }.toByteArray(Charsets.US_ASCII)
        socket.soTimeout = remainingTimeout(deadline)
        val started = SystemClock.elapsedRealtime()
        socket.outputStream.apply {
            write(request)
            flush()
        }
        val response = readHttpResponse(socket, input, deadline)
        if (response.status != HTTP_NO_CONTENT && response.status != HTTP_OK) {
            throw IOException("Проверочный сервер ответил HTTP ${response.status}")
        }
        val elapsed = (SystemClock.elapsedRealtime() - started).coerceAtLeast(1L)
        if (keepAlive && method == RouteProbeMethod.GET && response.status != HTTP_NO_CONTENT) {
            val contentLength = response.headers["content-length"]?.toLongOrNull()
            val isChunked = response.headers["transfer-encoding"]?.contains("chunked", ignoreCase = true) == true
            if (contentLength != null && contentLength in 1L..4_096L) {
                var remaining = contentLength
                val drain = ByteArray(minOf(remaining, 1024L).toInt())
                while (remaining > 0L) {
                    val read = input.read(drain, 0, minOf(drain.size.toLong(), remaining).toInt())
                    if (read < 0) break
                    remaining -= read
                }
            } else if (isChunked) {
                val drained = runCatching { drainSmallChunkedBody(socket, input, deadline, 4_096L) }.getOrDefault(false)
                if (!drained) runCatching { socket.close() }
            } else if (contentLength == null) {
                runCatching { socket.close() }
            }
        }
        return elapsed
    }

    internal fun measureDownload(
        session: RouteProbeSession,
        token: String,
        sampleMillis: Int = QUICK_DOWNLOAD_MILLIS,
        maximumBytes: Long = MAX_DOWNLOAD_BYTES,
        cancellation: RouteProbeCancellation? = null,
        onProgress: (bytesPerSecond: Long) -> Unit = {},
    ): Long {
        require(token.length in 32..256 && token.none { it == '\r' || it == '\n' })
        require(sampleMillis in 400..5_000)
        return try {
            measureDownloadEndpoint(
                session = session,
                host = PRIMARY_DOWNLOAD_HOST,
                path = PRIMARY_DOWNLOAD_PATH,
                tokenOrNull = null,
                connectTimeoutMillis = PRIMARY_DOWNLOAD_CONNECT_TIMEOUT_MILLIS,
                sampleMillis = sampleMillis,
                maximumBytes = maximumBytes,
                cancellation = cancellation,
                onProgress = onProgress,
            )
        } catch (primaryFailure: IOException) {
            cancellation?.check()
            if (Thread.currentThread().isInterrupted) throw primaryFailure
            measureDownloadEndpoint(
                session = session,
                host = DOWNLOAD_HOST,
                path = DOWNLOAD_PATH,
                tokenOrNull = token,
                connectTimeoutMillis = DOWNLOAD_CONNECT_TIMEOUT_MILLIS,
                sampleMillis = sampleMillis,
                maximumBytes = maximumBytes,
                cancellation = cancellation,
                onProgress = onProgress,
            )
        }
    }

    internal fun measureDownloadEndpoint(
        session: RouteProbeSession,
        host: String,
        path: String,
        tokenOrNull: String?,
        connectTimeoutMillis: Int,
        sampleMillis: Int,
        maximumBytes: Long,
        cancellation: RouteProbeCancellation?,
        onProgress: (bytesPerSecond: Long) -> Unit,
    ): Long {
        val connectDeadline = SystemClock.elapsedRealtime() + connectTimeoutMillis
        cancellation?.check()
        val socket = openTlsTunnel(session, host, connectDeadline, cancellation, largeReceiveBuffer = true)
        try {
            cancellation?.check()
            socket.soTimeout = remainingTimeout(connectDeadline)
            socket.outputStream.apply {
                val request = buildString {
                    append("GET ").append(path).append(" HTTP/1.1\r\n")
                    append("Host: ").append(host).append("\r\n")
                    append("User-Agent: deytt-connect/").append(BuildConfig.VERSION_NAME).append("\r\n")
                    if (tokenOrNull != null) {
                        append("X-TG-App-Token: ").append(tokenOrNull).append("\r\n")
                    }
                    append("Accept-Encoding: identity\r\n")
                    append("Cache-Control: no-store\r\n")
                    append("Connection: close\r\n\r\n")
                }
                write(request.toByteArray(Charsets.US_ASCII))
                flush()
            }
            val body = BufferedInputStream(socket.inputStream, DOWNLOAD_BUFFER_BYTES)
            val response = readHttpResponse(socket, body, connectDeadline)
            if (response.status != HTTP_OK) throw IOException("Сервер скорости ответил HTTP ${response.status}")
            validateDownloadContentType(response.headers["content-type"])

            val sampleStarted = SystemClock.elapsedRealtime()
            val sampleDeadline = sampleStarted + sampleMillis
            val tracker = DownloadThroughputTracker(sampleStarted)
            val transferEncoding = response.headers["transfer-encoding"].orEmpty()
            val contentLength = response.headers["content-length"]?.toLongOrNull()?.takeIf { it >= 0L }
            var lastProgressAt = sampleStarted
            val reportBytes: (Long) -> Unit = { total ->
                val now = SystemClock.elapsedRealtime()
                tracker.record(total, now)
                if (now - lastProgressAt >= DOWNLOAD_PROGRESS_INTERVAL_MILLIS) {
                    onProgress(tracker.bytesPerSecond(total, now))
                    lastProgressAt = now
                }
            }
            val received = if (transferEncoding.contains("chunked", ignoreCase = true)) {
                countChunkedBody(socket, body, sampleDeadline, maximumBytes, reportBytes, cancellation)
            } else {
                countBody(
                    socket, body, sampleDeadline, minOf(contentLength ?: maximumBytes, maximumBytes), reportBytes,
                    expectedLength = contentLength, cancellation = cancellation,
                )
            }
            cancellation?.check()
            if (received == 0L) throw java.io.EOFException("Сервер скорости не передал данные")
            val finishedAt = SystemClock.elapsedRealtime()
            tracker.record(received, finishedAt)
            return tracker.bytesPerSecond(received, finishedAt).takeIf { it > 0L }?.also(onProgress)
                ?: throw SocketTimeoutException("Download stalled after warmup")
        } finally {
            runCatching { socket.close() }
            cancellation?.release(socket)
        }
    }

    internal data class HttpResponse(val status: Int, val headers: Map<String, String>)

    internal fun measureThroughSystemVpnBlocking(
        network: Network,
        endpoint: LatencyProbeEndpoint,
        method: RouteProbeMethod,
        deadline: Long,
        sampleCount: Int,
        activeConnection: AtomicReference<Socket?>,
        onSample: (index: Int, milliseconds: Long?) -> Unit,
    ): Long {
        val samples = ArrayList<Long>(sampleCount)
        var lastFailure: Exception? = null
        var currentSocket: Socket? = null
        var currentTlsSocket: SSLSocket? = null
        var currentInput: BufferedInputStream? = null

        fun closeCurrentConnection() {
            runCatching { currentTlsSocket?.close() }
            runCatching { currentSocket?.close() }
            activeConnection.compareAndSet(currentTlsSocket, null)
            activeConnection.compareAndSet(currentSocket, null)
            currentTlsSocket = null
            currentSocket = null
            currentInput = null
        }

        try {
            for (index in 1..sampleCount) {
                if (SystemClock.elapsedRealtime() >= deadline) break
                try {
                    var tls = currentTlsSocket
                    if (tls == null || tls.isClosed || !tls.isConnected) {
                        closeCurrentConnection()
                        val socket = network.socketFactory.createSocket().apply { tcpNoDelay = true }
                        currentSocket = socket
                        activeConnection.set(socket)
                        val address = network.getByName(endpoint.host)
                        socket.connect(InetSocketAddress(address, PROBE_PORT), remainingTimeout(deadline))
                        socket.soTimeout = remainingTimeout(deadline)
                        val newTls = (SSLSocketFactory.getDefault() as SSLSocketFactory)
                            .createSocket(socket, endpoint.host, PROBE_PORT, true) as SSLSocket
                        currentTlsSocket = newTls
                        tls = newTls
                        activeConnection.set(newTls)
                        newTls.soTimeout = remainingTimeout(deadline)
                        newTls.startHandshake()
                        val hostnameVerified = HttpsURLConnection.getDefaultHostnameVerifier()
                            .verify(endpoint.host, newTls.session)
                        if (!hostnameVerified) throw SSLPeerUnverifiedException("TLS hostname verification failed")
                        currentInput = BufferedInputStream(newTls.inputStream, 8 * 1024)
                    }
                    val input = currentInput ?: BufferedInputStream(tls.inputStream, 8 * 1024).also { currentInput = it }
                    val isLast = index == sampleCount
                    val sample = measureProbeHttpRoundTrip(tls, input, method, deadline, keepAlive = !isLast, endpoint = endpoint)
                    samples += sample
                    onSample(index, sample)
                } catch (failure: Exception) {
                    if (Thread.currentThread().isInterrupted) throw failure
                    lastFailure = failure
                    closeCurrentConnection()
                    onSample(index, null)
                }
            }
        } finally {
            closeCurrentConnection()
        }
        return RouteProbeStatistics.medianLatencyMillis(samples)
            ?: throw (lastFailure ?: SocketTimeoutException("Проверочный сервер не ответил вовремя"))
    }

    internal fun measureSystemDownload(
        token: String,
        network: Network,
        stillCurrent: () -> Boolean,
        sampleMillis: Int = HOME_DOWNLOAD_MILLIS,
        transferActive: () -> Boolean = stillCurrent,
        confirmation: Boolean = false,
        onProgress: (bytesPerSecond: Long) -> Unit = {},
    ): Long {
        require(sampleMillis in 400..5_000)
        require(token.length in 32..256 && token.none { it == '\r' || it == '\n' })
        val activeConnection = AtomicReference<HttpsURLConnection?>()
        val taskDeadline = systemDownloadTaskTimeoutMillis(sampleMillis)
        val deadline = SystemClock.elapsedRealtime() + taskDeadline
        val task = FutureTask {
            val maximumBytes = if (confirmation) 8L * 1024 * 1024 else MAX_DOWNLOAD_BYTES
            measureSystemDownloadBlocking(token, network, stillCurrent, transferActive, sampleMillis, deadline, maximumBytes, onProgress, activeConnection)
        }
        try {
            systemVpnProbeExecutor.execute(task)
            return task.get(taskDeadline, TimeUnit.MILLISECONDS)
        } catch (failure: RejectedExecutionException) {
            throw SocketTimeoutException("Слишком много одновременных проверок скорости").also { it.initCause(failure) }
        } catch (failure: TimeoutException) {
            activeConnection.getAndSet(null)?.disconnect()
            task.cancel(true)
            throw SocketTimeoutException("Замер скорости превысил $taskDeadline мс").also { it.initCause(failure) }
        } catch (failure: InterruptedException) {
            activeConnection.getAndSet(null)?.disconnect()
            task.cancel(true)
            Thread.currentThread().interrupt()
            throw SocketTimeoutException("Замер скорости прерван").also { it.initCause(failure) }
        } catch (failure: ExecutionException) {
            when (val cause = failure.cause) {
                is IOException -> throw cause
                is RuntimeException -> throw cause
                else -> throw IOException("Не удалось измерить скорость", cause)
            }
        }
    }

    internal fun measureSystemDownloadBlocking(
        token: String,
        network: Network,
        stillCurrent: () -> Boolean,
        transferActive: () -> Boolean,
        sampleMillis: Int,
        totalDeadline: Long,
        maximumBytes: Long,
        onProgress: (Long) -> Unit,
        activeConnection: AtomicReference<HttpsURLConnection?>,
    ): Long {
        return try {
            measureSystemDownloadEndpoint(
                network = network,
                url = "https://$PRIMARY_DOWNLOAD_HOST/__down?bytes=$maximumBytes",
                maximumBytes = maximumBytes,
                tokenOrNull = null,
                connectTimeoutMillis = PRIMARY_DOWNLOAD_CONNECT_TIMEOUT_MILLIS,
                stillCurrent = stillCurrent,
                transferActive = transferActive,
                sampleMillis = sampleMillis,
                totalDeadline = totalDeadline,
                onProgress = onProgress,
                activeConnection = activeConnection,
            )
        } catch (primaryFailure: IOException) {
            if (!stillCurrent() || Thread.currentThread().isInterrupted ||
                SystemClock.elapsedRealtime() + sampleMillis >= totalDeadline
            ) {
                throw primaryFailure
            }
            measureSystemDownloadEndpoint(
                network = network,
                url = "https://$DOWNLOAD_HOST$DOWNLOAD_PATH",
                maximumBytes = maximumBytes,
                tokenOrNull = token,
                connectTimeoutMillis = DOWNLOAD_CONNECT_TIMEOUT_MILLIS,
                stillCurrent = stillCurrent,
                transferActive = transferActive,
                sampleMillis = sampleMillis,
                totalDeadline = totalDeadline,
                onProgress = onProgress,
                activeConnection = activeConnection,
            )
        }
    }

    internal fun measureSystemDownloadEndpoint(
        network: Network,
        url: String,
        tokenOrNull: String?,
        connectTimeoutMillis: Int,
        stillCurrent: () -> Boolean,
        transferActive: () -> Boolean,
        sampleMillis: Int,
        totalDeadline: Long,
        maximumBytes: Long,
        onProgress: (Long) -> Unit,
        activeConnection: AtomicReference<HttpsURLConnection?>,
    ): Long {
        val streamCount = if (tokenOrNull == null) SYSTEM_DOWNLOAD_STREAMS else 1
        if (streamCount <= 1) {
            return measureSingleSystemDownloadStream(
                network, url, tokenOrNull, connectTimeoutMillis, stillCurrent, transferActive,
                sampleMillis, totalDeadline, maximumBytes, onProgress, activeConnection,
            )
        }
        val parsedUrl = URL(url)
        val host = parsedUrl.host
        val port = if (parsedUrl.port > 0) parsedUrl.port else PROBE_PORT
        val path = parsedUrl.file.ifBlank { "/" }
        check(stillCurrent()) { "Route changed during measurement" }
        val address = network.getByName(host)
        check(stillCurrent()) { "Route changed during measurement" }

        val pool = Executors.newFixedThreadPool(streamCount) { task ->
            Thread(task, "deytt-speed-stream").apply { isDaemon = true }
        }
        val sockets = java.util.Collections.synchronizedList(mutableListOf<Socket>())
        val totalReceived = AtomicLong(0L)
        val sampleStarted = AtomicLong(0L)
        val trackerLock = Any()
        var tracker: DownloadThroughputTracker? = null
        var lastProgressAt = 0L
        val firstFailure = AtomicReference<Throwable?>(null)
        val perStreamMax = (maximumBytes / streamCount).coerceAtLeast(1L)

        fun closeAllSockets() {
            val snapshot = synchronized(sockets) { sockets.toList().also { sockets.clear() } }
            snapshot.forEach { runCatching { it.close() } }
            activeConnection.set(null)
        }

        val requestBytes = buildString {
            append("GET ").append(path).append(" HTTP/1.1\r\n")
            append("Host: ").append(host).append("\r\n")
            append("User-Agent: deytt-connect/").append(BuildConfig.VERSION_NAME).append("\r\n")
            append("Accept-Encoding: identity\r\n")
            append("Cache-Control: no-store\r\n")
            append("Connection: close\r\n\r\n")
        }.toByteArray(Charsets.US_ASCII)

        val futures = (0 until streamCount).map {
            pool.submit {
                var raw: Socket? = null
                var tls: SSLSocket? = null
                try {
                    val connectDeadline = minOf(SystemClock.elapsedRealtime() + connectTimeoutMillis, totalDeadline)
                    val tcp = network.socketFactory.createSocket().apply {
                        tcpNoDelay = true
                        runCatching { receiveBufferSize = DOWNLOAD_SOCKET_RCVBUF_BYTES }
                    }
                    raw = tcp
                    sockets.add(tcp)
                    tcp.connect(InetSocketAddress(address, port), remainingTimeout(connectDeadline))
                    tcp.soTimeout = remainingTimeout(connectDeadline)
                    val ssl = (SSLSocketFactory.getDefault() as SSLSocketFactory)
                        .createSocket(tcp, host, port, true) as SSLSocket
                    tls = ssl
                    sockets.add(ssl)
                    ssl.soTimeout = remainingTimeout(connectDeadline)
                    ssl.startHandshake()
                    if (!HttpsURLConnection.getDefaultHostnameVerifier().verify(host, ssl.session)) {
                        throw SSLPeerUnverifiedException("TLS hostname verification failed")
                    }
                    check(stillCurrent()) { "Route changed during measurement" }
                    ssl.outputStream.apply {
                        write(requestBytes)
                        flush()
                    }
                    val body = BufferedInputStream(ssl.inputStream, DOWNLOAD_BUFFER_BYTES)
                    val response = readHttpResponse(ssl, body, connectDeadline)
                    if (response.status != HTTP_OK) throw IOException("Download endpoint returned HTTP ${response.status}")
                    validateDownloadContentType(response.headers["content-type"])
                    val transferEncoding = response.headers["transfer-encoding"].orEmpty()
                    val contentLength = response.headers["content-length"]?.toLongOrNull()?.takeIf { it >= 0L }
                    val streamMax = minOf(contentLength ?: perStreamMax, perStreamMax)

                    val started = SystemClock.elapsedRealtime()
                    if (sampleStarted.compareAndSet(0L, started)) {
                        synchronized(trackerLock) {
                            if (tracker == null) {
                                tracker = DownloadThroughputTracker(started)
                                lastProgressAt = started
                            }
                        }
                    }
                    val effectiveStart = sampleStarted.get().takeIf { it > 0L } ?: started
                    val sampleDeadline = effectiveStart + sampleMillis
                    if (sampleDeadline >= totalDeadline) {
                        throw IllegalStateException("Download setup exhausted the measurement budget")
                    }

                    val reportDelta: (Int) -> Unit = { delta ->
                        val aggregate = totalReceived.addAndGet(delta.toLong())
                        val progressAt = SystemClock.elapsedRealtime()
                        val speedToReport = synchronized(trackerLock) {
                            val t = tracker ?: return@synchronized null
                            t.record(aggregate, progressAt)
                            if (progressAt - lastProgressAt >= DOWNLOAD_PROGRESS_INTERVAL_MILLIS) {
                                lastProgressAt = progressAt
                                t.bytesPerSecond(aggregate, progressAt)
                            } else null
                        }
                        if (speedToReport != null) onProgress(speedToReport)
                    }

                    if (transferEncoding.contains("chunked", ignoreCase = true)) {
                        var lastChunkTotal = 0L
                        countChunkedBody(ssl, body, minOf(sampleDeadline, totalDeadline), streamMax, { seen ->
                            val delta = (seen - lastChunkTotal).toInt()
                            if (delta > 0) {
                                lastChunkTotal = seen
                                reportDelta(delta)
                            }
                        })
                    } else {
                        var streamReceived = 0L
                        val buffer = ByteArray(DOWNLOAD_BUFFER_BYTES)
                        while (streamReceived < streamMax) {
                            check(isSystemDownloadTransferActive(transferActive) { Thread.currentThread().isInterrupted }) {
                                "Measurement interrupted"
                            }
                            val now = SystemClock.elapsedRealtime()
                            ssl.soTimeout = remainingSystemDownloadReadTimeoutMillis(now, sampleDeadline, totalDeadline) ?: break
                            val count = try {
                                body.read(buffer, 0, minOf(buffer.size.toLong(), streamMax - streamReceived).toInt())
                            } catch (error: SocketTimeoutException) {
                                if (totalReceived.get() > 0L && SystemClock.elapsedRealtime() >= sampleDeadline) break
                                throw error
                            }
                            if (count < 0) {
                                if (isPrematureDownloadEof(streamReceived, contentLength, streamMax)) {
                                    throw IOException("Download endpoint ended before Content-Length")
                                }
                                break
                            }
                            if (count > 0) {
                                streamReceived += count
                                reportDelta(count)
                            }
                        }
                    }
                } catch (err: Throwable) {
                    firstFailure.compareAndSet(null, err)
                } finally {
                    tls?.let { runCatching { it.close() }; sockets.remove(it) }
                    raw?.let { runCatching { it.close() }; sockets.remove(it) }
                }
            }
        }
        try {
            futures.forEach { future ->
                try {
                    future.get()
                } catch (err: InterruptedException) {
                    closeAllSockets()
                    futures.forEach { it.cancel(true) }
                    Thread.currentThread().interrupt()
                    throw err
                } catch (_: Throwable) {
                    // Captured in firstFailure per worker.
                }
            }
            val received = totalReceived.get()
            if (received == 0L) {
                when (val err = firstFailure.get()) {
                    is IOException -> throw err
                    is RuntimeException -> throw err
                    null -> throw java.io.EOFException("Measurement did not complete")
                    else -> throw IOException("Measurement failed", err)
                }
            }
            val finishedAt = SystemClock.elapsedRealtime()
            val bytesPerSecond = synchronized(trackerLock) {
                val t = tracker ?: return@synchronized 0L
                t.record(received, finishedAt)
                t.bytesPerSecond(received, finishedAt)
            }
            if (bytesPerSecond <= 0L) throw SocketTimeoutException("Download stalled after warmup")
            check(stillCurrent()) { "Route changed during measurement" }
            check(!Thread.currentThread().isInterrupted) { "Measurement interrupted" }
            return bytesPerSecond.also(onProgress)
        } finally {
            closeAllSockets()
            pool.shutdownNow()
        }
    }

    private fun measureSingleSystemDownloadStream(
        network: Network,
        url: String,
        tokenOrNull: String?,
        connectTimeoutMillis: Int,
        stillCurrent: () -> Boolean,
        transferActive: () -> Boolean,
        sampleMillis: Int,
        totalDeadline: Long,
        maximumBytes: Long,
        onProgress: (Long) -> Unit,
        activeConnection: AtomicReference<HttpsURLConnection?>,
    ): Long {
        val connection = network.openConnection(URL(url), Proxy.NO_PROXY) as HttpsURLConnection
        activeConnection.set(connection)
        try {
            connection.connectTimeout = connectTimeoutMillis
            connection.readTimeout = connectTimeoutMillis
            connection.instanceFollowRedirects = false
            if (tokenOrNull != null) {
                connection.setRequestProperty("X-TG-App-Token", tokenOrNull)
            }
            connection.setRequestProperty("Accept-Encoding", "identity")
            connection.setRequestProperty("Cache-Control", "no-store")
            check(stillCurrent()) { "Route changed during measurement" }
            val responseCode = connection.responseCode
            if (responseCode != HTTP_OK) throw IOException("Download endpoint returned HTTP $responseCode")
            validateDownloadContentType(connection.contentType)
            val contentLength = connection.contentLengthLong.takeIf { it >= 0L }
            var received = 0L
            val buffer = ByteArray(DOWNLOAD_BUFFER_BYTES)
            check(stillCurrent()) { "Route changed during measurement" }
            val result = connection.inputStream.use { input ->
                val sampleStarted = SystemClock.elapsedRealtime()
                val sampleDeadline = sampleStarted + sampleMillis
                check(sampleDeadline < totalDeadline) { "Download setup exhausted the measurement budget" }
                val tracker = DownloadThroughputTracker(sampleStarted)
                var lastProgressAt = sampleStarted
                while (received < maximumBytes) {
                    check(isSystemDownloadTransferActive(transferActive) { Thread.currentThread().isInterrupted }) {
                        "Measurement interrupted"
                    }
                    val now = SystemClock.elapsedRealtime()
                    connection.readTimeout = remainingSystemDownloadReadTimeoutMillis(now, sampleDeadline, totalDeadline) ?: break
                    val count = try {
                        input.read(buffer, 0, minOf(buffer.size.toLong(), maximumBytes - received).toInt())
                    } catch (error: SocketTimeoutException) {
                        if (received > 0 && SystemClock.elapsedRealtime() >= sampleDeadline) break
                        throw error
                    }
                    if (count < 0) {
                        if (isPrematureDownloadEof(received, contentLength, maximumBytes)) {
                            throw IOException("Download endpoint ended before Content-Length")
                        }
                        break
                    }
                    if (count > 0) {
                        received += count
                        val progressAt = SystemClock.elapsedRealtime()
                        tracker.record(received, progressAt)
                        if (progressAt - lastProgressAt >= DOWNLOAD_PROGRESS_INTERVAL_MILLIS) {
                            onProgress(tracker.bytesPerSecond(received, progressAt))
                            lastProgressAt = progressAt
                        }
                    }
                }
                if (received == 0L) throw java.io.EOFException("Measurement did not complete")
                val finishedAt = SystemClock.elapsedRealtime()
                tracker.record(received, finishedAt)
                val bytesPerSecond = tracker.bytesPerSecond(received, finishedAt)
                if (bytesPerSecond <= 0L) throw SocketTimeoutException("Download stalled after warmup")
                check(stillCurrent()) { "Route changed during measurement" }
                check(!Thread.currentThread().isInterrupted) { "Measurement interrupted" }
                bytesPerSecond
            }
            return result.also(onProgress)
        } finally {
            connection.disconnect()
            activeConnection.compareAndSet(connection, null)
        }
    }

    internal fun newSession(): RouteProbeSession {
        val port = ServerSocket().use { socket ->
            socket.reuseAddress = false
            socket.bind(InetSocketAddress("127.0.0.1", 0))
            socket.localPort
        }
        val entropy = java.util.UUID.randomUUID().toString().replace("-", "")
        return RouteProbeSession(port, "d${entropy.take(14)}", entropy)
    }

    internal fun configuration(
        config: String,
        routeTag: String,
        port: Int,
        username: String,
        password: String,
    ): String {
        require(port in 1..65535) { "Некорректный локальный порт проверки" }
        require(username.isNotBlank() && password.isNotBlank()) { "Не заданы локальные данные проверки" }
        val selected = ProfileRoutes.select(config, routeTag)
        val root = JSONObject(selected)
        // A standalone diagnostic core must not create a device TUN.
        root.put("inbounds", JSONArray().put(authenticatedInbound(PROBE_INBOUND, RouteProbeSession(port, username, password))))
        return root.toString()
    }

    internal fun authenticatedInbound(tag: String, session: RouteProbeSession): JSONObject =
        JSONObject().put("type", "mixed").put("tag", tag).put("listen", "127.0.0.1")
            .put("listen_port", session.port).put("users", JSONArray().put(
                JSONObject().put("username", session.username).put("password", session.password),
            ))

    internal fun withHealthCheck(config: String, session: RouteProbeSession): String {
        val root = JSONObject(config)
        val inbounds = root.getJSONArray("inbounds")
        val tag = "deytt-health-${session.port}"
        inbounds.put(authenticatedInbound(tag, session))
        val route = root.getJSONObject("route")
        val outbound = route.optString("final").ifBlank { root.getJSONArray("outbounds").getJSONObject(0).getString("tag") }
        // Verify the selected outbound even when subscription rules bypass the test hostname.
        val rules = JSONArray().put(JSONObject().put("inbound", JSONArray().put(tag))
            .put("action", "route").put("outbound", outbound))
        val existing = route.optJSONArray("rules")
        repeat(existing?.length() ?: 0) { rules.put(existing!!.get(it)) }
        route.put("rules", rules)
        return root.toString()
    }

    /** One core with isolated authenticated inbounds; no reload while a request is in flight. */
    internal fun batchConfiguration(config: String, sessions: Map<String, RouteProbeSession>): String {
        require(sessions.isNotEmpty() && sessions.size <= 16) { "Invalid diagnostic batch size" }
        require(sessions.values.map { it.port }.distinct().size == sessions.size) { "Duplicate diagnostic port" }
        sessions.forEach { (tag, session) ->
            require(session.port in 1..65535 && session.username.isNotBlank() && session.password.isNotBlank())
            ProfileRoutes.select(config, tag) // Reject internal, unknown or removed routes.
        }
        val root = JSONObject(config)
        RuntimeProfile.sanitizeOutbounds(root.optJSONArray("outbounds"))
        RuntimeProfile.sanitizeOutbounds(root.optJSONArray("endpoints"))
        val inbounds = JSONArray()
        val rules = JSONArray()
        sessions.entries.forEachIndexed { index, (tag, session) ->
            val inboundTag = "$PROBE_INBOUND-$index"
            inbounds.put(authenticatedInbound(inboundTag, session))
            rules.put(JSONObject().put("inbound", JSONArray().put(inboundTag))
                .put("action", "route").put("outbound", tag))
        }
        root.put("inbounds", inbounds)
        val routing = root.getJSONObject("route")
        val existing = routing.optJSONArray("rules")
        repeat(existing?.length() ?: 0) { rules.put(existing!!.get(it)) }
        routing.put("rules", rules).put("final", sessions.keys.first())
        // Resolve test and endpoint names on the underlying network. Otherwise
        // one failed selected route's DNS detour would fail every candidate.
        val dns = root.optJSONObject("dns") ?: JSONObject().also { root.put("dns", it) }
        val dnsServers = dns.optJSONArray("servers") ?: JSONArray().also { dns.put("servers", it) }
        var hasLocalDns = false
        repeat(dnsServers.length()) { index ->
            val server = dnsServers.optJSONObject(index) ?: return@repeat
            server.remove("detour")
            if (server.optString("tag") == "local-dns") {
                hasLocalDns = true
            }
        }
        if (!hasLocalDns) {
            dnsServers.put(JSONObject().put("type", "local").put("tag", "local-dns"))
        }
        dns.put("rules", JSONArray())
        dns.put("final", "local-dns")
        return root.toString()
    }

    internal fun measureProxy(
        session: RouteProbeSession,
        method: RouteProbeMethod,
        timeoutMillis: Int = TIMEOUT_MILLIS,
        cancellation: RouteProbeCancellation? = null,
        sampleCount: Int = LATENCY_SAMPLE_COUNT,
        onSample: (index: Int, milliseconds: Long?) -> Unit = { _, _ -> },
    ): Long {
        val deadline = SystemClock.elapsedRealtime() + timeoutMillis
        val primaryDeadline = SystemClock.elapsedRealtime() + (timeoutMillis * .65).toLong()
        val primary = LATENCY_ENDPOINTS[0]
        return try {
            measureProxyOnEndpoint(session, primary, method, primaryDeadline, cancellation, sampleCount) { index, sample ->
                if (sample != null) onSample(index, sample)
            }
        } catch (failure: IOException) {
            cancellation?.check()
            if (Thread.currentThread().isInterrupted || SystemClock.elapsedRealtime() >= deadline) throw failure
            measureProxyOnEndpoint(session, LATENCY_ENDPOINTS[1], method, deadline, cancellation, sampleCount, onSample)
        }
    }

    /** Measures the HTTPS request/response round trip after TCP and TLS are already established. */

    /** Measures steady-state bytes/s returned during a bounded authenticated download sample. */

    internal fun openTlsTunnel(
        session: RouteProbeSession,
        host: String,
        deadline: Long,
        cancellation: RouteProbeCancellation? = null,
        largeReceiveBuffer: Boolean = false,
    ): SSLSocket {
        val proxySocket = Socket()
        cancellation?.track(proxySocket)
        var tlsSocket: SSLSocket? = null
        try {
            cancellation?.check()
            proxySocket.tcpNoDelay = true
            if (largeReceiveBuffer) {
                runCatching { proxySocket.receiveBufferSize = DOWNLOAD_SOCKET_RCVBUF_BYTES }
            }
            proxySocket.connect(InetSocketAddress("127.0.0.1", session.port), remainingTimeout(deadline))
            proxySocket.soTimeout = remainingTimeout(deadline)
            if (session.socks5) {
                negotiateSocks5Connect(
                    proxySocket.getInputStream(),
                    proxySocket.getOutputStream(),
                    session.username,
                    session.password,
                    host,
                    PROBE_PORT,
                )
            } else {
                val authorization = Base64.encodeToString(
                    "${session.username}:${session.password}".toByteArray(Charsets.UTF_8),
                    Base64.NO_WRAP,
                )
                val request = "CONNECT $host:$PROBE_PORT HTTP/1.1\r\nHost: $host:$PROBE_PORT\r\nProxy-Authorization: Basic $authorization\r\n\r\n"
                proxySocket.getOutputStream().apply {
                    write(request.toByteArray(Charsets.US_ASCII))
                    flush()
                }
                val status = readHttpStatus(proxySocket, proxySocket.getInputStream(), deadline)
                if (status != HTTP_OK) throw IOException("Локальный прокси ответил HTTP $status")
            }
            val tls = (SSLSocketFactory.getDefault() as SSLSocketFactory)
                .createSocket(proxySocket, host, PROBE_PORT, true) as SSLSocket
            tlsSocket = tls
            cancellation?.track(tls)
            cancellation?.check()
            tls.soTimeout = remainingTimeout(deadline)
            tls.startHandshake()
            if (!HttpsURLConnection.getDefaultHostnameVerifier().verify(host, tls.session)) {
                tls.close()
                throw SSLPeerUnverifiedException("TLS hostname verification failed")
            }
            return tls
        } catch (error: Throwable) {
            runCatching { tlsSocket?.close() }
            tlsSocket?.let { cancellation?.release(it) }
            runCatching { proxySocket.close() }
            cancellation?.release(proxySocket)
            throw error
        }
    }

    /** RFC 1928 + RFC 1929 username/password SOCKS5 CONNECT for AwgProxyBackend. */

    internal fun measureThroughSystemVpn(
        method: RouteProbeMethod,
        network: Network,
        timeoutMillis: Int = TIMEOUT_MILLIS,
        sampleCount: Int = LATENCY_SAMPLE_COUNT,
        onSample: (index: Int, milliseconds: Long?) -> Unit = { _, _ -> },
    ): Long {
        val activeConnection = AtomicReference<Socket?>()
        val task = FutureTask {
            val deadline = SystemClock.elapsedRealtime() + timeoutMillis
            val primaryDeadline = SystemClock.elapsedRealtime() + (timeoutMillis * .65).toLong()
            try {
                measureThroughSystemVpnBlocking(network, LATENCY_ENDPOINTS[0], method, primaryDeadline, sampleCount, activeConnection) { index, sample ->
                    if (sample != null) onSample(index, sample)
                }
            } catch (failure: IOException) {
                if (Thread.currentThread().isInterrupted || SystemClock.elapsedRealtime() >= deadline) throw failure
                measureThroughSystemVpnBlocking(network, LATENCY_ENDPOINTS[1], method, deadline, sampleCount, activeConnection, onSample)
            }
        }
        try {
            systemVpnProbeExecutor.execute(task)
            return task.get(timeoutMillis.toLong(), TimeUnit.MILLISECONDS)
        } catch (failure: RejectedExecutionException) {
            throw SocketTimeoutException("Слишком много одновременных проверок маршрута").also { it.initCause(failure) }
        } catch (failure: TimeoutException) {
            runCatching { activeConnection.getAndSet(null)?.close() }
            task.cancel(true)
            throw SocketTimeoutException("Проверка маршрута превысила $timeoutMillis мс").also { it.initCause(failure) }
        } catch (failure: InterruptedException) {
            runCatching { activeConnection.getAndSet(null)?.close() }
            task.cancel(true)
            Thread.currentThread().interrupt()
            throw SocketTimeoutException("Проверка маршрута прервана").also { it.initCause(failure) }
        } catch (failure: ExecutionException) {
            when (val cause = failure.cause) {
                is IOException -> throw cause
                is RuntimeException -> throw cause
                else -> throw IOException("Не удалось проверить маршрут", cause)
            }
        }
    }

    /** A bounded sample through the current Android VPN. Caller verifies its route. */

    internal fun systemDownloadTaskTimeoutMillis(sampleMillis: Int): Long =
        PRIMARY_DOWNLOAD_CONNECT_TIMEOUT_MILLIS + DOWNLOAD_CONNECT_TIMEOUT_MILLIS + sampleMillis + SYSTEM_DOWNLOAD_CLEANUP_MILLIS


    internal fun isApplicationRoutedByTunnel(
        config: String,
        packageName: String,
        customPackages: Collection<String> = emptyList(),
        splitMode: String = UserSplitTunnelStore.MODE_BYPASS,
    ): Boolean {
        val effectiveConfig = if (customPackages.isEmpty()) config else SplitTunnelProfile.apply(
            config,
            customPackages = customPackages,
            mode = splitMode,
        )
        val inbounds = JSONObject(effectiveConfig).optJSONArray("inbounds") ?: return false
        val tun = (0 until inbounds.length())
            .asSequence()
            .mapNotNull(inbounds::optJSONObject)
            .firstOrNull { it.optString("type") == "tun" } ?: return false
        val included = tun.optJSONArray("include_package")
        if (included != null && included.length() > 0 &&
            (0 until included.length()).none { included.optString(it) == packageName }
        ) return false
        val excluded = tun.optJSONArray("exclude_package") ?: return true
        return (0 until excluded.length()).none { excluded.optString(it) == packageName }
    }


    internal fun negotiateSocks5Connect(input: InputStream, output: OutputStream, username: String, password: String, host: String, port: Int) =
        RouteProxyProbeWire.negotiateSocks5Connect(input, output, username, password, host, port)
    internal fun countChunkedBody(socket: Socket, input: InputStream, deadline: Long, maximumBytes: Long, onBytesRead: (Long) -> Unit = {}, cancellation: RouteProbeCancellation? = null): Long =
        RouteProxyProbeWire.countChunkedBody(socket, input, deadline, maximumBytes, onBytesRead, cancellation)
    internal fun countBody(socket: Socket, input: InputStream, deadline: Long, maximumBytes: Long, onBytesRead: (Long) -> Unit = {}, expectedLength: Long? = null, cancellation: RouteProbeCancellation? = null): Long =
        RouteProxyProbeWire.countBody(socket, input, deadline, maximumBytes, onBytesRead, expectedLength, cancellation)
    internal fun drainSmallChunkedBody(socket: Socket, input: InputStream, deadline: Long, maxBytes: Long): Boolean =
        RouteProxyProbeWire.drainSmallChunkedBody(socket, input, deadline, maxBytes)
    internal fun parseHttpStatusCode(statusLine: String): Int =
        RouteProxyProbeWire.parseHttpStatusCode(statusLine)
    internal fun readHttpStatus(socket: Socket, input: InputStream, deadline: Long): Int =
        RouteProxyProbeWire.readHttpStatus(socket, input, deadline)
    internal fun readHttpResponse(socket: Socket, input: InputStream, deadline: Long): HttpResponse =
        RouteProxyProbeWire.readHttpResponse(socket, input, deadline)
    internal fun readExact(input: InputStream, count: Int): ByteArray =
        RouteProxyProbeWire.readExact(input, count)
    internal fun readHttpLine(socket: Socket, input: InputStream, deadline: Long): String =
        RouteProxyProbeWire.readHttpLine(socket, input, deadline)
    internal fun remainingTimeout(deadline: Long): Int =
        RouteProxyProbeWire.remainingTimeout(deadline)
    internal fun validateDownloadContentType(contentType: String?) =
        RouteProxyProbeWire.validateDownloadContentType(contentType)
    internal fun isPrematureDownloadEof(received: Long, contentLength: Long?, maximumBytes: Long): Boolean =
        RouteProxyProbeWire.isPrematureDownloadEof(received, contentLength, maximumBytes)
    internal fun remainingSystemDownloadReadTimeoutMillis(now: Long, sampleDeadline: Long, totalDeadline: Long): Int? =
        RouteProxyProbeWire.remainingSystemDownloadReadTimeoutMillis(now, sampleDeadline, totalDeadline)
    internal fun isSystemDownloadTransferActive(transferActive: () -> Boolean, isInterrupted: () -> Boolean): Boolean =
        RouteProxyProbeWire.isSystemDownloadTransferActive(transferActive, isInterrupted)
}
