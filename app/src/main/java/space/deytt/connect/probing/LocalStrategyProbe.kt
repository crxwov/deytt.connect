package space.deytt.connect

import java.net.InetSocketAddress
import java.net.Proxy
import java.net.Socket
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import javax.net.ssl.SSLSocket
import javax.net.ssl.SSLSocketFactory

data class LocalResourceResult(val name: String, val available: Boolean, val millis: Long?, val error: String?, val httpStatus: Int? = null, val http: String? = null, val tls12: String? = null, val tls13: String? = null)
data class LocalStrategyResult(val strategy: String, val state: String, val resources: List<LocalResourceResult>) {
    val successes: Int get() = resources.count { it.available }
    val httpResponses: Int get() = resources.count { it.httpStatus != null }
    val primarySuccesses: Int get() = resources.count { it.available && it.name in setOf("youtube", "discord") }
    val serviceSuccesses: Int get() = resources.count { it.available && (it.name.startsWith("youtube") || it.name.startsWith("discord")) }
    val responseTime: Long get() = if (successes == 0) 0 else kotlin.math.round(
        resources.filter { it.available }.map { it.millis ?: 0 }.average()).toLong()
}

object LocalStrategyProbe {
    private const val PARALLEL_PROBES = 6
    private val lock = Any()
    private val sockets = mutableSetOf<Socket>()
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
    val targets = listOf("youtube" to "www.youtube.com", "discord" to "discord.com",
        "youtube video redirect" to "redirector.googlevideo.com", "discord gateway" to "gateway.discord.gg", "discord cdn" to "cdn.discordapp.com",
        "discord updates" to "updates.discord.com", "youtube short" to "youtu.be", "youtube image" to "i.ytimg.com",
        "google" to "www.google.com", "gstatic" to "www.gstatic.com", "cloudflare" to "www.cloudflare.com",
        "cloudflare cdn" to "cdnjs.cloudflare.com",
        "cloudflare dns 1" to "1.1.1.1", "cloudflare dns 2" to "1.0.0.1",
        "google dns 1" to "8.8.8.8", "google dns 2" to "8.8.4.4")

    fun prepare() = synchronized(lock) {
        check(!running)
        cancelled.set(false); results = emptyList(); completed = false; failure = null; running = true
        generation++
    }
    fun cancel() = synchronized(lock) {
        cancelled.set(true)
        sockets.toList().forEach { runCatching { it.close() } }
    }
    fun ensureCurrent() { check(!cancelled.get()) { "замер отменён" } }
    fun finish(success: Boolean, error: String? = null) { failure = error; completed = success && !cancelled.get(); running = false }
    fun row(result: LocalStrategyResult) = synchronized(lock) {
        results = results.filterNot { it.strategy == result.strategy } + result
    }
    fun resource(strategy: String, resource: LocalResourceResult) = synchronized(lock) {
        results = results.map { if (it.strategy == strategy) it.copy(resources = it.resources + resource) else it }
    }
    fun recommend(results: List<LocalStrategyResult>, current: String): String? = results
        .filter { it.state == "complete" && it.primarySuccesses > 0 }
        .sortedWith(compareByDescending<LocalStrategyResult> { it.primarySuccesses }.thenByDescending { it.serviceSuccesses }
            .thenByDescending { it.successes }.thenBy { it.responseTime }
            .thenByDescending { it.strategy == current }).firstOrNull()?.strategy

    fun measure(port: Int, onResult: (LocalResourceResult) -> Unit = {}): List<LocalResourceResult> {
        val workers = Executors.newFixedThreadPool(PARALLEL_PROBES)
        return try {
            val tasks = targets.map { (name, host) -> workers.submit<LocalResourceResult> {
                checkResource(port, name, host).also(onResult)
            } }
            tasks.map { it.get(90, TimeUnit.SECONDS) }
        } finally {
            workers.shutdownNow()
            synchronized(lock) { sockets.toList().forEach { runCatching { it.close() } } }
            workers.awaitTermination(2, TimeUnit.SECONDS)
        }
    }

    private fun checkResource(port: Int, name: String, host: String): LocalResourceResult {
        val pingOnly = name.contains(" dns ")
        val skipped = LocalResourceResult(name, false, null, "—")
        val http = if (pingOnly) skipped else checkHttps(port, name, host, null)
        val tls12 = if (pingOnly) skipped else checkHttps(port, name, host, "TLSv1.2")
        val tls13 = if (pingOnly) skipped else checkHttps(port, name, host, "TLSv1.3")
        var ping: Long? = null
        ensureCurrent()
        val process = ProcessBuilder("/system/bin/ping", "-c", "1", "-W", "1", host).redirectErrorStream(true).start()
        try {
            if (process.waitFor(1500, TimeUnit.MILLISECONDS) && process.exitValue() == 0) {
                val text = process.inputStream.bufferedReader().readText()
                ping = Regex("time[=<]([0-9.]+)").find(text)?.groupValues?.get(1)?.toDoubleOrNull()?.toLong()
            }
        } finally { process.destroy() }
        return http.copy(available = if (pingOnly) ping != null else http.available, millis = ping, http = if (http.available) "ok" else http.error,
            tls12 = if (tls12.available) "ok" else tls12.error,
            tls13 = if (tls13.available) "ok" else tls13.error)
    }

    private fun checkHttps(port: Int, name: String, host: String, protocol: String?): LocalResourceResult {
        val started = android.os.SystemClock.elapsedRealtime()
        val socket = Socket(Proxy(Proxy.Type.SOCKS, InetSocketAddress("127.0.0.1", port)))
        synchronized(lock) { ensureCurrent(); sockets.add(socket) }
        try {
            socket.soTimeout = 4000
            socket.connect(InetSocketAddress.createUnresolved(host, 443), 2000)
            ensureCurrent()
            val tls = (SSLSocketFactory.getDefault() as SSLSocketFactory).createSocket(socket, host, 443, true) as SSLSocket
            tls.use {
                if (protocol != null) {
                    if (protocol !in it.supportedProtocols) return LocalResourceResult(name, false, null, "unsupported")
                    it.enabledProtocols = arrayOf(protocol)
                }
                it.soTimeout = 4000
                it.sslParameters = it.sslParameters.apply { endpointIdentificationAlgorithm = "HTTPS" }
                it.startHandshake()
                it.outputStream.write("HEAD / HTTP/1.1\r\nHost: $host\r\nConnection: close\r\n\r\n".toByteArray(Charsets.US_ASCII))
                val line = StringBuilder()
                while (line.length < 512) {
                    val character = it.inputStream.read()
                    if (character < 0 || character == 10) break
                    line.append(character.toChar())
                }
                val status = line.toString().split(' ').getOrNull(1)?.toIntOrNull()
                val available = line.startsWith("HTTP/") && status != null && status in 100..599
                return LocalResourceResult(name, available, android.os.SystemClock.elapsedRealtime() - started,
                    if (available) null else "http ${status ?: "неверный ответ"}", status)
            }
        } catch (error: Exception) {
            return LocalResourceResult(name, false, null, when (error) {
                is java.net.UnknownHostException -> "ssl"
                is javax.net.ssl.SSLHandshakeException -> if (generateSequence<Throwable>(error) { it.cause }
                    .any { it is java.security.cert.CertificateException }) "ssl" else "unsupported"
                else -> "error"
            })
        } finally { synchronized(lock) { sockets.remove(socket) }; runCatching { socket.close() } }
    }
}
