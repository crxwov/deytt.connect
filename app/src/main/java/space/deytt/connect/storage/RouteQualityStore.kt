package space.deytt.connect

import android.content.Context
import org.json.JSONObject
import java.security.MessageDigest

/** Last successful measurements bound to the session and route configuration. */
object RouteQualityStore {
    private const val MAX_AGE_MS = 15 * 60 * 1_000L

    internal fun configurationFingerprint(configuration: String): String = digest(runCatching {
        JSONObject(configuration).apply {
            optJSONObject("route")?.remove("final")
            optJSONObject("dns")?.optJSONArray("servers")?.let { servers ->
                for (index in 0 until servers.length()) {
                    servers.optJSONObject(index)
                        ?.takeIf { it.optString("tag") != "local-dns" }
                        ?.remove("detour")
                }
            }
        }.toString()
    }.getOrDefault(configuration))

    internal fun configurationKey(context: Context, route: DeyttRoute, profileFingerprint: String): String {
        val routeConfiguration = when (route.engine) {
            TunnelEngine.AMNEZIAWG -> AwgProfileStore(context).read(route.id).orEmpty()
            TunnelEngine.OPENFLUX -> OpenFluxProfileStore(context).profiles(context)
                .firstOrNull { it.id == route.id }?.nativeJson().orEmpty()
            else -> ""
        }
        return configurationKey(route, profileFingerprint, routeConfiguration)
    }

    internal fun configurationKeys(
        context: Context,
        routes: List<DeyttRoute>,
        profileFingerprint: String,
    ): Map<String, String> {
        val awg by lazy { AwgProfileStore(context).profiles().associateBy(AwgProfile::id) }
        val openFlux by lazy { OpenFluxProfileStore(context).profiles(context).associateBy { it.id } }
        return routes.associate { route ->
            val routeConfiguration = when (route.engine) {
                TunnelEngine.AMNEZIAWG -> awg[route.id]?.config.orEmpty()
                TunnelEngine.OPENFLUX -> openFlux[route.id]?.nativeJson().orEmpty()
                else -> ""
            }
            route.id to configurationKey(route, profileFingerprint, routeConfiguration)
        }
    }

    private fun configurationKey(route: DeyttRoute, profileFingerprint: String, routeConfiguration: String): String =
        digest("${route.id}\u0000${route.configTag}\u0000$profileFingerprint\u0000${digest(routeConfiguration)}")

    internal fun cacheKey(routeId: String, configurationKey: String, sessionKey: String): String =
        "metric:${digest("$routeId\u0000$configurationKey\u0000$sessionKey")}"

    internal fun merge(existing: RouteProbeSample?, update: RouteProbeSample): RouteProbeSample = RouteProbeSample(
        routeId = update.routeId,
        latencyMillis = update.latencyMillis?.takeIf(RouteProbeStatistics::isValidLatencyMillis)
            ?: existing?.latencyMillis?.takeIf(RouteProbeStatistics::isValidLatencyMillis),
        downloadBytesPerSecond = update.downloadBytesPerSecond?.takeIf { it > 0L }
            ?: existing?.downloadBytesPerSecond?.takeIf { it > 0L },
    )

    fun write(context: Context, sample: RouteProbeSample, configurationKey: String) {
        val latency = sample.latencyMillis?.takeIf(RouteProbeStatistics::isValidLatencyMillis)
        val speed = sample.downloadBytesPerSecond?.takeIf { it > 0L }
        if (latency == null && speed == null) return
        val existing = read(context, sample.routeId, configurationKey)
        val merged = merge(existing, sample)
        val prefix = cacheKey(sample.routeId, configurationKey, sessionFingerprint(context))
        val prefs = context.getSharedPreferences("route_quality", Context.MODE_PRIVATE).edit()
        val now = System.currentTimeMillis()
        if (latency != null) prefs.putLong("$prefix:latency", merged.latencyMillis!!)
            .putLong("$prefix:latency_time", now)
        if (speed != null) prefs.putLong("$prefix:speed", merged.downloadBytesPerSecond!!)
            .putLong("$prefix:speed_time", now)
        prefs.apply()
    }

    fun writeLatency(context: Context, routeId: String, latency: Long, configurationKey: String) =
        write(context, RouteProbeSample(routeId, latency, null), configurationKey)

    fun writeSpeed(context: Context, routeId: String, bytesPerSecond: Long, configurationKey: String) =
        write(context, RouteProbeSample(routeId, null, bytesPerSecond), configurationKey)

    fun read(context: Context, routeId: String, configurationKey: String, freshOnly: Boolean = false): RouteProbeSample? {
        val prefs = context.getSharedPreferences("route_quality", Context.MODE_PRIVATE)
        return readSample(prefs, routeId, cacheKey(routeId, configurationKey, sessionFingerprint(context)), freshOnly)
    }

    internal fun readAll(context: Context, keys: Map<String, String>, freshOnly: Boolean = false): Map<String, RouteProbeSample> {
        if (keys.isEmpty()) return emptyMap()
        val prefs = context.getSharedPreferences("route_quality", Context.MODE_PRIVATE)
        val session = sessionFingerprint(context)
        return buildMap {
            keys.forEach { (routeId, key) ->
                readSample(prefs, routeId, cacheKey(routeId, key, session), freshOnly)?.let { put(routeId, it) }
            }
        }
    }

    private fun readSample(
        prefs: android.content.SharedPreferences,
        routeId: String,
        prefix: String,
        freshOnly: Boolean,
    ): RouteProbeSample? {
        val now = System.currentTimeMillis()
        fun value(valueKey: String, timeKey: String): Long? {
            val age = now - prefs.getLong("$prefix:$timeKey", 0L)
            return prefs.getLong("$prefix:$valueKey", -1L).takeIf { !freshOnly || age in 0..MAX_AGE_MS }
        }
        val latency = value("latency", "latency_time")?.takeIf(RouteProbeStatistics::isValidLatencyMillis)
        val speed = value("speed", "speed_time")?.takeIf { it > 0L }
        return if (latency != null || speed != null) RouteProbeSample(routeId, latency, speed) else null
    }

    private fun sessionFingerprint(context: Context): String = digest(TelegramSessionStore.read(context).orEmpty())

    private const val HEX = "0123456789abcdef"

    private fun digest(value: String): String {
        val bytes = MessageDigest.getInstance("SHA-256").digest(value.toByteArray(Charsets.UTF_8))
        return buildString(bytes.size * 2) {
            for (byte in bytes) {
                val unsigned = byte.toInt() and 0xff
                append(HEX[unsigned ushr 4])
                append(HEX[unsigned and 0xf])
            }
        }
    }
}
