package space.deytt.connect

import android.content.Context
import android.net.LocalServerSocket
import android.net.LocalSocket
import android.net.LocalSocketAddress
import android.os.ParcelFileDescriptor
import android.system.Os
import android.system.OsConstants
import java.io.Closeable
import java.io.File
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.util.concurrent.atomic.AtomicBoolean

class ByeDpiBackend private constructor(
    val port: Int,
    private val process: Process,
    private val server: LocalServerSocket,
    private val binding: LocalSocket,
    private val socketPath: File,
    private val worker: Thread,
    private val closed: AtomicBoolean,
) : Closeable {
    fun isAlive(): Boolean = alive(process)
    fun awaitExit(): Int = process.waitFor()

    override fun close() {
        if (!closed.compareAndSet(false, true)) return
        try {
            process.destroy()
            val deadline = android.os.SystemClock.elapsedRealtime() + 2000
            while (alive(process) && android.os.SystemClock.elapsedRealtime() < deadline) Thread.sleep(10)
            check(!alive(process)) { "не удалось остановить ByeDPI" }
        } finally {
            runCatching { process.inputStream.close() }
            runCatching { process.errorStream.close() }
            runCatching { process.outputStream.close() }
            runCatching { Os.shutdown(binding.fileDescriptor, OsConstants.SHUT_RDWR) }
            runCatching { server.close() }
            runCatching { binding.close() }
            socketPath.delete()
            worker.join(2200)
        }
    }

    companion object {
        private fun alive(process: Process): Boolean = try { process.exitValue(); false } catch (_: IllegalThreadStateException) { true }
        @Synchronized
        fun start(context: Context, strategy: String, protect: (Int) -> Boolean, current: () -> Unit): ByeDpiBackend {
            val arguments = LocalBypassProfile.strategies[strategy] ?: error("неизвестная стратегия ByeDPI")
            val port = ServerSocket(0, 1, java.net.InetAddress.getByName("127.0.0.1")).use { it.localPort }
            val path = File(context.cacheDir, "byedpi-protect-${java.util.UUID.randomUUID()}.sock")
            check(path.absolutePath.length < 108)
            val binding = LocalSocket()
            binding.bind(LocalSocketAddress(path.absolutePath, LocalSocketAddress.Namespace.FILESYSTEM))
            val server = LocalServerSocket(binding.fileDescriptor)
            val closed = AtomicBoolean(false)
            val worker = Thread({
                while (!closed.get()) {
                    try {
                        server.accept().use { socket ->
                            socket.soTimeout = 1500
                            if (socket.peerCredentials.uid != android.os.Process.myUid()) return@use
                            if (socket.inputStream.read() < 0) return@use
                            val descriptors = socket.ancillaryFileDescriptors ?: return@use
                            var success = descriptors.size == 1
                            for (descriptor in descriptors) {
                                try {
                                    ParcelFileDescriptor.dup(descriptor).use { success = protect(it.fd) && success }
                                } finally { runCatching { Os.close(descriptor) } }
                            }
                            // ByeDPI treats EOF as failure; never acknowledge an unprotected socket.
                            if (success) socket.outputStream.write(1)
                        }
                    } catch (_: Exception) { if (closed.get()) break }
                }
            }, "byedpi-protect").apply { isDaemon = true; start() }
            var process: Process? = null
            try {
                current()
                val executable = File(context.applicationInfo.nativeLibraryDir, "libbyedpi.so")
                process = ProcessBuilder(listOf(executable.absolutePath, "--ip", "127.0.0.1", "--port", port.toString(),
                    "--protect-path", path.absolutePath) + arguments).start()
                val backend = ByeDpiBackend(port, process, server, binding, path, worker, closed)
                try {
                    val deadline = android.os.SystemClock.elapsedRealtime() + 3000
                    while (true) {
                        current()
                        check(alive(process)) {
                            val stderr = runCatching {
                                val buf = ByteArray(512)
                                val n = process.errorStream.read(buf)
                                if (n > 0) String(buf, 0, n, Charsets.UTF_8).trim() else ""
                            }.getOrDefault("")
                            if (stderr.isNotEmpty()) {
                                android.util.Log.w("deytt-byedpi", "ByeDPI exited early: $stderr")
                                "ByeDPI завершился при запуске: $stderr"
                            } else "ByeDPI завершился при запуске"
                        }
                        val ready = runCatching { Socket().use { it.connect(InetSocketAddress("127.0.0.1", port), 100) } }.isSuccess
                        if (ready) return backend
                        check(android.os.SystemClock.elapsedRealtime() < deadline) { "ByeDPI не открыл локальный socks" }
                        Thread.sleep(30)
                    }
                } catch (error: Throwable) { backend.close(); throw error }
            } catch (error: Throwable) {
                process?.destroy()
                closed.set(true)
                runCatching { Os.shutdown(binding.fileDescriptor, OsConstants.SHUT_RDWR) }
                runCatching { server.close() }; runCatching { binding.close() }
                path.delete()
                worker.join(2200)
                throw error
            }
        }
    }
}
