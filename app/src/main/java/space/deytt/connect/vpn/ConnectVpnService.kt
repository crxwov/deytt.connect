package space.deytt.connect

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.BroadcastReceiver
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.ServiceConnection
import android.graphics.drawable.Icon
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.net.VpnService
import android.os.Build
import android.os.IBinder
import android.os.ParcelFileDescriptor
import android.os.PowerManager
import android.util.Log
import io.nekohasekai.libbox.BridgeOptions
import io.nekohasekai.libbox.BridgeSession
import io.nekohasekai.libbox.CommandServer
import io.nekohasekai.libbox.CommandServerHandler
import io.nekohasekai.libbox.CommandClient
import io.nekohasekai.libbox.CommandClientHandler
import io.nekohasekai.libbox.ConnectionOwner
import io.nekohasekai.libbox.ConnectionEvents
import io.nekohasekai.libbox.InterfaceUpdateListener
import io.nekohasekai.libbox.Libbox
import io.nekohasekai.libbox.LogIterator
import io.nekohasekai.libbox.LocalDNSTransport
import io.nekohasekai.libbox.NeighborEntryIterator
import io.nekohasekai.libbox.NeighborUpdateListener
import io.nekohasekai.libbox.NetworkInterfaceIterator
import io.nekohasekai.libbox.OutboundGroupIterator
import io.nekohasekai.libbox.OutboundGroupItemIterator
import io.nekohasekai.libbox.Notification as LibboxNotification
import io.nekohasekai.libbox.OverrideOptions
import io.nekohasekai.libbox.PlatformInterface
import io.nekohasekai.libbox.PlatformUser
import io.nekohasekai.libbox.RoutePrefixIterator
import io.nekohasekai.libbox.SetupOptions
import io.nekohasekai.libbox.StatusMessage
import io.nekohasekai.libbox.ShellSession
import io.nekohasekai.libbox.StringIterator
import io.nekohasekai.libbox.SystemProxyStatus
import io.nekohasekai.libbox.TunOptions
import io.nekohasekai.libbox.WIFIState
import java.net.URL
import java.net.Inet4Address
import java.net.InetAddress
import java.io.File
import java.util.concurrent.Executors
import java.util.concurrent.ExecutorCompletionService
import java.util.concurrent.ExecutorService
import java.util.concurrent.Future
import java.util.concurrent.ScheduledFuture
import java.util.concurrent.ScheduledThreadPoolExecutor
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicLong
import javax.net.ssl.HttpsURLConnection
import org.amnezia.awg.config.Config
import space.deytt.awg.AwgProxyBackend
import space.deytt.connect.storage.L3apProfileStore
import space.deytt.openflux.OpenFluxProxyBackend
import java.io.BufferedReader
import java.io.StringReader
import java.util.UUID


open class ConnectVpnService : VpnService(), CommandServerHandler, PlatformInterface {
    companion object {
        const val ACTION_START = "space.deytt.connect.action.START"
        const val ACTION_STOP = "space.deytt.connect.action.STOP"
        const val ACTION_RECOVER = "space.deytt.connect.action.RECOVER"
        const val ACTION_ROUTE_PROBE = "space.deytt.connect.action.ROUTE_PROBE"
        const val ACTION_CANCEL_ROUTE_PROBE = "space.deytt.connect.action.CANCEL_ROUTE_PROBE"
        const val ACTION_RESTORE_NOTIFICATION = "space.deytt.connect.action.RESTORE_NOTIFICATION"
        const val ACTION_STATUS = "space.deytt.connect.action.STATUS"
        const val ACTION_ACTIVE_ROUTE = "space.deytt.connect.action.ACTIVE_ROUTE"
        const val EXTRA_ACTIVE_ROUTE_KEY = "active_route_key"
        const val EXTRA_ACTIVE_EXIT_COUNTRY = "active_exit_country"
        const val EXTRA_ACTIVE_OUTBOUND_TAG = "active_outbound_tag"
        const val EXTRA_STATUS = "status"
        const val EXTRA_ERROR = "error"
        private const val CHANNEL_ID = "vpn"
        private const val NOTIFICATION_ID = 42
        private const val TAG = "deytt-connect"
        private const val MAX_CARRIER_DNS_SERVERS = 4
        private const val MAX_PARALLEL_LATENCY_PROBES = 12
        private val FALLBACK_CARRIER_DNS = arrayOf("1.1.1.1", "8.8.8.8")
        private const val CANARY_TIMEOUT_MILLIS = 6_000
        private const val CANARY_BUDGET_MILLIS = 18_000L
        private const val HEALTH_TUN_TIMEOUT_MILLIS = 4_000
        private const val HEALTH_TUN_BUDGET_MILLIS = 12_000L
        private const val HEALTH_INTERVAL_SECONDS = 600L
        private const val SCREEN_ON_HEALTH_DELAY_SECONDS = 30L
        private const val HEALTH_RECHECK_SECONDS = 10L
        private const val HEALTH_FAILURE_THRESHOLD = 3
        private const val HEALTH_MAX_RETRY_SECONDS = 300L
        private const val AUTO_ROUTE_SNAPSHOT_RETRIES = 5
        private const val NETWORK_CHANGE_SETTLE_SECONDS = 2L
        const val STATE_PREFS = "vpn_state"
        const val STATE_STATUS = "status"
        const val STATE_ERROR = "error"
        const val STATE_PHASE = "phase"

        @Volatile
        private var libboxSetup = false

        @Volatile
        private var runtimeRunning = false

        @Volatile private var verifiedTunnel: Network? = null
        @Volatile internal var uplinkGeneration = 0L
            private set
        @Volatile internal var verifiedRouteId: String? = null
            private set

        internal fun measurementNetwork(context: Context): Network? {
            if (runtimeRunning) return verifiedTunnel
            if (!AwgTunnelController.isRunning()) return null
            val manager = context.getSystemService(ConnectivityManager::class.java)
            val network = manager.activeNetwork ?: return null
            val capabilities = manager.getNetworkCapabilities(network) ?: return null
            return network.takeIf {
                capabilities.hasTransport(NetworkCapabilities.TRANSPORT_VPN) &&
                    (Build.VERSION.SDK_INT < Build.VERSION_CODES.R || capabilities.ownerUid == context.applicationInfo.uid)
            }
        }

        @Volatile
        private var routeProbeRunning = false

        fun isRunning(): Boolean = runtimeRunning
        fun isRouteProbeRunning(): Boolean = routeProbeRunning

        fun activeAutoOutboundTag(context: Context): String? {
            if (!runtimeRunning) return null
            val appContext = context.applicationContext
            if (VpnStateStore(appContext).read().phase != VpnPhase.CONNECTED) return null
            return appContext.getSharedPreferences(STATE_PREFS, Context.MODE_PRIVATE)
                .getString(EXTRA_ACTIVE_OUTBOUND_TAG, null)
                ?.trim()
                ?.takeIf(String::isNotEmpty)
        }
    }

    internal val executor = ScheduledThreadPoolExecutor(1).apply {
        setExecuteExistingDelayedTasksAfterShutdownPolicy(false)
        setRemoveOnCancelPolicy(true)
    }
    internal var healthSession: RouteProbeSession? = null
    internal var healthCheck: ScheduledFuture<*>? = null
    @Volatile private var monitoredRoute: SelectedRoute? = null
    @Volatile private var appUsesTunnel = true
    internal var healthFailures = 0
    internal var healthRetrySeconds = HEALTH_RECHECK_SECONDS
    @Volatile private var lastHealthSuccessAt = 0L
    internal var powerStateReceiver: BroadcastReceiver? = null
    internal val openFluxExecutor = Executors.newSingleThreadExecutor()
    internal val openFluxLeaseExecutor = Executors.newSingleThreadExecutor()
    internal val canaryTimeoutExecutor = Executors.newSingleThreadScheduledExecutor()
    internal var openFluxMonitor: Future<*>? = null
    internal var commandServer: CommandServer? = null
    internal var commandClient: CommandClient? = null
    internal var tunnel: ParcelFileDescriptor? = null
    internal var awgProxy: AwgProxyBackend? = null
    internal val probeAwgProxies = java.util.Collections.synchronizedList(mutableListOf<AwgProxyBackend>())
    internal val probeL3apSessionIds = java.util.Collections.synchronizedList(mutableListOf<String>())
    internal var openFluxProxy: OpenFluxProxyBackend? = null
    internal var openFluxExpiry: Long? = null
    internal var l3apConnection: ServiceConnection? = null
    @Volatile internal var l3apRunning = false
    @Volatile private var activeCanary: HttpsURLConnection? = null
    @Volatile private var previousVpnNetworks: Set<Pair<Network, String>> = emptySet()
    internal var activeRuntimeConfig: String? = null
    @Volatile private var started = false
    internal var routeProbeOnly = false
    @Volatile private var activeRouteProbeRequestId: String? = null
    internal var notificationText = "Запуск deytt./connect"
    internal var notificationChannelCreated = false
    internal var lastActiveAutoRoute: ActiveRouteSelection? = null
    internal val operation = AtomicLong(0)
    internal var xrayConnection: ServiceConnection? = null

    @Volatile private var probeWorkers: ExecutorService? = null
    @Volatile private var routeProbeCancellation: RouteProbeCancellation? = null
    internal var wakeLock: PowerManager.WakeLock? = null
    internal val networkBridge by lazy {
        AndroidNetworkBridge(this) { network ->
            applyUnderlyingNetworks(network)
            val operationId = operation.get()
            val selected = monitoredRoute
            if (selected != null && runtimeRunning && !executor.isShutdown) runCatching {
                executor.execute {
                    if (operation.get() != operationId || selected !== monitoredRoute || !runtimeRunning) return@execute
                    uplinkGeneration++
                    lastHealthSuccessAt = 0L
                    healthFailures = 0
                    if (selected.engine == TunnelEngine.L3AP) {
                        L3apTunnelController.triggerReprobe(this@ConnectVpnService)
                    }
                    val power = getSystemService(PowerManager::class.java)
                    if (power.isInteractive && !power.isDeviceIdleMode) {
                        scheduleHealthCheck(operationId, selected, NETWORK_CHANGE_SETTLE_SECONDS)
                    }
                }
            }
        }
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (BuildConfig.DEBUG && intent?.action == ACTION_START) {
            intent.getStringExtra("debug_l3ap_profile_json")?.takeIf { it.isNotBlank() }?.let { json ->
                L3apProfileStore.save(this, json)
                SelectedRouteStore(this).save(
                    DeyttRoute(
                        "l3ap:FI",
                        "FI",
                        RouteCatalog.countryName("FI"),
                        RouteCatalog.flag("FI"),
                        RouteProtocol.L3AP,
                        TunnelEngine.L3AP,
                        "l3ap:FI",
                        profileName = "fi · l3ap/2",
                        transportLabel = "l3ap/2",
                    ),
                )
            }
        }
        if (intent?.action == ACTION_START && intent.getBooleanExtra("local_measure", false) != true && LocalStrategyProbe.running) {
            operation.incrementAndGet()
            stopTunnel()
        }
        if (intent?.action == ACTION_RESTORE_NOTIFICATION) {
            if (started && (runtimeRunning || routeProbeOnly)) startForegroundCompat(notificationText)
            return if (runtimeRunning && !LocalStrategyProbe.running) START_STICKY else START_NOT_STICKY
        }
        if (intent?.action == ACTION_ROUTE_PROBE) {
            if (!started && !runtimeRunning) {
                try {
                    startForegroundCompat("Подготавливаем проверку маршрутов")
                } catch (error: Throwable) {
                    Log.e(TAG, "Unable to enter foreground for route probe", error)
                    sendRouteProbeResult(
                        intent.getStringExtra(RouteProbeClient.EXTRA_REQUEST_ID).orEmpty(),
                        "",
                        null,
                        "Не удалось запустить системный сервис проверки маршрутов",
                        complete = true,
                    )
                    stopSelf(startId)
                    return START_NOT_STICKY
                }
            }
            beginRouteProbe(intent, startId)
            return if (runtimeRunning && !LocalStrategyProbe.running) START_STICKY else START_NOT_STICKY
        }
        if (intent?.action == ACTION_CANCEL_ROUTE_PROBE) {
            val requestId = intent.getStringExtra(RouteProbeClient.EXTRA_REQUEST_ID)
            if (routeProbeOnly && requestId == activeRouteProbeRequestId) {
                cancelRouteProbe()
            } else {
                if (!requestId.isNullOrBlank()) {
                    sendRouteProbeResult(requestId, "", null, null, complete = true, stage = "cancelled")
                }
                if (!started) stopSelf(startId)
            }
            return if (runtimeRunning && !LocalStrategyProbe.running) START_STICKY else START_NOT_STICKY
        }
        if (intent?.action == ACTION_STOP) {
            if (routeProbeOnly) {
                cancelRouteProbe()
                return START_NOT_STICKY
            }
            VpnRecoveryReceiver.disable(this)
            operation.incrementAndGet()
            L3apTunnelController.cancelPendingStart()
            L3apTunnelController.stop(this)
            publishStatus(VpnPhase.STOPPING, "Отключаем соединение…")
            executor.execute {
                stopTunnel()
                stopSelf()
            }
            return START_NOT_STICKY
        }
        if (intent?.action == ACTION_RECOVER && !VpnRecoveryReceiver.enabled(this)) {
            if (!started) {
                val enteredForeground = runCatching { startForegroundCompat("Отключение…") }
                    .onFailure { Log.w(TAG, "Unable to enter foreground while stopping recovery", it) }
                    .isSuccess
                if (enteredForeground) runCatching { stopForegroundCompat() }
                stopSelf(startId)
            }
            return if (runtimeRunning) START_STICKY else START_NOT_STICKY
        }
        if (!started) {
            val localMeasure = intent?.getBooleanExtra("local_measure", false) == true
            val recovering = intent?.action == ACTION_RECOVER || (intent == null && VpnRecoveryReceiver.enabled(this))
            if (recovering && !VpnRecoveryReceiver.recordAttempt(this)) {
                val enteredForeground = runCatching { startForegroundCompat("Восстановление остановлено") }.isSuccess
                if (enteredForeground) runCatching { stopForegroundCompat() }
                publishStatus(VpnPhase.ERROR, "Ошибка запуска соединения", "Автовосстановление остановлено после нескольких сбоев")
                stopSelf(startId)
                return START_NOT_STICKY
            }
            started = true
            runtimeRunning = true
            acquireWakeLock()
            val operationId = operation.incrementAndGet()
            try {
                startForegroundCompat("Запуск deytt./connect")
                publishStatus(VpnPhase.STARTING, "Запускаем соединение…")
                if (localMeasure) LocalStrategyProbe.prepare() else if (!recovering) VpnRecoveryReceiver.enable(this)
                executor.execute {
                    if (localMeasure) {
                        runCatching { measureLocalStrategies(operationId) }
                    } else if (recovering) {
                        val selected = SelectedRouteStore(this).read()
                        try {
                            startTunnel(operationId, recoveryRoute = selected)
                        } catch (error: Exception) {
                            if (operation.get() == operationId && runtimeRunning) {
                                releaseWakeLock()
                                reportRecovery("Восстанавливаем соединение…")
                                scheduleHealthCheck(operationId, selected, HEALTH_RECHECK_SECONDS)
                            }
                        }
                    } else startTunnel(operationId)
                }
            } catch (error: Throwable) {
                Log.e(TAG, "Unable to enter foreground", error)
                publishFailure(error)
                started = false
                runtimeRunning = false
                releaseWakeLock()
                VpnRecoveryReceiver.disable(this)
                stopForegroundCompat()
                stopSelf()
            }
        }
        return if (runtimeRunning && !LocalStrategyProbe.running) START_STICKY else START_NOT_STICKY
    }

    override fun onBind(intent: Intent): IBinder? = super.onBind(intent)

    override fun onTaskRemoved(rootIntent: Intent?) {
        if (!started && !runtimeRunning && !routeProbeOnly) {
            stopSelf()
        }
        super.onTaskRemoved(rootIntent)
    }

    override fun onDestroy() {
        unregisterPowerStateReceiver()
        operation.incrementAndGet()
        val probing = this is RouteProbeVpnService || routeProbeOnly
        if (probing) {
            routeProbeCancellation?.cancel()
            probeWorkers?.shutdownNow()
            activeRouteProbeRequestId?.let { requestId ->
                sendRouteProbeResult(requestId, "", null, null, complete = true, stage = "cancelled")
                activeRouteProbeRequestId = null
            }
        } else {
            L3apTunnelController.cancelPendingStart()
            L3apTunnelController.stop(this)
            if (!executor.isShutdown) {
                executor.execute {
                    stopTunnel()
                    openFluxExecutor.shutdownNow()
                    openFluxLeaseExecutor.shutdownNow()
                    canaryTimeoutExecutor.shutdownNow()
                }
            }
        }
        probeWorkers?.shutdownNow()
        if (probing) {
            openFluxExecutor.shutdownNow()
            openFluxLeaseExecutor.shutdownNow()
            canaryTimeoutExecutor.shutdownNow()
        }
        executor.shutdown()
        super.onDestroy()
    }

    internal fun runRouteProbe(
        requestId: String,
        config: String,
        routeTags: List<String>,
        awgRouteIds: List<String>,
        l3apRouteTags: List<String>,
        method: RouteProbeMethod,
        token: String,
        measurePing: Boolean,
        operationId: Long,
        startId: Int,
        requestStartedAt: Long,
        cancellation: RouteProbeCancellation,
    ) {
        var stage = "profile validation"
        var probeXrayStarted = false
        val allTags = (routeTags + awgRouteIds + l3apRouteTags).distinct()
        try {
            val sessions = linkedMapOf<String, RouteProbeSession>()
            val distinctLibboxTags = routeTags.distinct()
            if (distinctLibboxTags.isNotEmpty()) {
                reportRouteProbeStage(requestId, "startup_profile_validation", requestStartedAt)
                ProfileValidator.validate(config)
                val xrayRoutes = runCatching {
                    XrayRouteProfile.prepare(config, onlyTags = distinctLibboxTags.toSet(), resolve = ::resolveXrayHost)
                }.onFailure { error ->
                    Log.w(TAG, "Route probe xray setup skipped (${probeFailureKind(error)})")
                }.getOrNull()
                if (xrayRoutes != null) {
                    if (operation.get() != operationId || !routeProbeOnly) return
                    CdnLteXrayController.start(this, xrayRoutes.xray, probe = true)
                    probeXrayStarted = true
                }
                stage = "loopback proxy setup"
                val libboxSessions = linkedMapOf<String, RouteProbeSession>()
                distinctLibboxTags.forEach { tag ->
                    var session = RouteProxyProbe.newSession()
                    while (libboxSessions.values.any { it.port == session.port }) session = RouteProxyProbe.newSession()
                    libboxSessions[tag] = session
                }
                if (operation.get() != operationId || !routeProbeOnly) return
                stage = "libbox setup"
                reportRouteProbeStage(requestId, "startup_libbox_setup", requestStartedAt)
                setupLibbox()
                reportRouteProbeStage(requestId, "startup_libbox_ready", requestStartedAt)
                stage = "command server start"
                reportRouteProbeStage(requestId, "startup_command_server_start", requestStartedAt)
                val server = CommandServer(this, this)
                commandServer = server
                server.start()
                reportRouteProbeStage(requestId, "startup_command_server_ready", requestStartedAt)
                if (operation.get() != operationId || !routeProbeOnly) return
                stage = "batch routes setup"
                reportRouteProbeStage(requestId, "startup_batch_routes_setup", requestStartedAt)
                server.startOrReloadService(
                    RuntimeProfile.forProbes(xrayRoutes?.profile ?: config, runtimeCachePath(), libboxSessions),
                    OverrideOptions().apply { autoRedirect = false },
                )
                reportRouteProbeStage(requestId, "startup_batch_routes_ready", requestStartedAt)
                sessions.putAll(libboxSessions)
            }
            val distinctAwgIds = awgRouteIds.distinct()
            if (distinctAwgIds.isNotEmpty()) {
                stage = "awg proxy setup"
                val awgStore = AwgProfileStore(this)
                distinctAwgIds.forEach { awgId ->
                    if (operation.get() != operationId || !routeProbeOnly) return
                    runCatching {
                        val raw = awgStore.read(awgId)
                            ?: throw IllegalStateException("Профиль AmneziaWG не найден")
                        val parsed = Config.parse(BufferedReader(StringReader(raw)))
                        val awgUserspace = AwgProfileStore.resolveUserspaceEndpoints(parsed, ::resolveXrayHost)
                        val local = parsed.`interface`
                        val addresses = local.addresses.mapNotNull { it.address.hostAddress }.toTypedArray()
                        val dns = local.dnsServers.mapNotNull { it.hostAddress }
                            .ifEmpty { FALLBACK_CARRIER_DNS.toList() }
                            .toTypedArray()
                        val username = UUID.randomUUID().toString()
                        val password = UUID.randomUUID().toString()
                        val proxy = AwgProxyBackend.start(
                            awgUserspace,
                            addresses,
                            dns,
                            local.mtu.orElse(1280),
                            username,
                            password,
                        ) { fd ->
                            val protected = this@ConnectVpnService.protect(fd)
                            runCatching { networkBridge.bindSocketToUnderlying(fd) }
                            protected
                        }
                        probeAwgProxies.add(proxy)
                        sessions[awgId] = RouteProbeSession(proxy.port, username, password, socks5 = true)
                    }.onFailure { error ->
                        Log.w(TAG, "AWG proxy setup failed for ${safeRouteLogLabel(awgId)} (${probeFailureKind(error)})")
                        if (operation.get() == operationId && routeProbeOnly) {
                            sendRouteProbeResult(requestId, awgId, null, routeProbeError(error), stage = "failed")
                        }
                    }
                }
            }
            val distinctL3apTags = l3apRouteTags.distinct()
            if (distinctL3apTags.isNotEmpty()) {
                stage = "l3ap proxy setup"
                val subL3ap = L3apProfileStore.parseSubscriptionRoutes(config)
                val fallbackL3ap = if (subL3ap.isEmpty()) L3apProfileStore.load(this) else null
                distinctL3apTags.forEach { l3Tag ->
                    if (operation.get() != operationId || !routeProbeOnly) return
                    runCatching {
                        val profileJson = subL3ap[l3Tag] ?: fallbackL3ap
                            ?: throw IllegalStateException("Профиль l3ap/2 не найден")
                        val resolvedProfileJson = L3apProfileStore.resolveEndpoints(profileJson, ::resolveXrayHost)
                        val username = UUID.randomUUID().toString()
                        val password = UUID.randomUUID().toString()
                        val sessionId = "probe-${UUID.randomUUID()}"
                        val protector = createL3apProtector(bindUnderlying = true)
                        probeL3apSessionIds.add(sessionId)
                        val port = L3apTunnelController.startProbe(this, sessionId, resolvedProfileJson, username, password, protector)
                        sessions[l3Tag] = RouteProbeSession(port, username, password, socks5 = true)
                    }.onFailure { error ->
                        Log.w(TAG, "L3AP proxy setup failed for ${safeRouteLogLabel(l3Tag)} (${probeFailureKind(error)})")
                        if (operation.get() == operationId && routeProbeOnly) {
                            sendRouteProbeResult(requestId, l3Tag, null, routeProbeError(error), stage = "failed")
                        }
                    }
                }
            }
            if (sessions.isEmpty() || operation.get() != operationId || !routeProbeOnly) return
            val latencies = linkedMapOf<String, Long>()
            val speedTargets = if (measurePing) {
                val workers = Executors.newFixedThreadPool(minOf(MAX_PARALLEL_LATENCY_PROBES, sessions.size))
                probeWorkers = workers
                val completed = ExecutorCompletionService<Pair<String, Long?>>(workers)
                sessions.forEach { (tag, session) ->
                    completed.submit(java.util.concurrent.Callable {
                        if (operation.get() != operationId || !routeProbeOnly) return@Callable tag to null
                        try {
                            val elapsed = probeElapsed(requestStartedAt)
                            Log.i(TAG, "route_probe stage=latency_attempt elapsed_ms=$elapsed")
                            sendRouteProbeResult(requestId, tag, null, null, stage = "latency", elapsedMillis = elapsed)
                            val latency = RouteProxyProbe.measureProxy(
                                session,
                                method,
                                timeoutMillis = if (session.socks5) 6_000 else 3_000,
                                cancellation = cancellation,
                                sampleCount = 1,
                            ) { sampleIndex, sample ->
                                if (operation.get() == operationId && routeProbeOnly) {
                                    if (sample != null) {
                                        sendRouteProbeResult(
                                            requestId,
                                            tag,
                                            sample,
                                            null,
                                            stage = "latency_sample",
                                            sampleIndex = sampleIndex,
                                            elapsedMillis = probeElapsed(requestStartedAt),
                                        )
                                    } else {
                                        sendRouteProbeResult(
                                            requestId,
                                            tag,
                                            null,
                                            null,
                                            stage = "latency_retry",
                                            sampleIndex = sampleIndex,
                                            elapsedMillis = probeElapsed(requestStartedAt),
                                        )
                                    }
                                }
                            }
                            if (operation.get() == operationId && routeProbeOnly) {
                                sendRouteProbeResult(requestId, tag, latency, null,
                                    stage = if (token.isBlank()) "complete" else "waiting_download")
                            }
                            tag to latency
                        } catch (error: Throwable) {
                            if (operation.get() == operationId && routeProbeOnly) {
                                Log.w(TAG, "Route ${safeRouteLogLabel(tag)} latency probe failed (${probeFailureKind(error)})")
                                sendRouteProbeResult(requestId, tag, null, routeProbeError(error), stage = "failed")
                            }
                            tag to null
                        }
                    })
                }
                repeat(sessions.size) {
                    val resultDeadline = android.os.SystemClock.elapsedRealtime() +
                        if (sessions.values.any { it.socks5 }) 7_500L else 4_500L
                    var result: java.util.concurrent.Future<Pair<String, Long?>>? = null
                    while (result == null) {
                        if (operation.get() != operationId || !routeProbeOnly) return
                        val remaining = resultDeadline - android.os.SystemClock.elapsedRealtime()
                        if (remaining <= 0L) throw java.net.SocketTimeoutException("Diagnostic batch timed out")
                        result = completed.poll(minOf(remaining, 200L), TimeUnit.MILLISECONDS)
                    }
                    val (tag, latency) = result.get()
                    if (latency != null) latencies[tag] = latency
                }
                workers.shutdownNow()
                probeWorkers = null
                latencies.keys.toList()
            } else {
                sessions.keys.toList()
            }
            // Latencies run in parallel, but downloads stay serial: simultaneous
            // bandwidth samples would measure contention rather than each route.
            if (token.isNotBlank()) speedTargets.forEach { tag ->
                val latency = latencies[tag]
                if (operation.get() != operationId || !routeProbeOnly) return@forEach
                try {
                    sendRouteProbeResult(requestId, tag, latency, null, stage = "download")
                    val speed = RouteProxyProbe.measureDownload(sessions.getValue(tag), token, cancellation = cancellation) { bytesPerSecond ->
                        if (operation.get() == operationId && routeProbeOnly) {
                            sendRouteProbeResult(
                                requestId,
                                tag,
                                latency,
                                null,
                                stage = "download_progress",
                                bytesPerSecond = bytesPerSecond,
                            )
                        }
                    }
                    if (operation.get() == operationId && routeProbeOnly) {
                        sendRouteProbeResult(requestId, tag, latency, null, stage = "complete", bytesPerSecond = speed)
                    }
                } catch (error: Throwable) {
                    if (operation.get() == operationId && routeProbeOnly) {
                        Log.w(TAG, "Route ${safeRouteLogLabel(tag)} download probe failed (${probeFailureKind(error)})")
                        sendRouteProbeResult(requestId, tag, latency, routeProbeError(error, speedProbe = true), stage = "failed")
                    }
                }
            }
        } catch (error: Throwable) {
            if (operation.get() == operationId) {
                Log.w(TAG, "Route proxy probe failed at $stage (${probeFailureKind(error)})")
                val detail = error.message?.takeIf(String::isNotBlank)?.let { " · $it" }.orEmpty()
                val message = if (stage == "batch routes setup" || stage == "command server start" || stage == "libbox setup")
                    "Сбой запуска ядра$detail" else routeProbeError(error)
                allTags.forEach { tag -> sendRouteProbeResult(requestId, tag, null, message) }
            }
        } finally {
            probeWorkers?.shutdownNow()
            probeWorkers = null
            cancellation.cancel()
            closeRouteProbeCore()
            if (probeXrayStarted) CdnLteXrayController.stop(this, probe = true)
            if (activeRouteProbeRequestId == requestId) {
                val isCancelled = operation.get() != operationId
                started = false
                routeProbeOnly = false
                routeProbeRunning = false
                routeProbeCancellation = null
                sendRouteProbeResult(
                    requestId, "", null, null, complete = true,
                    stage = if (isCancelled) "cancelled" else null,
                )
                stopForegroundCompat()
                stopSelf()
            }
        }
    }

    internal fun sendRouteProbeResult(
        requestId: String,
        routeTag: String,
        milliseconds: Long?,
        error: String?,
        complete: Boolean = false,
        stage: String? = null,
        bytesPerSecond: Long? = null,
        sampleIndex: Int? = null,
        elapsedMillis: Long? = null,
    ) {
        if (complete) {
            if (activeRouteProbeRequestId == requestId) activeRouteProbeRequestId = null
            RouteProbeClient.clear(this, requestId)
        }
        val intent = Intent(RouteProbeClient.ACTION_RESULT)
            .setPackage(packageName)
            .putExtra(RouteProbeClient.EXTRA_REQUEST_ID, requestId)
            .putExtra(RouteProbeClient.EXTRA_ROUTE_TAG, routeTag)
            .putExtra(RouteProbeClient.EXTRA_COMPLETE, complete)
        if (milliseconds != null) intent.putExtra(RouteProbeClient.EXTRA_MILLISECONDS, milliseconds)
        if (!error.isNullOrBlank()) intent.putExtra(RouteProbeClient.EXTRA_ERROR, error)
        if (!stage.isNullOrBlank()) intent.putExtra(RouteProbeClient.EXTRA_STAGE, stage)
        if (bytesPerSecond != null) intent.putExtra(RouteProbeClient.EXTRA_BYTES_PER_SECOND, bytesPerSecond)
        if (sampleIndex != null) intent.putExtra(RouteProbeClient.EXTRA_SAMPLE_INDEX, sampleIndex)
        if (elapsedMillis != null) intent.putExtra(RouteProbeClient.EXTRA_ELAPSED_MILLIS, elapsedMillis)
        sendBroadcast(intent)
    }

    internal var localBypass: ByeDpiBackend? = null

    override fun onRevoke() {
        operation.incrementAndGet()
        if (routeProbeOnly) cancelRouteProbe()
        else {
            L3apTunnelController.cancelPendingStart()
            L3apTunnelController.stop(this)
            VpnRecoveryReceiver.disable(this)
            SubscriptionRefreshWorker.cancel(this)
            if (!executor.isShutdown) executor.execute { stopTunnel(); stopSelf() }
        }
        super.onRevoke()
    }

    // CommandServerHandler
    override fun connectSSHAgent(): Int = -1
    override fun getSystemProxyStatus(): SystemProxyStatus? = null
    @Synchronized
    override fun serviceReload() {
        val config = activeRuntimeConfig ?: return
        commandServer?.startOrReloadService(config, OverrideOptions().apply { autoRedirect = false })
    }
    override fun serviceStop() {
        if (routeProbeOnly) {
            runCatching { tunnel?.close() }
            tunnel = null
            return
        }
        operation.incrementAndGet()
        if (!executor.isShutdown) executor.execute { stopTunnel(); stopSelf() }
    }
    override fun setSystemProxyEnabled(enabled: Boolean) = Unit
    override fun triggerNativeCrash() = Unit
    override fun writeDebugMessage(message: String) {
        Log.d(TAG, message)
    }

    // PlatformInterface
    override fun autoDetectInterfaceControl(fd: Int) {
        if (this is RouteProbeVpnService) {
            networkBridge.bindSocketToUnderlying(fd)
        } else if (!protect(fd)) {
            error("Не удалось исключить core-соединение из VPN")
        }
    }

    override fun cancelNotification(identifier: String, typeID: Int) = Unit
    override fun checkPlatformShell() = Unit
    override fun clearDNSCache() = Unit
    override fun closeDefaultInterfaceMonitor(listener: InterfaceUpdateListener) =
        networkBridge.closeDefaultInterfaceMonitor(listener)
    override fun closeNeighborMonitor(listener: NeighborUpdateListener) = Unit
    override fun createBridge(options: BridgeOptions): BridgeSession = error("Android bridge не поддержан в MVP")
    override fun findConnectionOwner(
        ipProtocol: Int,
        sourceAddress: String,
        sourcePort: Int,
        destinationAddress: String,
        destinationPort: Int,
    ): ConnectionOwner {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.Q) error("Connection owner requires Android 10")
        val uid = getSystemService(ConnectivityManager::class.java).getConnectionOwnerUid(
            ipProtocol,
            java.net.InetSocketAddress(sourceAddress, sourcePort),
            java.net.InetSocketAddress(destinationAddress, destinationPort),
        )
        check(uid >= 0) { "Connection owner unavailable" }
        val packages = if (uid == applicationInfo.uid) listOf(packageName)
            else packageManager.getPackagesForUid(uid)?.toList().orEmpty()
        return ConnectionOwner().apply {
            userId = uid
            setAndroidPackageNames(StringListIterator(packages))
        }
    }

    override fun getInterfaces(): NetworkInterfaceIterator = networkBridge.interfaces()

    override fun includeAllNetworks(): Boolean = false
    override fun localDNSTransport(): LocalDNSTransport = networkBridge.localDnsTransport()
    override fun lookupSFTPServer(): String = error("SFTP не поддержан")
    override fun lookupUser(username: String): PlatformUser = error("Системные пользователи не поддержаны")
    override fun openShellSession(
        user: PlatformUser,
        command: String,
        environ: StringIterator,
        term: String,
        rows: Int,
        cols: Int,
    ): ShellSession = error("Shell не поддержан")

    override fun openTun(options: TunOptions): Int {
        check(!routeProbeOnly) { "Проверка маршрута не должна создавать Android TUN" }
        check(prepare(this) == null) { "Нет разрешения Android VPN" }
        val builder = Builder().setSession("deytt./connect").setMtu(options.getMTU())

        prefixIterator(options.getInet4Address()).forEach { (address, prefix) ->
            builder.addAddress(address, prefix)
        }
        prefixIterator(options.getInet6Address()).forEach { (address, prefix) ->
            builder.addAddress(address, prefix)
        }

        if (options.getAutoRoute()) {
            val ipv4Routes = prefixIterator(options.getInet4RouteAddress())
            if (ipv4Routes.isEmpty()) {
                builder.addRoute("0.0.0.0", 0)
            } else {
                ipv4Routes.forEach { (address, prefix) -> builder.addRoute(address, prefix) }
            }
            val ipv6Routes = prefixIterator(options.getInet6RouteAddress())
            if (ipv6Routes.isEmpty()) {
                builder.addRoute("::", 0)
            } else {
                ipv6Routes.forEach { (address, prefix) -> builder.addRoute(address, prefix) }
            }

            if (options.getDNSMode().getValue() != Libbox.DNSModeDisabled) {
                stringIterator(options.getDNSServerAddress()).forEach(builder::addDnsServer)
            }
            val splitStore = UserSplitTunnelStore(this)
            val appFilter = SplitTunnelProfile.androidAppFilter(
                stringIterator(options.getIncludePackage()).toList(),
                stringIterator(options.getExcludePackage()).toList(),
                if (SelectedRouteStore(this).read().engine == TunnelEngine.LOCAL) emptyList() else splitStore.readPackages(),
                if (SelectedRouteStore(this).read().engine == TunnelEngine.LOCAL) UserSplitTunnelStore.MODE_BYPASS else splitStore.readMode(),
            )
            appUsesTunnel = appFilter.allowed?.contains(packageName) ?: (packageName !in appFilter.disallowed)
            if (appFilter.allowed != null) {
                check(appFilter.allowed.isNotEmpty()) { "VPN app allow list is empty" }
                appFilter.allowed.forEach(builder::addAllowedApplication)
            } else appFilter.disallowed.forEach { packageName ->
                try {
                    builder.addDisallowedApplication(packageName)
                } catch (e: Throwable) {
                    Log.w(TAG, "Failed to exclude package $packageName", e)
                }
            }
        }

        val previousTunnel = tunnel
        val newTunnel = builder.establish() ?: error("Android не выдал TUN-интерфейс")
        tunnel = newTunnel
        runCatching { previousTunnel?.close() }
        applyUnderlyingNetworks(networkBridge.currentNetwork)
        return newTunnel.fd
    }

    override fun readSystemSSHHostKey(): String = error("SSH host key не поддержан")
    override fun readWIFIState(): WIFIState? = null
    override fun registerMyInterface(name: String) = Unit
    override fun sendNotification(notification: LibboxNotification) = Unit
    override fun startDefaultInterfaceMonitor(listener: InterfaceUpdateListener) =
        networkBridge.startDefaultInterfaceMonitor(listener)
    override fun startNeighborMonitor(listener: NeighborUpdateListener) = Unit
    override fun tailscaleHostname(): String = ""
    override fun underNetworkExtension(): Boolean = false
    override fun usePlatformAutoDetectInterfaceControl(): Boolean = true
    override fun usePlatformBridge(): Boolean = false
    override fun usePlatformShell(): Boolean = false
    override fun useProcFS(): Boolean = Build.VERSION.SDK_INT < Build.VERSION_CODES.Q

    internal fun formatConnectedNotificationText(autoRoute: ActiveRouteSelection? = lastActiveAutoRoute): String {
        val selected = SelectedRouteStore(this).read()
        return if (selected.id == "auto" || selected.protocol == RouteProtocol.AUTO) {
            val route = autoRoute ?: lastActiveAutoRoute
            if (route != null) {
                if (route.outboundTag == XrayRouteProfile.AUTO_TAG) return "✦ ./auto vless"
                val flag = RouteCatalog.flag(route.exitCountry)
                val country = route.routeKey.lowercase()
                val protocol = route.outboundTag.split(':').getOrNull(2)?.removePrefix("TRIAL_")?.lowercase()
                listOfNotNull("$flag ./auto $country", protocol).joinToString(" ")
            } else {
                "✦ ./auto"
            }
        } else {
            val flag = selected.flag.ifBlank { RouteCatalog.flag(selected.countryCode) }
            val country = selected.countryCode.lowercase()
            val protocol = selected.protocol.bypassNotificationLabel
            if (country.isNotBlank()) {
                "$flag ./$country $protocol"
            } else {
                "$flag ./$protocol"
            }
        }
    }

    internal fun applyUnderlyingNetworks(network: Network?) {
        try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.LOLLIPOP_MR1) {
                setUnderlyingNetworks(if (network != null) arrayOf(network) else null)
            }
        } catch (e: Throwable) {
            Log.w(TAG, "Failed to apply underlying network", e)
        }
    }

    internal fun acquireWakeLock() {
        try {
            if (wakeLock == null) {
                val pm = getSystemService(POWER_SERVICE) as? PowerManager
                wakeLock = pm?.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "deytt:vpn_connection")?.apply {
                    setReferenceCounted(false)
                }
            }
            wakeLock?.let {
                if (!it.isHeld) it.acquire(30_000L)
            }
        } catch (e: Throwable) {
            Log.w(TAG, "Failed to acquire wake lock", e)
        }
    }

    internal fun releaseWakeLock() {
        try {
            wakeLock?.let {
                if (it.isHeld) it.release()
            }
        } catch (e: Throwable) {
            Log.w(TAG, "Failed to release wake lock", e)
        } finally {
            wakeLock = null
        }
    }

    internal fun registerPowerStateReceiver() {
        if (powerStateReceiver != null) return
        val receiver = object : BroadcastReceiver() {
            override fun onReceive(context: Context, intent: Intent) {
                val power = getSystemService(PowerManager::class.java)
                val action = intent.action
                if (action == Intent.ACTION_SCREEN_OFF || power.isDeviceIdleMode) {
                    if (!executor.isShutdown) runCatching {
                        executor.execute {
                            healthCheck?.cancel(false)
                            healthCheck = null
                        }
                    }
                } else if (action == Intent.ACTION_SCREEN_ON ||
                    (action == PowerManager.ACTION_DEVICE_IDLE_MODE_CHANGED && !power.isDeviceIdleMode && power.isInteractive)
                ) {
                    val operationId = operation.get()
                    if (runtimeRunning && !executor.isShutdown) runCatching {
                        executor.execute {
                            if (operation.get() != operationId || !runtimeRunning || (healthSession == null && monitoredRoute == null)) return@execute
                            val stale = lastHealthSuccessAt == 0L ||
                                android.os.SystemClock.elapsedRealtime() - lastHealthSuccessAt >= HEALTH_INTERVAL_SECONDS * 1_000L
                            if (healthSession == null || VpnStateStore(this@ConnectVpnService).read().phase == VpnPhase.CHECKING) {
                                monitoredRoute?.let { scheduleHealthCheck(operationId, it, NETWORK_CHANGE_SETTLE_SECONDS) }
                            } else if (stale) {
                                monitoredRoute?.let { scheduleHealthCheck(operationId, it, SCREEN_ON_HEALTH_DELAY_SECONDS) }
                            } else if (healthCheck == null) {
                                val remainingMs = (HEALTH_INTERVAL_SECONDS * 1_000L -
                                    (android.os.SystemClock.elapsedRealtime() - lastHealthSuccessAt))
                                    .coerceAtLeast(SCREEN_ON_HEALTH_DELAY_SECONDS * 1_000L)
                                monitoredRoute?.let { scheduleHealthCheck(operationId, it, remainingMs / 1_000L) }
                            }
                        }
                    }
                }
            }
        }
        val filter = IntentFilter().apply {
            addAction(Intent.ACTION_SCREEN_ON)
            addAction(Intent.ACTION_SCREEN_OFF)
            addAction(PowerManager.ACTION_DEVICE_IDLE_MODE_CHANGED)
        }
        powerStateReceiver = receiver
        runCatching {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                registerReceiver(receiver, filter, Context.RECEIVER_NOT_EXPORTED)
            } else {
                registerReceiver(receiver, filter)
            }
        }.onFailure {
            Log.w(TAG, "Failed to register power state receiver", it)
            powerStateReceiver = null
        }
    }

    internal fun unregisterPowerStateReceiver() {
        val receiver = powerStateReceiver ?: return
        powerStateReceiver = null
        runCatching { unregisterReceiver(receiver) }
    }

    internal fun beginRouteProbe(intent: Intent, startId: Int) {
        val requestId = intent.getStringExtra(RouteProbeClient.EXTRA_REQUEST_ID).orEmpty()
        val requestStartedAt = intent.getLongExtra(
            RouteProbeClient.EXTRA_REQUEST_STARTED_AT,
            android.os.SystemClock.elapsedRealtime(),
        )
        val config = intent.getStringExtra("config")
        val token = intent.getStringExtra(RouteProbeClient.EXTRA_TOKEN).orEmpty()
        val measurePing = intent.getBooleanExtra(RouteProbeClient.EXTRA_MEASURE_PING, true)
        val routeTags = intent.getStringArrayListExtra("route_tags").orEmpty()
        val awgRouteIds = intent.getStringArrayListExtra(RouteProbeClient.EXTRA_AWG_ROUTE_IDS).orEmpty()
        val l3apRouteTags = intent.getStringArrayListExtra(RouteProbeClient.EXTRA_L3AP_ROUTE_TAGS).orEmpty()
        val method = runCatching {
            RouteProbeMethod.valueOf(intent.getStringExtra("method") ?: RouteProbeMethod.HEAD.name)
        }.getOrDefault(RouteProbeMethod.HEAD)
        if (started || runtimeRunning) {
            sendRouteProbeResult(requestId, "", null, "Проверка маршрутов уже выполняется", complete = true, stage = "busy",
                elapsedMillis = probeElapsed(requestStartedAt))
            return
        }
        if (isUpstreamVpnActive()) {
            sendRouteProbeResult(requestId, "", null, "Отключите VPN другого приложения для точного замера", complete = true)
            stopSelf(startId)
            return
        }
        if (requestId.isBlank() || (routeTags.isEmpty() && awgRouteIds.isEmpty() && l3apRouteTags.isEmpty()) ||
            ((routeTags.isNotEmpty() || l3apRouteTags.isNotEmpty()) && config.isNullOrBlank())) {
            sendRouteProbeResult(requestId, "", null, "Не удалось подготовить проверку", complete = true)
            stopSelf(startId)
            return
        }

        started = true
        routeProbeOnly = true
        routeProbeRunning = true
        activeRouteProbeRequestId = requestId
        val cancellation = RouteProbeCancellation()
        routeProbeCancellation = cancellation
        val operationId = operation.incrementAndGet()
        try {
            startForegroundCompat("Проверяем маршрут через прокси…")
            reportRouteProbeStage(requestId, "accepted", requestStartedAt)
            executor.execute { runRouteProbe(requestId, config.orEmpty(), routeTags, awgRouteIds, l3apRouteTags, method, token, measurePing, operationId, startId, requestStartedAt, cancellation) }
        } catch (error: Throwable) {
            if (activeRouteProbeRequestId == requestId) {
                sendRouteProbeResult(requestId, "", null, "Не удалось запустить проверку", complete = true)
            }
            cancellation.cancel()
            closeRouteProbeCore()
            started = false
            routeProbeOnly = false
            routeProbeRunning = false
            stopForegroundCompat()
            stopSelf(startId)
        }
    }

    internal fun cancelRouteProbe() {
        operation.incrementAndGet()
        routeProbeCancellation?.cancel()
        probeWorkers?.shutdownNow()
        Thread({ closeRouteProbeCore() }, "deytt-probe-cancel").apply {
            isDaemon = true
            start()
        }
        // The run worker owns tunnel teardown and the final cancellation acknowledgement.
    }

    @Synchronized
    internal fun closeRouteProbeCore() {
        runCatching { commandServer?.closeService() }
        runCatching { commandServer?.close() }
        commandServer = null
        val awgList = synchronized(probeAwgProxies) {
            probeAwgProxies.toList().also { probeAwgProxies.clear() }
        }
        if (awgList.isNotEmpty()) {
            Thread({ awgList.forEach { runCatching { it.close() } } }, "deytt-awg-probe-close").apply {
                isDaemon = true
                start()
            }
        }
        val l3apIds = synchronized(probeL3apSessionIds) {
            probeL3apSessionIds.toList().also { probeL3apSessionIds.clear() }
        }
        if (l3apIds.isNotEmpty()) {
            l3apIds.forEach { sid -> runCatching { L3apTunnelController.stopProbe(this, sid) } }
        }
        runCatching { tunnel?.close() }
        tunnel = null
    }

    internal fun probeElapsed(requestStartedAt: Long): Long =
        (android.os.SystemClock.elapsedRealtime() - requestStartedAt).coerceAtLeast(0L)

    internal fun reportRouteProbeStage(requestId: String, stage: String, requestStartedAt: Long) {
        val elapsed = probeElapsed(requestStartedAt)
        Log.i(TAG, "route_probe stage=$stage elapsed_ms=$elapsed")
        sendRouteProbeResult(requestId, "", null, null, stage = stage, elapsedMillis = elapsed)
    }

    internal fun routeProbeError(error: Throwable, speedProbe: Boolean = false): String = when {
        speedProbe && errorChainMessage(error).contains("http 401", ignoreCase = true) ->
            "Сервер скорости отклонил вход · проверьте Telegram"
        speedProbe && errorChainMessage(error).contains("http 403", ignoreCase = true) ->
            "Сервер скорости запретил замер"
        speedProbe && Regex("http 5\\d{2}", RegexOption.IGNORE_CASE).containsMatchIn(errorChainMessage(error)) ->
            "Сервер скорости временно недоступен"
        error.message.orEmpty().contains("timeout", ignoreCase = true) ||
            error.message.orEmpty().contains("времен", ignoreCase = true) -> "тайм-аут · ${RouteProxyProbe.TIMEOUT_MILLIS / 1000} с"
        error.message.orEmpty().startsWith("Локальный прокси ответил HTTP") ->
            error.message.orEmpty().substringAfter("ответил ")
        speedProbe && error.message.orEmpty().startsWith("Сервер скорости ответил HTTP") ||
            speedProbe &&
            error.message.orEmpty().startsWith("Download endpoint returned HTTP") ->
            "Сервер скорости: " + Regex("HTTP\\s+\\d{3}", RegexOption.IGNORE_CASE)
                .find(error.message.orEmpty())?.value.orEmpty()
        errorChainContains(error, "TLS hostname verification failed") -> "ошибка проверки TLS-сертификата"
        error.message.orEmpty().startsWith("Проверочный сервер ответил HTTP") ->
            error.message.orEmpty().substringAfter("ответил ")
        else -> "маршрут не ответил"
    }

    internal fun errorChainMessage(error: Throwable): String =
        generateSequence(error) { it.cause }.take(8).mapNotNull { it.message }.joinToString(" ")

    internal fun safeRouteLogLabel(tag: String): String = tag.substringAfterLast(':')
        .filter { it.isLetterOrDigit() || it == '_' || it == '-' }
        .take(24)

    internal fun causeClassChain(error: Throwable): String {
        val classes = mutableListOf<String>()
        var current: Throwable? = error
        repeat(8) {
            val failure = current ?: return@repeat
            classes += failure.javaClass.simpleName
            current = failure.cause
        }
        return classes.distinct().joinToString("→")
    }

    internal fun probeFailureKind(error: Throwable): String {
        val messages = buildString {
            var current: Throwable? = error
            repeat(8) {
                val failure = current
                if (failure != null) {
                    failure.message?.let { append(it.lowercase()).append(' ') }
                    current = failure.cause
                }
            }
        }
        return when {
            "connection refused" in messages || "econnrefused" in messages -> "connection refused"
            "proxy authentication" in messages || "http 407" in messages -> "proxy authentication rejected"
            "unexpected end of stream" in messages -> "proxy closed the stream"
            "unable to resolve host" in messages || "unknownhostexception" in messages -> "DNS lookup failed"
            "timeout" in messages || "timed out" in messages -> "timed out"
            "connection reset" in messages || "broken pipe" in messages -> "connection reset"
            "ssl" in messages || "handshake" in messages -> "TLS handshake failed"
            Regex("http\\s+\\d{3}").find(messages)?.value != null ->
                Regex("http\\s+\\d{3}").find(messages)!!.value.uppercase()
            else -> causeClassChain(error)
        }
    }

    internal fun isUpstreamVpnActive(): Boolean {
        val connectivity = getSystemService(ConnectivityManager::class.java)
        val activeVpn = connectivity.allNetworks.firstOrNull { network ->
            connectivity.getNetworkCapabilities(network)
                ?.hasTransport(NetworkCapabilities.TRANSPORT_VPN) == true
        } ?: return false
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            val ownerUid = connectivity.getNetworkCapabilities(activeVpn)?.ownerUid ?: return true
            if (ownerUid == applicationInfo.uid) return false
        }
        return true
    }

    internal fun defaultAwgBaseConfig(): String = org.json.JSONObject()
        .put("inbounds", org.json.JSONArray().put(org.json.JSONObject().put("type", "tun").put("address", org.json.JSONArray().put("172.19.0.1/30"))))
        .put("outbounds", org.json.JSONArray().put(org.json.JSONObject().put("type", "direct").put("tag", "direct")))
        .put("route", org.json.JSONObject().put("rules", org.json.JSONArray()).put("final", "direct"))
        .put("dns", org.json.JSONObject().put("servers", org.json.JSONArray().put(org.json.JSONObject().put("type", "local").put("tag", "local-dns"))))
        .toString()

    @Synchronized
    internal fun bindXrayToTunnel(operationId: Long) {
        ensureCurrent(operationId)
        check(xrayConnection == null)
        val connection = object : ServiceConnection {
            override fun onServiceConnected(name: ComponentName, service: IBinder) = Unit

            override fun onServiceDisconnected(name: ComponentName) {
                val self = this
                if (operation.get() != operationId || !runtimeRunning || executor.isShutdown) return
                Log.w(TAG, "Xray service disconnected; scheduling recovery check")
                runCatching {
                    executor.execute {
                        if (operation.get() == operationId && runtimeRunning && xrayConnection === self) {
                            monitoredRoute?.let { scheduleHealthCheck(operationId, it, NETWORK_CHANGE_SETTLE_SECONDS) }
                        }
                    }
                }
            }

            override fun onBindingDied(name: ComponentName) = onServiceDisconnected(name)
        }
        xrayConnection = connection
        check(CdnLteXrayController.bindForTunnel(this, connection)) { "Не удалось привязать службу Xray к VPN" }
    }

    internal fun stopTunnelXray() {
        val connection = xrayConnection
        xrayConnection = null
        if (connection != null) {
            runCatching { unbindService(connection) }
                .onFailure { Log.w(TAG, "Failed to release Xray service binding", it) }
        }
        CdnLteXrayController.stop(this)
    }

    @Synchronized
    internal fun bindL3apToTunnel(operationId: Long) {
        ensureCurrent(operationId)
        check(l3apConnection == null)
        val connection = object : ServiceConnection {
            override fun onServiceConnected(name: ComponentName, service: IBinder) = Unit

            override fun onServiceDisconnected(name: ComponentName) {
                val self = this
                if (operation.get() != operationId || !runtimeRunning || l3apConnection !== self) return
                l3apRunning = false
                Log.w(TAG, "L3ap service disconnected; scheduling recovery check")
                if (!executor.isShutdown) runCatching {
                    executor.execute {
                        if (operation.get() == operationId && runtimeRunning && l3apConnection === self) {
                            monitoredRoute?.let { scheduleHealthCheck(operationId, it, 0L) }
                        }
                    }
                }
            }

            override fun onBindingDied(name: ComponentName) = onServiceDisconnected(name)
        }
        l3apConnection = connection
        check(L3apTunnelController.bindForTunnel(this, connection)) { "Не удалось привязать процесс l3ap/2" }
    }

    private fun createL3apProtector(bindUnderlying: Boolean = true): android.os.Binder =
        object : android.os.Binder() {
            override fun onTransact(
                code: Int,
                data: android.os.Parcel,
                reply: android.os.Parcel?,
                flags: Int,
            ): Boolean {
                if (code != L3apTunnelController.TRANSACT_PROTECT_FD) {
                    return super.onTransact(code, data, reply, flags)
                }
                val pfd = data.readFileDescriptor() ?: return false
                val ok = pfd.use {
                    val protected = this@ConnectVpnService.protect(it.fd)
                    if (bindUnderlying) {
                        runCatching { networkBridge.bindSocketToUnderlying(it.fd) }
                    }
                    protected
                }
                reply?.writeInt(if (ok) 1 else 0)
                return true
            }
        }

    @Synchronized
    internal fun stopTunnelL3ap() {
        val connection = l3apConnection
        l3apConnection = null
        l3apRunning = false
        if (connection != null) {
            runCatching { unbindService(connection) }
                .onFailure { Log.w(TAG, "Failed to release l3ap service binding", it) }
        }
        L3apTunnelController.stop(this)
    }

    internal fun startTunnel(operationId: Long, recoveryRoute: SelectedRoute? = null) {
        val startedAt = android.os.SystemClock.elapsedRealtime()
        var pendingOpenFlux: OpenFluxProxyBackend? = null
        try {
            val selected = recoveryRoute ?: SelectedRouteStore(this).read()
            if (selected.engine == TunnelEngine.LOCAL) {
                startLocalBypass(operationId)
                return
            }
            if (selected.engine == TunnelEngine.OPENFLUX || selected.id == "openflux:DE") {
                throw OpenFluxRouteException("обход cups отключён. выберите другой маршрут.")
            }
            Log.i(TAG, "VPN start engine=${selected.engine}")
            val parsedAwg = if (selected.engine == TunnelEngine.AMNEZIAWG) {
                val raw = AwgProfileStore(this).read(selected.id)
                    ?: error("Обновите подписку: профиль AmneziaWG отсутствует")
                Config.parse(BufferedReader(StringReader(raw)))
            } else null
            val config = SubscriptionStore(this).readCurrent()
                ?: if (parsedAwg != null) defaultAwgBaseConfig() else null
            val l3apProfile = if (selected.engine == TunnelEngine.L3AP) {
                val subL3ap = config?.let(L3apProfileStore::parseSubscriptionRoutes).orEmpty()
                val fallback = if (subL3ap.isEmpty()) L3apProfileStore.load(this) else null
                subL3ap[selected.configTag] ?: fallback ?: error("Профиль l3ap/2 отсутствует")
            } else null
            val resolvedConfig = config ?: if (l3apProfile != null) defaultAwgBaseConfig() else null
            checkNotNull(resolvedConfig) { "Нет сохранённой подписки" }
            val effectiveConfig = resolvedConfig
            // Endpoint hostname resolution must not hold the lifecycle lock:
            // Android calls stop/revoke on its main thread.
            val awgUserspace = parsedAwg?.let {
                AwgProfileStore.resolveUserspaceEndpoints(it, ::resolveXrayHost)
            }?.let(RuntimeProfile::clampAwgKeepalive)
            val openFluxOwner = if (selected.engine == TunnelEngine.OPENFLUX) OpenFluxProfileStore.owner(this)
                ?: throw OpenFluxRouteException("Подключите аккаунт и обновите подписку") else null
            val openFluxProfile = if (selected.engine == TunnelEngine.OPENFLUX) {
                val cached = OpenFluxProfileStore(this).profiles(openFluxOwner).firstOrNull { it.id == selected.id }
                val profile = if (cached == null || OpenFluxLeaseSchedule.needsRefreshBeforeStart(
                        cached.expiresAt, System.currentTimeMillis() / 1000)) {
                    SubscriptionClient.refreshOpenFlux(this, requireAvailable = true).firstOrNull { it.id == selected.id }
                } else cached
                profile
                    ?: throw OpenFluxRouteException("Обновите подписку: профиль обхода отсутствует или истёк")
                if (OpenFluxLeaseSchedule.needsRefreshBeforeStart(profile.expiresAt, System.currentTimeMillis() / 1000)) {
                    throw OpenFluxRouteException("Обновите подписку: профиль обхода скоро истечёт")
                }
                profile
            } else null
            val openFluxUsername = UUID.randomUUID().toString()
            val openFluxPassword = UUID.randomUUID().toString()
            val l3apUsername = UUID.randomUUID().toString()
            val l3apPassword = UUID.randomUUID().toString()
            val xrayOnlyTags: Set<String>? = if (parsedAwg == null && openFluxProfile == null && l3apProfile == null &&
                selected.configTag != CdnLteProfile.ROUTE_TAG
            ) {
                val availableXrayTags = XrayRouteProfile.routeTags(effectiveConfig)
                when {
                    availableXrayTags.isEmpty() -> emptySet()
                    selected.id == "auto" -> null
                    selected.configTag in availableXrayTags -> setOf(selected.configTag)
                    selected.configTag.count { it == ':' } == 1 -> runCatching {
                        val outbounds = org.json.JSONObject(config).optJSONArray("outbounds")
                        val selector = if (outbounds != null) {
                            (0 until outbounds.length()).mapNotNull(outbounds::optJSONObject)
                                .firstOrNull { it.optString("tag") == selected.configTag }
                        } else null
                        val members = selector?.optJSONArray("outbounds")
                        if (members != null) {
                            (0 until members.length()).map(members::getString).filter { it in availableXrayTags }.toSet()
                        } else emptySet()
                    }.getOrDefault(emptySet())
                    else -> emptySet()
                }
            } else emptySet()
            val xrayRoutes = if (xrayOnlyTags == null || xrayOnlyTags.isNotEmpty()) {
                XrayRouteProfile.prepare(effectiveConfig, onlyTags = xrayOnlyTags, resolve = ::resolveXrayHost)
            } else null
            if (xrayRoutes != null) {
                ensureCurrent(operationId)
                bindXrayToTunnel(operationId)
                CdnLteXrayController.start(this, xrayRoutes.xray)
                ensureCurrent(operationId)
            }
            val cdnLteConfig = if (selected.configTag == CdnLteProfile.ROUTE_TAG) {
                val port = CdnLteProfile.allocateSocksPort()
                val resolvedIps = CdnLteProfile.resolveIps(effectiveConfig, networkBridge::resolveHost)
                ensureCurrent(operationId)
                bindXrayToTunnel(operationId)
                CdnLteXrayController.start(this, CdnLteProfile.buildXrayConfig(effectiveConfig, port, resolvedIps))
                ensureCurrent(operationId)
                port to resolvedIps
            } else null
            if (openFluxProfile != null) {
                ensureCurrent(operationId)
                if (OpenFluxProfileStore.owner(this) != openFluxOwner) throw OpenFluxRouteException("Аккаунт изменён")
                pendingOpenFlux = OpenFluxProxyBackend.start(openFluxProfile.nativeJson(),
                    openFluxUsername, openFluxPassword, object : OpenFluxProxyBackend.SocketProtector {
                        override fun protect(fd: Int): Boolean = this@ConnectVpnService.protect(fd)
                        override fun dnsServers(): Array<String> = physicalDnsServers()
                    })
            }
            val l3apPort: Int? = if (l3apProfile != null) {
                ensureCurrent(operationId)
                val resolvedL3apProfile = L3apProfileStore.resolveEndpoints(l3apProfile, ::resolveXrayHost)
                bindL3apToTunnel(operationId)
                val l3apProtector = createL3apProtector(bindUnderlying = true)
                val port = L3apTunnelController.start(this, resolvedL3apProfile, l3apUsername, l3apPassword, l3apProtector)
                synchronized(this) {
                    ensureCurrent(operationId)
                    l3apRunning = true
                }
                port
            } else null
            var autoGroupTag: String? = null
            synchronized(this) {
                ensureCurrent(operationId)
                previousVpnNetworks = ownedVpnNetworks().toSet()
                val userSplitStore = UserSplitTunnelStore(this)
                val customDomains = userSplitStore.readDomains()
                val customPackages = userSplitStore.readPackages()
                val splitMode = userSplitStore.readMode()
                val geoRuleSets = ensureLocalGeoRuleSets()
                val routed = if (l3apPort != null) {
                    SplitTunnelProfile.forL3ap(effectiveConfig, l3apPort, l3apUsername, l3apPassword, customDomains, customPackages, splitMode, geoRuleSets)
                } else if (pendingOpenFlux != null) {
                    check(openFluxOwner != null && OpenFluxProfileStore.owner(this) == openFluxOwner) { "Аккаунт изменён" }
                    val proxy = pendingOpenFlux!!
                    openFluxProxy = proxy
                    pendingOpenFlux = null
                    openFluxExpiry = openFluxProfile!!.expiresAt
                    check(proxy.isConnected()) { "Маршрут обхода ещё не подтвердил защищённое соединение" }
                    SplitTunnelProfile.forOpenFlux(effectiveConfig, proxy.port(), openFluxUsername, openFluxPassword, customDomains, customPackages, splitMode, geoRuleSets)
                } else if (parsedAwg != null) {
                    val local = parsedAwg.`interface`
                    val username = UUID.randomUUID().toString()
                    val password = UUID.randomUUID().toString()
                    val endpointPorts = parsedAwg.getPeers().mapNotNull { it.getEndpoint().orElse(null)?.getPort() }
                    Log.i(TAG, "AWG proxy start route=${safeRouteLogLabel(selected.id)} ports=$endpointPorts mtu=${local.mtu.orElse(1280)}")
                    val proxy = AwgProxyBackend.start(
                        awgUserspace!!,
                        local.addresses.map { it.address.hostAddress!! }.toTypedArray(),
                        local.dnsServers.mapNotNull { it.hostAddress }
                            .ifEmpty { listOf("1.1.1.1", "8.8.8.8") }
                            .toTypedArray(),
                        local.mtu.orElse(1280), username, password,
                    ) { fd ->
                        val protected = this@ConnectVpnService.protect(fd)
                        runCatching { networkBridge.bindSocketToUnderlying(fd) }
                        protected
                    }
                    awgProxy = proxy
                    SplitTunnelProfile.forAwg(effectiveConfig, proxy.port, username, password, customDomains, customPackages, splitMode, geoRuleSets)
                } else {
                    val source = xrayRoutes?.profile ?: effectiveConfig
                    val selectedTag = if (selected.id == "auto") {
                        RouteCatalog.autoTag(source).ifBlank { selected.configTag }
                    } else selected.configTag
                    val selectedConfig = if (selectedTag.isNotBlank()) ProfileRoutes.select(source, selectedTag) else source
                    val routedConfig = cdnLteConfig?.let { (port, resolvedIps) ->
                        CdnLteProfile.useSocksPort(selectedConfig, port, resolvedIps)
                    } ?: selectedConfig
                    SplitTunnelProfile.apply(routedConfig, customDomains, customPackages, splitMode, geoRuleSets = geoRuleSets)
                }
                val health = if (openFluxProfile == null) RouteProxyProbe.newSession() else null
                val runtimeConfig = RuntimeProfile.forTunnel(routed, runtimeCachePath(), health)
                ProfileValidator.validate(runtimeConfig)
                setupLibbox()
                val server = CommandServer(this, this)
                commandServer = server
                server.start()
                server.startOrReloadService(runtimeConfig, OverrideOptions().apply { autoRedirect = false })
                activeRuntimeConfig = runtimeConfig
                healthSession = health
                if (selected.id == "auto") {
                    publishActiveAutoRoute(null)
                    autoGroupTag = org.json.JSONObject(runtimeConfig).getJSONObject("route").optString("final")
                        .takeIf(String::isNotBlank)
                    autoGroupTag?.let { observeAutoRoute(operationId, it) }
                }
            }
            ensureCurrent(operationId)
            if (recoveryRoute == null) publishStatus(VpnPhase.CHECKING, "Проверяем соединение…")
            val readyAt = android.os.SystemClock.elapsedRealtime()
            val verified = verifyTunnel(operationId, openFluxOwner, retry = {
                cdnLteConfig?.let { (port, addresses) ->
                    if (addresses.size > 1) {
                        ensureCurrent(operationId)
                        CdnLteXrayController.start(this, CdnLteProfile.buildXrayConfig(effectiveConfig, port, addresses.drop(1)))
                    }
                }
            })
            synchronized(this) {
                ensureCurrent(operationId)
                openFluxProxy?.let {
                    check(it.isConnected() && it.bytesSent() > 0 && it.bytesReceived() > 0) { "Маршрут обхода не передаёт трафик" }
                }
                verifiedTunnel = verified.takeIf { appUsesTunnel }
                verifiedRouteId = selected.id
                updateNotification(formatConnectedNotificationText())
                publishStatus(VpnPhase.CONNECTED, "Подключено")
                Log.i(TAG, "VPN service started setup_ms=${readyAt - startedAt} verify_ms=${android.os.SystemClock.elapsedRealtime() - readyAt}")
                VpnRecoveryReceiver.resetAttempts(this)
                releaseWakeLock()
                if (openFluxProfile != null) {
                    openFluxMonitor = openFluxExecutor.submit {
                        try {
                            monitorOpenFlux(operationId, openFluxProfile, openFluxOwner!!)
                        } catch (_: InterruptedException) {
                            Thread.currentThread().interrupt()
                        } catch (error: Throwable) {
                            synchronized(this) {
                                if (operation.get() == operationId && runtimeRunning)
                                    fail(errorMessage(error, "Маршрут обхода отключился"))
                            }
                        }
                    }
                }
            }
            autoGroupTag?.let { refreshInitialAutoRoute(operationId, it, AUTO_ROUTE_SNAPSHOT_RETRIES) }
            registerPowerStateReceiver()
            healthFailures = 0
            healthRetrySeconds = HEALTH_RECHECK_SECONDS
            lastHealthSuccessAt = android.os.SystemClock.elapsedRealtime()
            val power = getSystemService(PowerManager::class.java)
            if (healthSession != null) {
                monitoredRoute = selected
                if (power.isInteractive && !power.isDeviceIdleMode) {
                    scheduleHealthCheck(operationId, selected, HEALTH_INTERVAL_SECONDS)
                }
            }
        } catch (error: Throwable) {
            runCatching { pendingOpenFlux?.close() }
            if (l3apRunning || l3apConnection != null) {
                runCatching { stopTunnelL3ap() }
            }
            if (operation.get() != operationId) return
            if (recoveryRoute != null) throw error
            Log.w(TAG, "Unable to start VPN: ${safeNetworkFailure(error)}")
            fail(errorMessage(error, "Не удалось запустить соединение"))
        }
    }

    internal fun scheduleHealthCheck(operationId: Long, selected: SelectedRoute, delaySeconds: Long) {
        if (operation.get() != operationId || executor.isShutdown) return
        monitoredRoute = selected
        healthCheck?.cancel(false)
        healthCheck = executor.schedule({
            healthCheck = null
            checkTunnelHealth(operationId, selected)
        }, delaySeconds, TimeUnit.SECONDS)
    }

    internal fun checkTunnelHealth(operationId: Long, selected: SelectedRoute) {
        if (operation.get() != operationId || !runtimeRunning) return
        val power = getSystemService(PowerManager::class.java)
        // Pause health checks while the screen is off or in Doze; powerStateReceiver resumes them.
        if (!power.isInteractive || power.isDeviceIdleMode) {
            healthFailures = 0
            return
        }
        val physicalNetwork = networkBridge.currentNetwork
        if (physicalNetwork == null) {
            healthFailures = 0
            reportRecovery("Ждём сеть…")
            return
        }

        val session = healthSession
        if (session != null) {
            val healthResult = runCatching {
                val vpnNetwork = checkNotNull(currentVpnNetwork())
                if (appUsesTunnel) {
                    verifyTunTransport(vpnNetwork, operationId)
                } else {
                    verifyHealthRoute(session)
                }
            }
            if (operation.get() != operationId) return
            if (!power.isInteractive || power.isDeviceIdleMode) {
                healthFailures = 0
                return
            }
            if (networkBridge.currentNetwork != physicalNetwork) {
                healthFailures = 0
                scheduleHealthCheck(operationId, selected, HEALTH_RECHECK_SECONDS)
                return
            }
            if (healthResult.isSuccess) {
                if (appUsesTunnel) verifiedTunnel = currentVpnNetwork()
                healthFailures = 0
                healthRetrySeconds = HEALTH_RECHECK_SECONDS
                lastHealthSuccessAt = android.os.SystemClock.elapsedRealtime()
                if (VpnStateStore(this).read().phase == VpnPhase.CHECKING) {
                    updateNotification(formatConnectedNotificationText())
                    publishStatus(VpnPhase.CONNECTED, "Подключено")
                    Log.i(TAG, "VPN traffic resumed")
                }
                scheduleHealthCheck(operationId, selected, HEALTH_INTERVAL_SECONDS)
                return
            }
            healthResult.onFailure { Log.i(TAG, "VPN health check failed: ${safeNetworkFailure(it)}") }
            val physicalValidated = getSystemService(ConnectivityManager::class.java)
                .getNetworkCapabilities(physicalNetwork)
                ?.hasCapability(NetworkCapabilities.NET_CAPABILITY_VALIDATED) == true
            // Restricted mobile networks may block Android's own validation endpoint.
            if (!physicalValidated && selected.configTag != CdnLteProfile.ROUTE_TAG) {
                healthFailures = 0
                scheduleHealthCheck(operationId, selected, HEALTH_RECHECK_SECONDS)
                return
            }
            if (++healthFailures < HEALTH_FAILURE_THRESHOLD) {
                scheduleHealthCheck(operationId, selected, HEALTH_RECHECK_SECONDS)
                return
            }
        }

        if (!power.isInteractive || power.isDeviceIdleMode) {
            healthFailures = 0
            return
        }
        reportRecovery("Восстанавливаем соединение…")
        Log.i(TAG, "Recovering VPN tunnel")
        try {
            // Keep the old Android TUN until its replacement is established.
            closeTunnelRuntime()
            ensureCurrent(operationId)
            startTunnel(operationId, recoveryRoute = selected)
            if (operation.get() == operationId) Log.i(TAG, "VPN tunnel recovered")
        } catch (error: Throwable) {
            if (error is InterruptedException || error is OutOfMemoryError) throw error
            if (operation.get() != operationId) return
            Log.w(TAG, "VPN reconnect failed: ${safeNetworkFailure(error)}")
            healthSession = null
            monitoredRoute = selected
            registerPowerStateReceiver()
            if (power.isInteractive && !power.isDeviceIdleMode) {
                scheduleHealthCheck(operationId, selected, healthRetrySeconds)
            }
            healthRetrySeconds = (healthRetrySeconds * 2).coerceAtMost(HEALTH_MAX_RETRY_SECONDS)
        }
    }

    internal fun reportRecovery(message: String) {
        val state = VpnStateStore(this).read()
        if (state.phase == VpnPhase.CHECKING && state.title == message) return
        Log.i(TAG, message)
        updateNotification(message)
        publishStatus(VpnPhase.CHECKING, message)
    }

    internal fun verifyHealthRoute(session: RouteProbeSession, timeoutMillis: Int = CANARY_TIMEOUT_MILLIS) {
        RouteProxyProbe.measureProxy(session, RouteProbeMethod.HEAD, timeoutMillis)
    }

    internal fun closeLocalBypass() {
        LocalStrategyProbe.cancel()
        runCatching { localBypass?.close() }
        localBypass = null
    }

    internal fun startLocalBypass(operationId: Long) {
        requireLocalSubscription(operationId)
        val strategy = getSharedPreferences("local_bypass", MODE_PRIVATE)
            .getString("strategy", LocalBypassProfile.DEFAULT_STRATEGY)!!
        val backend = try {
            ByeDpiBackend.start(this, strategy, this::protect) { ensureCurrent(operationId) }
        } catch (error: Exception) {
            if (error is InterruptedException) throw error
            throw LocalBypassException(error.message ?: "не удалось запустить byedpi", error)
        }
        synchronized(this) {
            try {
                ensureCurrent(operationId)
                localBypass = backend
                val config = RuntimeProfile.forTunnel(LocalBypassProfile.build(backend.port), runtimeCachePath())
                setupLibbox()
                val server = CommandServer(this, this)
                commandServer = server
                server.start()
                server.startOrReloadService(config, OverrideOptions().apply { autoRedirect = false })
                activeRuntimeConfig = config
                publishStatus(VpnPhase.CONNECTED, "byedpi · без смены ip")
                updateNotification("byedpi · локальный обход dpi · без смены ip")
                VpnRecoveryReceiver.resetAttempts(this)
                releaseWakeLock()
            } catch (error: Throwable) {
                backend.close()
                if (error is InterruptedException) throw error
                throw LocalBypassException(error.message ?: "не удалось запустить byedpi", error)
            }
        }
        openFluxMonitor = openFluxExecutor.submit {
            try {
                backend.awaitExit()
                synchronized(this) {
                    if (operation.get() == operationId && runtimeRunning) fail("движок byedpi остановился")
                }
            } catch (_: InterruptedException) {
                Thread.currentThread().interrupt()
            }
        }
    }

    internal fun requireLocalSubscription(operationId: Long) {
        val hasProfile = SubscriptionStore(this).readCurrent() != null
        val expiry = SubscriptionMetadataStore(this).read().expiresAtSeconds
        val now = System.currentTimeMillis() / 1000
        ensureCurrent(operationId)
        if (LocalBypassProfile.hasActiveSubscription(hasProfile, expiry, now)) return
        // Header expiry is optional (including unlimited plans); resolve it through the account API.
        val token = TelegramSessionStore.read(this)
        val active = if (hasProfile && token != null) {
            val subscription = try {
                TelegramPairingClient.profile(token)?.optJSONObject("subscription")
            } catch (error: Exception) {
                throw LocalBypassException("не удалось проверить подписку. обновите подписку и повторите", error)
            }
            ensureCurrent(operationId)
            token == TelegramSessionStore.read(this) && subscription?.optBoolean("active", false) == true
        } else false
        if (!LocalBypassProfile.hasActiveSubscription(hasProfile, expiry, now, active))
            throw LocalBypassException("нужна действующая подписка. обновите подписку")
    }

    internal fun measureLocalStrategies(operationId: Long) {
        var success = false
        var failure: String? = null
        try {
            requireLocalSubscription(operationId)
            LocalStrategyProbe.measure { strategy ->
                ByeDpiBackend.start(this, strategy, this::protect) {
                    ensureCurrent(operationId); LocalStrategyProbe.ensureCurrent()
                }
            }
            ensureCurrent(operationId)
            success = true
        } catch (error: Exception) {
            failure = if (error is LocalBypassException) error.message else "замер остановлен. повторите проверку"
            Log.w(TAG, "Local measurement failed", error)
        } finally {
            LocalStrategyProbe.finish(success, failure)
            synchronized(this) { if (operation.get() == operationId) { stopTunnel(); stopSelf() } }
        }
    }

    internal fun monitorOpenFlux(operationId: Long, profile: OpenFluxProfile, owner: String) {
        // A separate interruptible worker keeps lease I/O off the start/stop queue.
        var renewAt = android.os.SystemClock.elapsedRealtime() + OpenFluxLeaseSchedule.renewalDelayMillis(
            profile.expiresAt, System.currentTimeMillis() / 1000)
        var reportAt = android.os.SystemClock.elapsedRealtime() + 30_000L
        val recovery = OpenFluxReconnectGrace()
        var recovering = false
        var renewal: Future<List<OpenFluxProfile>?>? = null
        try {
        while (operation.get() == operationId && runtimeRunning) {
            Thread.sleep(2_000)
            synchronized(this) {
                if (operation.get() != operationId || !runtimeRunning) return
                if (OpenFluxProfileStore.owner(this) != owner) {
                    fail("Аккаунт изменён. Подключитесь заново")
                    return
                }
                if ((openFluxExpiry ?: 0) <= System.currentTimeMillis() / 1000) {
                    fail("Профиль обхода истёк. Обновите подписку")
                    return
                }
            }
            if (android.os.SystemClock.elapsedRealtime() >= renewAt && renewal == null) {
                // Lease HTTP must not suspend expiry, owner or recovery checks.
                renewal = openFluxLeaseExecutor.submit<List<OpenFluxProfile>?> {
                    runCatching { SubscriptionClient.refreshOpenFlux(this) }.getOrNull()
                }
            }
            if (renewal?.isDone == true) {
                val renewed = runCatching { renewal?.get() }.getOrNull()
                renewal = null
                var extended = false
                synchronized(this) {
                    if (operation.get() != operationId || !runtimeRunning) return
                    val sameChannel = renewed?.firstOrNull { it.id == profile.id && profile.sameChannel(it) }
                    if (renewed != null && sameChannel == null) {
                        fail("Профиль обхода отозван. Обновите подписку")
                        return
                    }
                    if (sameChannel != null) {
                        extended = sameChannel.expiresAt > (openFluxExpiry ?: 0)
                        openFluxExpiry = sameChannel.expiresAt
                    }
                }
                // Retry a transient outage before the current lease expires.
                renewAt = android.os.SystemClock.elapsedRealtime() + OpenFluxLeaseSchedule.renewalDelayMillis(
                    openFluxExpiry ?: 0, System.currentTimeMillis() / 1000, retry = !extended)
            }
            val recoveryState = synchronized(this) {
                if (operation.get() != operationId || !runtimeRunning) return
                if (OpenFluxProfileStore.owner(this) != owner) {
                    fail("Аккаунт изменён. Подключитесь заново")
                    return
                }
                if ((openFluxExpiry ?: 0) <= System.currentTimeMillis() / 1000) {
                    fail("Профиль обхода истёк. Обновите подписку")
                    return
                }
                val state = recovery.observe(openFluxProxy?.isConnected() == true,
                    android.os.SystemClock.elapsedRealtime())
                if (state == OpenFluxReconnectGrace.State.EXPIRED) {
                    fail("Маршрут обхода не восстановился. Повторите подключение")
                    return
                }
                if (state == OpenFluxReconnectGrace.State.WAIT && !recovering) {
                    recovering = true
                    publishStatus(VpnPhase.CHECKING, "Восстанавливаем обход…")
                    updateNotification("Восстанавливаем обход…")
                }
                if (android.os.SystemClock.elapsedRealtime() >= reportAt) {
                    openFluxProxy?.let { Log.i(TAG, "OpenFlux carrier sent=${it.bytesSent()} received=${it.bytesReceived()}") }
                    reportAt = android.os.SystemClock.elapsedRealtime() + 30_000L
                }
                state
            }
            if (recoveryState == OpenFluxReconnectGrace.State.VERIFY) {
                try {
                    verifyTunnel(operationId, owner, recovery.deadlineMillis)
                    synchronized(this) {
                        ensureCurrent(operationId)
                        if (OpenFluxProfileStore.owner(this) != owner)
                            throw OpenFluxRouteException("Аккаунт изменён. Подключитесь заново")
                        if ((openFluxExpiry ?: 0) <= System.currentTimeMillis() / 1000)
                            throw OpenFluxRouteException("Профиль обхода истёк. Обновите подписку")
                        if (openFluxProxy?.isConnected() == true && recovery.observe(true,
                                android.os.SystemClock.elapsedRealtime()) == OpenFluxReconnectGrace.State.VERIFY) {
                            recovery.confirmed()
                            recovering = false
                            publishStatus(VpnPhase.CONNECTED, "Подключено")
                            updateNotification(formatConnectedNotificationText())
                            Log.i(TAG, "OpenFlux carrier recovered; HTTPS verified")
                        }
                    }
                } catch (error: InterruptedException) {
                    throw error
                } catch (error: OpenFluxRouteException) {
                    throw error
                } catch (_: Exception) {
                    // Socket recovery alone is insufficient; retain checking until
                    // fresh VPN-bound HTTPS succeeds or the original grace expires.
                    ensureCurrent(operationId)
                }
            }
        }
        } finally {
            renewal?.cancel(true)
        }
    }

    // A replacement may be starting while the old TUN is still installed.
    internal fun resolveXrayHost(host: String): InetAddress {
        var lastError: Throwable? = null
        repeat(3) { attempt ->
            try {
                val resolved = networkBridge.resolveHost(host).firstOrNull { it is Inet4Address }
                if (resolved != null) return resolved
            } catch (error: Throwable) {
                lastError = error
            }
            if (attempt < 2) {
                runCatching { Thread.sleep(300L) }
            }
        }
        return runCatching {
            InetAddress.getAllByName(host).firstOrNull { it is Inet4Address }
        }.getOrNull() ?: throw (lastError as? java.net.UnknownHostException ?: java.net.UnknownHostException(host))
    }

    internal fun physicalDnsServers(): Array<String> {
        val manager = getSystemService(ConnectivityManager::class.java)
        val physical = manager.allNetworks.filter { network ->
            manager.getNetworkCapabilities(network)?.let { capabilities ->
                !capabilities.hasTransport(NetworkCapabilities.TRANSPORT_VPN) &&
                    capabilities.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
            } == true
        }
        val preferred = physical.sortedBy { if (it == manager.activeNetwork) 0 else 1 }
        return preferred.firstNotNullOfOrNull { network ->
            manager.getLinkProperties(network)?.dnsServers?.filterIsInstance<Inet4Address>()
                ?.mapNotNull { it.hostAddress }?.distinct()?.take(MAX_CARRIER_DNS_SERVERS)
                ?.takeIf { it.isNotEmpty() }
        }?.toTypedArray() ?: FALLBACK_CARRIER_DNS.copyOf()
    }

    internal fun ensureCurrent(operationId: Long) {
        check(operation.get() == operationId && runtimeRunning) { "Подключение отменено" }
    }

    internal fun refreshInitialAutoRoute(operationId: Long, groupTag: String, remaining: Int) {
        if (lastActiveAutoRoute != null || remaining <= 0 || executor.isShutdown) return
        // The group stream is driven by test history. Its final push can arrive
        // before URLTest stores the new selection, so request a fresh initial snapshot.
        executor.schedule({
            if (operation.get() == operationId && runtimeRunning && lastActiveAutoRoute == null) {
                observeAutoRoute(operationId, groupTag)
                refreshInitialAutoRoute(operationId, groupTag, remaining - 1)
            }
        }, 1, TimeUnit.SECONDS)
    }

    internal fun observeAutoRoute(operationId: Long, groupTag: String) {
        closeCommandClient()
        val options = io.nekohasekai.libbox.CommandClientOptions().apply {
            addCommand(Libbox.CommandGroup)
        }
        lateinit var client: CommandClient
        val clientHandler = object : CommandClientHandler {
            override fun connected() = Unit
            override fun disconnected(message: String) = Unit
            override fun initializeClashMode(modeList: StringIterator, currentMode: String) = Unit
            override fun setDefaultLogLevel(level: Int) = Unit
            override fun updateClashMode(newMode: String) = Unit
            override fun clearLogs() = Unit
            override fun writeConnectionEvents(events: ConnectionEvents) = Unit
            override fun writeLogs(messageList: LogIterator) = Unit
            override fun writeOutbounds(message: OutboundGroupItemIterator) = Unit
            override fun writeStatus(message: StatusMessage) = Unit

            override fun writeGroups(message: OutboundGroupIterator) {
                val selections = buildMap {
                    while (message.hasNext()) {
                        val group = message.next()
                        put(group.tag, group.selected)
                    }
                }
                if (groupTag !in selections) return
                val route = ActiveRouteSelection.resolveOutboundTag(groupTag, selections)
                    ?.let(ActiveRouteSelection::fromOutboundTag)
                runCatching {
                    executor.execute {
                        if (commandClient === client && operation.get() == operationId &&
                            SelectedRouteStore(this@ConnectVpnService).read().id == "auto" && lastActiveAutoRoute != route
                        ) publishActiveAutoRoute(route)
                    }
                }
            }
        }
        client = Libbox.newCommandClient(clientHandler, options)
        commandClient = client
        runCatching { client.connect() }
            .onFailure {
                Log.w(TAG, "Unable to observe selected auto route (${it.javaClass.simpleName})")
                if (commandClient === client) commandClient = null
                runCatching { client.disconnect() }
            }
    }

    internal fun publishActiveAutoRoute(route: ActiveRouteSelection?) {
        lastActiveAutoRoute = route
        val preferences = getSharedPreferences(STATE_PREFS, MODE_PRIVATE).edit()
        if (route == null) {
            preferences.remove(EXTRA_ACTIVE_ROUTE_KEY)
                .remove(EXTRA_ACTIVE_EXIT_COUNTRY)
                .remove(EXTRA_ACTIVE_OUTBOUND_TAG)
        } else {
            preferences.putString(EXTRA_ACTIVE_ROUTE_KEY, route.routeKey)
                .putString(EXTRA_ACTIVE_EXIT_COUNTRY, route.exitCountry)
                .putString(EXTRA_ACTIVE_OUTBOUND_TAG, route.outboundTag)
        }
        preferences.apply()
        sendBroadcast(
            Intent(ACTION_ACTIVE_ROUTE).setPackage(packageName)
                .putExtra(EXTRA_ACTIVE_ROUTE_KEY, route?.routeKey.orEmpty())
                .putExtra(EXTRA_ACTIVE_EXIT_COUNTRY, route?.exitCountry.orEmpty())
                .putExtra(EXTRA_ACTIVE_OUTBOUND_TAG, route?.outboundTag.orEmpty()),
        )
        if (started && runtimeRunning && VpnStateStore(this).read().phase == VpnPhase.CONNECTED) {
            updateNotification(formatConnectedNotificationText(route))
        }
    }

    internal fun closeCommandClient() {
        val client = commandClient ?: return
        commandClient = null
        runCatching { client.disconnect() }
    }

    internal fun setupLibbox() {
        if (libboxSetup) return
        synchronized(ConnectVpnService::class.java) {
            if (libboxSetup) return
            val probeProcess = this is RouteProbeVpnService
            val baseDirectory = if (probeProcess) File(filesDir, "route-probe") else filesDir
            val temporaryDirectory = if (probeProcess) File(cacheDir, "route-probe") else cacheDir
            check(baseDirectory.isDirectory || baseDirectory.mkdirs())
            check(temporaryDirectory.isDirectory || temporaryDirectory.mkdirs())
            val setup = SetupOptions().apply {
                basePath = baseDirectory.absolutePath
                workingPath = baseDirectory.absolutePath
                tempPath = temporaryDirectory.absolutePath
                fixAndroidStack = Build.VERSION.SDK_INT in 24..25
                debug = BuildConfig.DEBUG
                appVersion = BuildConfig.VERSION_NAME
                appMarketingVersion = BuildConfig.VERSION_NAME
                logMaxLines = 300
            }
            Libbox.setup(setup)
            libboxSetup = true
            Log.i(TAG, "libbox setup complete: basePath=${baseDirectory.absolutePath}")
        }
    }

    internal fun ensureLocalGeoRuleSets(): SplitTunnelProfile.LocalGeoRuleSets? =
        try {
            val geoDir = File(filesDir, "geo").apply { mkdirs() }
            val geositeFile = extractGeoAsset("geo/geosite-ru.srs", File(geoDir, "geosite-ru.srs"))
            val geoipFile = extractGeoAsset("geo/geoip-ru.srs", File(geoDir, "geoip-ru.srs"))
            SplitTunnelProfile.LocalGeoRuleSets(geositeFile.absolutePath, geoipFile.absolutePath)
        } catch (_: java.io.IOException) {
            null
        }

    internal fun extractGeoAsset(assetPath: String, target: File): File {
        val bytes = assets.open(assetPath).use { it.readBytes() }
        if (!target.isFile || target.length() != bytes.size.toLong()) {
            target.writeBytes(bytes)
        }
        return target
    }

    internal fun runtimeCachePath(): String {
        val directory = File(noBackupFilesDir, if (this is RouteProbeVpnService) "route-probe/sing-box" else "sing-box")
        check(directory.isDirectory || directory.mkdirs()) { "Не удалось создать локальное хранилище соединения" }
        check(directory.canWrite()) { "Нет доступа к локальному хранилищу соединения" }
        return File(directory, "cache.db").absolutePath
    }

    /**
     * `startOrReloadService` only confirms that libbox accepted the config.
     * Keep Android's full-route TUN only after one request has passed through it.
     */
    internal fun verifyTunnel(
        operationId: Long,
        openFluxOwner: String? = null,
        recoveryDeadline: Long? = null,
        retry: () -> Unit = {},
    ): Network {
        var lastError: Throwable? = null
        val now = android.os.SystemClock.elapsedRealtime()
        val leaseDeadline = openFluxExpiry?.let { now + maxOf(0L, it - System.currentTimeMillis() / 1000) * 1_000 }
        val deadline = minOf(now + CANARY_BUDGET_MILLIS, recoveryDeadline ?: Long.MAX_VALUE,
            leaseDeadline ?: Long.MAX_VALUE)
        val checkpoint = {
            synchronized(this) {
                ensureCurrent(operationId)
                if (openFluxOwner != null) {
                    if (OpenFluxProfileStore.owner(this) != openFluxOwner)
                        throw OpenFluxRouteException("Аккаунт изменён. Подключитесь заново")
                    if ((openFluxExpiry ?: 0) <= System.currentTimeMillis() / 1000)
                        throw OpenFluxRouteException("Профиль обхода истёк. Обновите подписку")
                }
            }
            if (android.os.SystemClock.elapsedRealtime() >= deadline)
                throw java.net.SocketTimeoutException("VPN verification timed out")
        }
        repeat(2) { attempt ->
            try {
                var vpnNetwork = currentVpnNetwork()
                while (vpnNetwork == null) {
                    checkpoint()
                    Thread.sleep(100)
                    vpnNetwork = currentVpnNetwork()
                }
                // A VPN-bound request already covers DNS and the selected exit. Running a full
                // latency benchmark first makes an unrelated probe outage fatal to startup.
                if (!appUsesTunnel) {
                    checkpoint()
                    val remaining = deadline - android.os.SystemClock.elapsedRealtime()
                    verifyHealthRoute(checkNotNull(healthSession), remaining.coerceIn(1, CANARY_TIMEOUT_MILLIS.toLong()).toInt())
                    checkpoint()
                    return vpnNetwork
                }
                val currentNetwork = vpnNetwork
                TunnelCanary.verifyAny(checkpoint = checkpoint) { endpoint ->
                    val remaining = deadline - android.os.SystemClock.elapsedRealtime()
                    if (remaining <= 0) throw java.net.SocketTimeoutException("VPN verification timed out")
                    val timeout = if (attempt == 0) 3_500L else CANARY_TIMEOUT_MILLIS.toLong()
                    verifyTunnelOnce(currentNetwork, endpoint.url, endpoint.expectedStatus, operationId, deadline,
                        minOf(timeout, remaining).toInt())
                }
                return currentNetwork
            } catch (error: Exception) {
                ensureCurrent(operationId)
                if (error is InterruptedException || error is java.util.concurrent.CancellationException) throw error
                if (error is OpenFluxRouteException) throw error
                lastError = error
                if (attempt == 0 && android.os.SystemClock.elapsedRealtime() + 250 < deadline) {
                    Thread.sleep(250)
                    checkpoint()
                    retry()
                }
            }
        }
        val reason = lastError?.let(::safeNetworkFailure) ?: "нет ответа"
        throw TunnelVerificationException(
            "Выбранный маршрут не прошёл HTTPS-проверку: $reason. Смените обход или повторите попытку.", lastError)
    }

    internal fun verifyTunTransport(vpnNetwork: Network, operationId: Long) {
        val deadline = android.os.SystemClock.elapsedRealtime() + HEALTH_TUN_BUDGET_MILLIS
        TunnelCanary.verifyAny(checkpoint = {
            ensureCurrent(operationId)
            if (android.os.SystemClock.elapsedRealtime() >= deadline)
                throw java.net.SocketTimeoutException("VPN tunnel check timed out")
        }) { endpoint ->
            verifyTunnelOnce(vpnNetwork, endpoint.url, endpoint.expectedStatus, operationId, deadline, HEALTH_TUN_TIMEOUT_MILLIS)
        }
    }

    internal fun currentVpnNetwork(): Network? =
        TunnelCanary.currentNetwork(ownedVpnNetworks(), previousVpnNetworks)?.first

    internal fun ownedVpnNetworks(): List<Pair<Network, String>> {
        val connectivity = getSystemService(ConnectivityManager::class.java)
        return connectivity.allNetworks.mapNotNull { network ->
            val capabilities = connectivity.getNetworkCapabilities(network) ?: return@mapNotNull null
            if (!capabilities.hasTransport(NetworkCapabilities.TRANSPORT_VPN) ||
                (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R && capabilities.ownerUid != applicationInfo.uid)
            ) return@mapNotNull null
            // Android can replace the TUN interface in place and keep the same Network.
            connectivity.getLinkProperties(network)?.interfaceName?.let { network to it }
        }
    }

    internal fun verifyTunnelOnce(vpnNetwork: android.net.Network, url: String, expectedStatus: Int?,
        operationId: Long, deadline: Long, timeoutMillis: Int) {
        // Bind the canary to this VPN generation. The process HTTP pool may still
        // contain sockets from the previous AWG/TUN network after a handoff.
        val connection = (vpnNetwork.openConnection(URL(url), java.net.Proxy.NO_PROXY) as HttpsURLConnection).apply {
            requestMethod = "GET"
            connectTimeout = timeoutMillis
            readTimeout = timeoutMillis
            instanceFollowRedirects = false
            useCaches = false
            setRequestProperty("Connection", "close")
            setRequestProperty("Cache-Control", "no-cache")
        }
        val endpointDeadline = minOf(deadline, android.os.SystemClock.elapsedRealtime() + timeoutMillis)
        val watchdog = canaryTimeoutExecutor.schedule({ runCatching { connection.disconnect() } },
            maxOf(1, endpointDeadline - android.os.SystemClock.elapsedRealtime()), TimeUnit.MILLISECONDS)
        try {
            synchronized(this) {
                ensureCurrent(operationId)
                activeCanary = connection
            }
            val status = connection.responseCode
            if (android.os.SystemClock.elapsedRealtime() >= endpointDeadline)
                throw java.net.SocketTimeoutException("VPN verification timed out")
            if (!TunnelCanary.acceptsHttpResponse(status, expectedStatus)) throw TunnelCanary.HttpFailure(status)
        } catch (error: Throwable) {
            Log.w(TAG, "VPN HTTPS verification host=${URL(url).host}: ${safeNetworkFailure(error)}")
            throw error
        } finally {
            watchdog.cancel(false)
            synchronized(this) {
                if (activeCanary === connection) activeCanary = null
            }
            connection.disconnect()
        }
    }

    @Synchronized
    internal fun fail(message: String) {
        VpnRecoveryReceiver.disable(this)
        publishStatus(VpnPhase.ERROR, "Ошибка запуска соединения", message)
        runCatching { updateNotification(message) }
            .onFailure { Log.w(TAG, "Failed to update error notification", it) }
        closeTunnelRuntime()
        runCatching { tunnel?.close() }
        tunnel = null
        started = false
        runtimeRunning = false
        releaseWakeLock()
        stopForegroundCompat()
        stopSelf()
    }

    @Synchronized
    internal fun stopTunnel() {
        if (!started && commandServer == null && tunnel == null && awgProxy == null && openFluxProxy == null && !l3apRunning) {
            runtimeRunning = false
            releaseWakeLock()
            stopForegroundCompat()
            return
        }
        LocalTrafficRecorder.sample(this)
        closeTunnelRuntime()
        runCatching { tunnel?.close() }
        tunnel = null
        started = false
        runtimeRunning = false
        releaseWakeLock()
        stopForeground(STOP_FOREGROUND_REMOVE)
        if (VpnStateStore(this).read().phase != VpnPhase.ERROR) {
            publishStatus(VpnPhase.IDLE, VpnStateStore.IDLE_TITLE)
        }
    }

    @Synchronized
    internal fun closeTunnelRuntime() {
        verifiedTunnel = null
        verifiedRouteId = null
        unregisterPowerStateReceiver()
        healthCheck?.cancel(false)
        healthCheck = null
        monitoredRoute = null
        healthSession = null
        lastHealthSuccessAt = 0L
        closeLocalBypass()
        stopTunnelXray()
        runCatching { activeCanary?.disconnect() }
        activeCanary = null
        closeCommandClient()
        publishActiveAutoRoute(null)
        runCatching { commandServer?.closeService() }
            .onFailure { Log.w(TAG, "Failed to close core service", it) }
        runCatching { commandServer?.close() }
        commandServer = null
        runCatching { awgProxy?.close() }
        awgProxy = null
        openFluxMonitor?.cancel(true)
        openFluxMonitor = null
        runCatching { openFluxProxy?.close() }
        openFluxProxy = null
        openFluxExpiry = null
        stopTunnelL3ap()
        activeRuntimeConfig = null
    }

    internal fun publishFailure(error: Throwable) {
        publishStatus(VpnPhase.ERROR, "Ошибка запуска соединения", errorMessage(error, "Не удалось запустить соединение"))
    }

    internal fun publishStatus(phase: VpnPhase, status: String, error: String? = null) {
        VpnStateStore(this).write(phase, status, error)
        val intent = Intent(ACTION_STATUS)
            .setPackage(packageName)
            .putExtra(EXTRA_STATUS, status)
            .putExtra(STATE_PHASE, phase.name)
        if (!error.isNullOrBlank()) intent.putExtra(EXTRA_ERROR, error)
        sendBroadcast(intent)
    }

    internal fun errorMessage(error: Throwable, fallback: String): String =
        when {
            error is LocalBypassException -> error.message ?: fallback
            error is OpenFluxRouteException || error is OpenFluxUnavailableException -> error.message ?: fallback
            error is TunnelVerificationException -> error.message ?: fallback
            error is java.net.UnknownHostException -> "Не удалось найти сервер. Проверьте сеть и повторите подключение."
            error.message == "Нет доступной физической сети" -> "Нет доступной сети. Проверьте Wi-Fi или мобильный интернет."
            error.message.orEmpty().contains("проверочный сайт ответил HTTP") -> error.message.orEmpty()
            error.message.orEmpty().contains("DNS через соединение не отвечает") -> error.message.orEmpty()
            error.message.orEmpty().contains("Проверка соединения не прошла") -> error.message.orEmpty()
            errorChainContains(error, "timeout") || errorChainContains(error, "timed out") ->
                "Проверка соединения не завершилась вовремя. Проверьте выбранный маршрут и повторите попытку."
            errorChainContains(error, "unexpected end of stream") ||
                errorChainContains(error, "connection reset") ||
                errorChainContains(error, "broken pipe") ->
                "Соединение оборвалось во время проверки. Повторите попытку."
            else -> fallback
        }

    internal fun safeNetworkFailure(error: Throwable): String = when {
        error is TunnelCanary.HttpFailure -> "проверочный сайт ответил HTTP ${error.status}"
        error is java.net.UnknownHostException -> "DNS через VPN не отвечает"
        error is javax.net.ssl.SSLException -> "не удалось установить защищённое HTTPS-соединение"
        errorChainContains(error, "timeout") || errorChainContains(error, "timed out") ->
            "проверка не завершилась вовремя"
        errorChainContains(error, "unexpected end of stream") ||
            errorChainContains(error, "connection reset") ||
            errorChainContains(error, "broken pipe") ->
            "соединение оборвалось во время проверки"
        else -> "не удалось выполнить HTTPS-проверку"
    }

    internal fun errorChainContains(error: Throwable, needle: String): Boolean {
        var current: Throwable? = error
        repeat(8) {
            if (current?.message.orEmpty().contains(needle, ignoreCase = true)) return true
            current = current?.cause
        }
        return false
    }

    internal fun buildForegroundNotification(text: String): Notification {
        notificationText = text
        val manager = getSystemService(NotificationManager::class.java)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O && !notificationChannelCreated) {
            manager.createNotificationChannel(
                NotificationChannel(CHANNEL_ID, "deytt./connect", NotificationManager.IMPORTANCE_LOW),
            )
            notificationChannelCreated = true
        }
        val openIntent = (packageManager.getLaunchIntentForPackage(packageName)
            ?: Intent(this, MainActivity::class.java))
            .addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP or Intent.FLAG_ACTIVITY_CLEAR_TOP)
        val openApp = PendingIntent.getActivity(
            this,
            0,
            openIntent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
        val stopAction = if (routeProbeOnly) ACTION_CANCEL_ROUTE_PROBE else ACTION_STOP
        val stopTitle = if (routeProbeOnly) "Отменить проверку" else "Отключить"
        val disconnectIntent = Intent(this, if (routeProbeOnly) RouteProbeVpnService::class.java else ConnectVpnService::class.java)
            .setAction(stopAction)
        if (routeProbeOnly) activeRouteProbeRequestId?.let { requestId ->
            disconnectIntent.putExtra(RouteProbeClient.EXTRA_REQUEST_ID, requestId)
        }
        val disconnect = PendingIntent.getService(
            this,
            NOTIFICATION_ID + 1,
            disconnectIntent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
        val restore = PendingIntent.getService(
            this,
            NOTIFICATION_ID + 2,
            Intent(this, ConnectVpnService::class.java).setAction(ACTION_RESTORE_NOTIFICATION),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
        val notificationBuilder = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            Notification.Builder(this, CHANNEL_ID)
        } else {
            @Suppress("DEPRECATION")
            Notification.Builder(this)
        }
        val notification = notificationBuilder
            .setContentTitle("deytt./connect")
            .setContentText(text)
            .setSmallIcon(R.drawable.ic_stat_vpn)
            .setContentIntent(openApp)
            .setOngoing(true)
            .setAutoCancel(false)
            .setCategory(Notification.CATEGORY_SERVICE)
            .setDeleteIntent(restore)
            .setOnlyAlertOnce(true)
            .addAction(
                Notification.Action.Builder(
                    Icon.createWithResource(this, R.drawable.ic_stat_vpn),
                    stopTitle,
                    disconnect,
                ).build(),
            )
            .build()
        // Keep the foreground indicator visible until the explicit disconnect
        // action or service stop. setOngoing protects the normal path; the
        // NO_CLEAR flag covers OEM notification shade implementations that
        // otherwise expose a swipe affordance for VPN services.
        notification.flags = notification.flags or Notification.FLAG_NO_CLEAR
        check(notification.flags and Notification.FLAG_ONGOING_EVENT != 0) {
            "Foreground notification must be ongoing"
        }
        check(notification.flags and Notification.FLAG_AUTO_CANCEL == 0) {
            "Foreground notification must not auto-cancel"
        }
        check(!ForegroundNotificationContract.isUserClearable(notification.flags)) {
            "Foreground notification must not be user-clearable"
        }
        return notification
    }

    internal fun startForegroundCompat(text: String) {
        val notification = buildForegroundNotification(text)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
            startForeground(NOTIFICATION_ID, notification, android.content.pm.ServiceInfo.FOREGROUND_SERVICE_TYPE_SYSTEM_EXEMPTED)
        } else {
            @Suppress("DEPRECATION")
            startForeground(NOTIFICATION_ID, notification)
        }
    }

    internal fun stopForegroundCompat() {
        stopForeground(STOP_FOREGROUND_REMOVE)
    }

    internal fun updateNotification(text: String) {
        if (!started) return
        runCatching {
            getSystemService(NotificationManager::class.java)
                ?.notify(NOTIFICATION_ID, buildForegroundNotification(text))
        }.onFailure { Log.w(TAG, "Unable to update foreground notification", it) }
    }

    internal fun prefixIterator(iterator: RoutePrefixIterator): List<Pair<String, Int>> {
        val result = mutableListOf<Pair<String, Int>>()
        while (iterator.hasNext()) {
            val prefix = iterator.next()
            result += prefix.address() to prefix.prefix()
        }
        return result
    }

    internal fun stringIterator(iterator: StringIterator): List<String> {
        val result = mutableListOf<String>()
        while (iterator.hasNext()) result += iterator.next()
        return result
    }

}
