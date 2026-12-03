package space.deytt.connect

import android.os.SystemClock
import java.net.InetSocketAddress
import java.net.Proxy
import java.net.Socket
import java.util.concurrent.Callable
import java.util.concurrent.Executors
import java.util.concurrent.ScheduledThreadPoolExecutor
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import javax.net.ssl.SNIHostName
import javax.net.ssl.SSLSocket
import javax.net.ssl.SSLSocketFactory
import javax.net.ssl.HttpsURLConnection

data class LocalResourceResult(val name: String, val available: Boolean, val millis: Long?, val error: String?, val httpStatus: Int? = null, val http: String? = null, val tls13: String? = null)
data class LocalStrategyResult(val strategy: String, val state: String, val resources: List<LocalResourceResult>) {
    val successes: Int get() = resources.count { it.available }
    val httpResponses: Int get() = resources.count { it.httpStatus != null }
    val primarySuccesses: Int get() = resources.count { it.available && it.name == "discord" } +
        if (youtubeReachable) 1 else 0
    val serviceSuccesses: Int get() = resources.count { it.available && (it.name.startsWith("youtube") || it.name.startsWith("discord")) }
    val youtubeReachable: Boolean get() = resources.any { it.name == LocalStrategyProbe.YOUTUBE && it.available } &&
        resources.any { it.name == LocalStrategyProbe.YOUTUBE_VIDEO && it.available }
    val responseTime: Long get() = if (successes == 0) 0 else kotlin.math.round(
        resources.filter { it.available }.map { it.millis ?: 0 }.average()).toLong()
}

object LocalStrategyProbe {
    const val YOUTUBE = "youtube"
    const val YOUTUBE_VIDEO = "youtube video"
    private const val PARALLEL_STRATEGIES = 6
    private const val CONNECT_TIMEOUT_MS = 2_000
    private const val PROBE_TIMEOUT_MS = 4_000
    private val lock = Any()
    private val sockets = mutableSetOf<Socket>()
    private val videoConnections = mutableSetOf<HttpsURLConnection>()
    @Volatile var running = false
        private set
    @Volatile var results: List<LocalStrategyResult> = emptyList()
        private set
    @Volatile var completed = false
        private set
    @Volatile var failure: String? = null
        private set
    @Volatile var generation = 0L
        private set
    private val cancelled = AtomicBoolean(false)
    val targets = listOf(
        YOUTUBE to "www.youtube.com",
        "discord" to "discord.com",
        "cloudflare" to "www.cloudflare.com",
    )
    val detailNames = targets.map { it.first } + YOUTUBE_VIDEO

    fun prepare() = synchronized(lock) {
        check(!running)
        cancelled.set(false); results = emptyList(); completed = false; failure = null; running = true
        generation++
    }
    fun cancel() = cancel(generation)

    private fun cancel(scan: Long) {
        val activeVideo = synchronized(lock) {
            if (scan != generation) return
            cancelled.set(true)
            sockets.toList().forEach { runCatching { it.close() } }
            videoConnections.toList()
        }
        activeVideo.forEach { runCatching { it.disconnect() } }
    }
    fun ensureCurrent() { check(!cancelled.get() && !Thread.currentThread().isInterrupted) { "замер отменён" } }
    private fun ensureCurrent(scan: Long) {
        ensureCurrent()
        check(scan == generation) { "замер отменён" }
    }

    fun finish(success: Boolean, error: String? = null) = synchronized(lock) {
        failure = error; completed = success && !cancelled.get(); running = false
    }
    fun row(result: LocalStrategyResult, scan: Long = generation) = synchronized(lock) {
        ensureCurrent(scan)
        results = results.filterNot { it.strategy == result.strategy } + result
    }
    fun resource(strategy: String, resource: LocalResourceResult, scan: Long = generation) = synchronized(lock) {
        ensureCurrent(scan)
        results = results.map { if (it.strategy == strategy) it.copy(resources = it.resources + resource) else it }
    }
    fun recommend(results: List<LocalStrategyResult>, current: String): String? = results
        .filter { it.state == "complete" && it.primarySuccesses > 0 }
        .sortedWith(compareByDescending<LocalStrategyResult> { it.youtubeReachable }
            .thenByDescending { it.primarySuccesses }.thenByDescending { it.serviceSuccesses }
            .thenByDescending { it.successes }.thenBy { it.responseTime }
            .thenByDescending { it.strategy == current }).firstOrNull()?.strategy

    fun measure(openBackend: (String) -> ByeDpiBackend) {
        val scan = generation
        val strategies = Executors.newFixedThreadPool(PARALLEL_STRATEGIES)
        val probes = Executors.newFixedThreadPool(PARALLEL_STRATEGIES * detailNames.size)
        val deadlines = ScheduledThreadPoolExecutor(1).apply { removeOnCancelPolicy = true }
        try {
            strategies.invokeAll(LocalBypassProfile.strategies.keys.map { strategy -> Callable {
                row(LocalStrategyResult(strategy, "running", emptyList()), scan)
                val resources = try {
                    openBackend(strategy).use { backend ->
                        val checks = targets.map { (name, host) -> Callable {
                            checkHttps(backend.port, name, host, deadlines, scan).also {
                                resource(strategy, it, scan)
                            }
                        } } + Callable {
                            val proxy = Proxy(Proxy.Type.SOCKS, InetSocketAddress("127.0.0.1", backend.port))
                            YouTubeMediaProbe.check(proxy, deadlines) { connection, active ->
                                synchronized(lock) {
                                    if (active) {
                                        ensureCurrent(scan)
                                        videoConnections.add(connection)
                                    } else videoConnections.remove(connection)
                                }
                            }.copy(tls13 = "—").also { resource(strategy, it, scan) }
                        }
                        probes.invokeAll(checks).map { it.get() }
                    }
                } catch (error: Exception) {
                    ensureCurrent(scan)
                    listOf(LocalResourceResult("engine", false, null, error.message))
                }
                row(LocalStrategyResult(strategy, "complete", resources), scan)
            } }).forEach { it.get() }
        } catch (error: Exception) {
            cancel(scan)
            throw error
        } finally {
            strategies.shutdownNow()
            probes.shutdownNow()
            deadlines.shutdownNow()
        }
    }

    private fun checkHttps(port: Int, name: String, host: String, deadlines: ScheduledThreadPoolExecutor, scan: Long): LocalResourceResult {
        val started = SystemClock.elapsedRealtime()
        val socket = Socket(Proxy(Proxy.Type.SOCKS, InetSocketAddress("127.0.0.1", port)))
        synchronized(lock) { ensureCurrent(scan); sockets.add(socket) }
        var tls13 = "error"
        var timeout: java.util.concurrent.ScheduledFuture<*>? = null
        try {
            timeout = deadlines.schedule({ runCatching { socket.close() } }, PROBE_TIMEOUT_MS.toLong(), TimeUnit.MILLISECONDS)
            socket.soTimeout = PROBE_TIMEOUT_MS
            socket.connect(InetSocketAddress.createUnresolved(host, 443), CONNECT_TIMEOUT_MS)
            ensureCurrent(scan)
            val tls = (SSLSocketFactory.getDefault() as SSLSocketFactory).createSocket(socket, host, 443, true) as SSLSocket
            tls.use {
                val supportsTls13 = "TLSv1.3" in it.supportedProtocols
                if (supportsTls13) it.enabledProtocols = arrayOf("TLSv1.3")
                else tls13 = "unsupported"
                it.soTimeout = PROBE_TIMEOUT_MS
                it.sslParameters = it.sslParameters.apply {
                    endpointIdentificationAlgorithm = "HTTPS"
                    serverNames = listOf(SNIHostName(host))
                }
                it.startHandshake()
                if (supportsTls13) tls13 = "ok"
                it.outputStream.write("HEAD / HTTP/1.1\r\nHost: $host\r\nConnection: close\r\n\r\n".toByteArray(Charsets.US_ASCII))
                val line = StringBuilder()
                while (line.length < 512) {
                    val character = it.inputStream.read()
                    if (character < 0 || character == 10) break
                    line.append(character.toChar())
                }
                val status = line.toString().takeIf { it.startsWith("HTTP/") }
                    ?.split(' ', limit = 3)?.getOrNull(1)?.toIntOrNull()?.takeIf { it in 100..599 }
                val available = status in 200..399
                val error = if (available) null else "http ${status ?: "неверный ответ"}"
                return LocalResourceResult(name, available, status?.let { SystemClock.elapsedRealtime() - started },
                    error, status, error ?: "ok", tls13)
            }
        } catch (error: Exception) {
            val reason = when {
                error is java.net.SocketTimeoutException || SystemClock.elapsedRealtime() - started >= PROBE_TIMEOUT_MS -> "timeout"
                error is javax.net.ssl.SSLException -> "ssl"
                else -> "error"
            }
            return LocalResourceResult(name, false, null, reason, http = reason,
                tls13 = if (tls13 == "error") reason else tls13)
        } finally {
            timeout?.cancel(false)
            synchronized(lock) { sockets.remove(socket) }
            runCatching { socket.close() }
        }
    }
}
