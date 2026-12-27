package space.deytt.connect

import android.os.SystemClock
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.net.Socket
import java.net.SocketTimeoutException

internal object RouteProxyProbeWire {
    private const val DOWNLOAD_BUFFER_BYTES = 64 * 1024
    private const val SO_TIMEOUT_UPDATE_INTERVAL_MILLIS = 150L
    private const val MAX_HTTP_LINE_BYTES = RouteProxyProbe.MAX_HTTP_LINE_BYTES
    private const val MAX_HTTP_HEADERS = RouteProxyProbe.MAX_HTTP_HEADERS
    private const val MAX_HTTP_HEADER_BYTES = RouteProxyProbe.MAX_HTTP_HEADER_BYTES
    private val HTTP_STATUS_LINE = RouteProxyProbe.HTTP_STATUS_LINE

    internal fun negotiateSocks5Connect(
        input: InputStream,
        output: OutputStream,
        username: String,
        password: String,
        host: String,
        port: Int,
    ) {
        val userBytes = username.toByteArray(Charsets.UTF_8)
        val passBytes = password.toByteArray(Charsets.UTF_8)
        val hostBytes = host.toByteArray(Charsets.US_ASCII)
        require(userBytes.size in 1..255 && passBytes.size in 1..255 && hostBytes.size in 1..255 && port in 1..65535)

        output.write(byteArrayOf(0x05, 0x01, 0x02))
        output.flush()
        val greeting = readExact(input, 2)
        if (greeting[0] != 0x05.toByte() || greeting[1] != 0x02.toByte()) {
            throw IOException("Локальный SOCKS5 прокси отклонил авторизацию")
        }

        val auth = ByteArray(3 + userBytes.size + passBytes.size)
        auth[0] = 0x01
        auth[1] = userBytes.size.toByte()
        System.arraycopy(userBytes, 0, auth, 2, userBytes.size)
        auth[2 + userBytes.size] = passBytes.size.toByte()
        System.arraycopy(passBytes, 0, auth, 3 + userBytes.size, passBytes.size)
        output.write(auth)
        output.flush()
        val authReply = readExact(input, 2)
        if (authReply[0] != 0x01.toByte() || authReply[1] != 0x00.toByte()) {
            throw IOException("Локальный SOCKS5 прокси отклонил учётные данные")
        }

        val connect = ByteArray(7 + hostBytes.size)
        connect[0] = 0x05
        connect[1] = 0x01
        connect[2] = 0x00
        connect[3] = 0x03
        connect[4] = hostBytes.size.toByte()
        System.arraycopy(hostBytes, 0, connect, 5, hostBytes.size)
        connect[5 + hostBytes.size] = ((port ushr 8) and 0xFF).toByte()
        connect[6 + hostBytes.size] = (port and 0xFF).toByte()
        output.write(connect)
        output.flush()

        val header = readExact(input, 4)
        if (header[0] != 0x05.toByte()) throw IOException("Некорректный ответ SOCKS5 прокси")
        val remaining = when (header[3].toInt() and 0xFF) {
            0x01 -> 4 + 2
            0x04 -> 16 + 2
            0x03 -> (readExact(input, 1)[0].toInt() and 0xFF) + 2
            else -> throw IOException("Неподдерживаемый адрес в ответе SOCKS5")
        }
        readExact(input, remaining)
        if (header[1] != 0x00.toByte()) {
            throw IOException("SOCKS5 маршрут не смог подключиться (код ${header[1].toInt() and 0xFF})")
        }
    }

    internal fun countChunkedBody(
        socket: Socket,
        input: InputStream,
        deadline: Long,
        maximumBytes: Long,
        onBytesRead: (Long) -> Unit = {},
        cancellation: RouteProbeCancellation? = null,
    ): Long {
        var total = 0L
        val buffer = ByteArray(DOWNLOAD_BUFFER_BYTES)
        var lastTimeoutSetAt = 0L
        while (total < maximumBytes) {
            cancellation?.check()
            val line = try {
                readHttpLine(socket, input, deadline).substringBefore(';').trim()
            } catch (timeout: SocketTimeoutException) {
                if (total > 0L) return total else throw timeout
            }
            val chunkSize = line.toLongOrNull(16) ?: throw IOException("Некорректный HTTP chunk")
            if (chunkSize == 0L) return total
            val allowed = minOf(chunkSize, maximumBytes - total)
            var remaining = allowed
            while (remaining > 0L) {
                val now = SystemClock.elapsedRealtime()
                val timeout = deadline - now
                if (timeout <= 0L) {
                    if (total > 0L) return total
                    throw SocketTimeoutException("Скоростная проверка превысила лимит времени")
                }
                if (lastTimeoutSetAt == 0L || now - lastTimeoutSetAt >= SO_TIMEOUT_UPDATE_INTERVAL_MILLIS || timeout < SO_TIMEOUT_UPDATE_INTERVAL_MILLIS) {
                    socket.soTimeout = timeout.coerceAtMost(Int.MAX_VALUE.toLong()).toInt()
                    lastTimeoutSetAt = now
                }
                val count = try {
                    input.read(buffer, 0, minOf(buffer.size.toLong(), remaining).toInt())
                } catch (timeout: SocketTimeoutException) {
                    if (total > 0L) return total else throw timeout
                }
                if (count < 0) throw IOException("Поток скорости завершился раньше ожидаемого")
                if (count > 0) {
                    total += count
                    remaining -= count
                    onBytesRead(total)
                }
            }
            if (allowed < chunkSize) return total
            try {
                readHttpLine(socket, input, deadline)
            } catch (timeout: SocketTimeoutException) {
                if (total > 0L) return total else throw timeout
            }
        }
        return total
    }

    internal fun countBody(
        socket: Socket,
        input: InputStream,
        deadline: Long,
        maximumBytes: Long,
        onBytesRead: (Long) -> Unit = {},
        expectedLength: Long? = null,
        cancellation: RouteProbeCancellation? = null,
    ): Long {
        var total = 0L
        val buffer = ByteArray(DOWNLOAD_BUFFER_BYTES)
        var lastTimeoutSetAt = 0L
        while (total < maximumBytes) {
            cancellation?.check()
            val now = SystemClock.elapsedRealtime()
            val remainingTime = deadline - now
            if (remainingTime <= 0L) {
                if (total > 0L) break
                throw SocketTimeoutException("Скоростная проверка превысила лимит времени")
            }
            if (lastTimeoutSetAt == 0L || now - lastTimeoutSetAt >= SO_TIMEOUT_UPDATE_INTERVAL_MILLIS || remainingTime < SO_TIMEOUT_UPDATE_INTERVAL_MILLIS) {
                socket.soTimeout = remainingTime.coerceAtMost(Int.MAX_VALUE.toLong()).toInt()
                lastTimeoutSetAt = now
            }
            val count = try {
                input.read(buffer, 0, minOf(buffer.size.toLong(), maximumBytes - total).toInt())
            } catch (timeout: SocketTimeoutException) {
                if (total > 0L) break else throw timeout
            }
            if (count < 0) {
                if (isPrematureDownloadEof(total, expectedLength, maximumBytes)) {
                    throw IOException("Поток скорости завершился раньше ожидаемого")
                }
                break
            }
            if (count > 0) {
                total += count
                onBytesRead(total)
            }
        }
        return total
    }

    internal fun drainSmallChunkedBody(socket: Socket, input: InputStream, deadline: Long, maxBytes: Long): Boolean {
        var total = 0L
        while (true) {
            val sizeLine = readHttpLine(socket, input, deadline).substringBefore(';').trim()
            val size = sizeLine.toLongOrNull(16) ?: return false
            if (size == 0L) {
                while (readHttpLine(socket, input, deadline).isNotEmpty()) {
                    // Drain optional trailing headers.
                }
                return true
            }
            if (total + size > maxBytes) return false
            var remaining = size
            val buf = ByteArray(minOf(remaining, 1024L).toInt())
            while (remaining > 0L) {
                val read = input.read(buf, 0, minOf(buf.size.toLong(), remaining).toInt())
                if (read < 0) return false
                remaining -= read
            }
            if (readHttpLine(socket, input, deadline).isNotEmpty()) return false
            total += size
        }
    }

    internal fun parseHttpStatusCode(statusLine: String): Int {
        val match = HTTP_STATUS_LINE.matchEntire(statusLine)
            ?: throw IOException("Некорректная строка HTTP-статуса")
        return match.groupValues[1].toInt()
    }

    internal fun readHttpStatus(socket: Socket, input: InputStream, deadline: Long): Int =
        readHttpResponse(socket, input, deadline).status

    internal fun readHttpResponse(socket: Socket, input: InputStream, deadline: Long): RouteProxyProbe.HttpResponse {
        val status = parseHttpStatusCode(readHttpLine(socket, input, deadline))
        var headerBytes = 0
        val headers = linkedMapOf<String, String>()
        repeat(MAX_HTTP_HEADERS) {
            val line = readHttpLine(socket, input, deadline)
            headerBytes += line.length + 2
            if (headerBytes > MAX_HTTP_HEADER_BYTES) throw IOException("Слишком длинные HTTP-заголовки")
            if (line.isEmpty()) return RouteProxyProbe.HttpResponse(status, headers)
            val separator = line.indexOf(':')
            if (separator > 0) {
                headers[line.substring(0, separator).trim().lowercase()] = line.substring(separator + 1).trim()
            }
        }
        throw IOException("Слишком много HTTP-заголовков")
    }

    internal fun readExact(input: InputStream, count: Int): ByteArray {
        val result = ByteArray(count)
        var offset = 0
        while (offset < count) {
            val read = input.read(result, offset, count - offset)
            if (read < 0) throw IOException("SOCKS5 соединение закрыто до ответа")
            offset += read
        }
        return result
    }

    internal fun readHttpLine(socket: Socket, input: InputStream, deadline: Long): String {
        socket.soTimeout = remainingTimeout(deadline)
        val line = StringBuilder()
        repeat(MAX_HTTP_LINE_BYTES) {
            when (val value = input.read()) {
                -1 -> throw IOException("HTTP-соединение закрыто до ответа")
                '\n'.code -> return line.toString()
                '\r'.code -> Unit
                else -> line.append(value.toChar())
            }
        }
        throw IOException("Слишком длинная строка HTTP")
    }

    internal fun remainingTimeout(deadline: Long): Int {
        val remaining = deadline - SystemClock.elapsedRealtime()
        if (remaining <= 0) throw SocketTimeoutException("Проверка маршрута превысила 10 секунд")
        return remaining.coerceAtMost(Int.MAX_VALUE.toLong()).toInt()
    }

    internal fun validateDownloadContentType(contentType: String?) {
        if (contentType?.substringBefore(';')?.trim()?.equals("application/octet-stream", ignoreCase = true) != true) {
            throw IOException("Download endpoint returned an unexpected Content-Type")
        }
    }

    internal fun isPrematureDownloadEof(received: Long, contentLength: Long?, maximumBytes: Long): Boolean =
        contentLength != null && received < contentLength && received < maximumBytes

    internal fun remainingSystemDownloadReadTimeoutMillis(
        now: Long,
        sampleDeadline: Long,
        totalDeadline: Long,
    ): Int? = (minOf(sampleDeadline, totalDeadline) - now)
        .takeIf { it > 0L }
        ?.coerceAtMost(Int.MAX_VALUE.toLong())
        ?.toInt()

    internal fun isSystemDownloadTransferActive(
        transferActive: () -> Boolean,
        isInterrupted: () -> Boolean,
    ): Boolean = transferActive() && !isInterrupted()

}
