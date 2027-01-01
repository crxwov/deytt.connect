package space.deytt.connect

import android.content.Context
import android.net.Network
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.widget.LinearLayout
import android.widget.TextView
import androidx.core.widget.doAfterTextChanged
import space.deytt.connect.DeyttUi.mono
import space.deytt.connect.DeyttUi.pressFeedback
import space.deytt.connect.DeyttUi.ripple
import space.deytt.connect.AppLanguage.uiCopy
import space.deytt.connect.DeyttUi.dp
import space.deytt.connect.DeyttUi.rounded
import space.deytt.connect.DeyttUi.text
import java.util.Locale

internal class HomeMetricsCoordinator(
    private val host: MainActivity,
    private val getSelectedRoute: () -> SelectedRoute = { SelectedRouteStore(host).read() },
    private val getRouteCatalog: () -> List<DeyttRoute> = {
        val config = SubscriptionStore(host).readCurrent()
        if (config != null) RouteCatalog.from(config, AwgProfileStore(host).profiles(), OpenFluxProfileStore(host).profiles(host)) else emptyList()
    },
    private val getSubscriptionContent: () -> String? = { SubscriptionStore(host).readCurrent() },
    private val getCurrentPhase: () -> VpnPhase? = { null },
    private val showHomeMetricExplanation: (speed: Boolean) -> Unit = {},
    private val isTrafficExplanationShowing: () -> Boolean = { false },
    private val isHomeSelected: () -> Boolean = { true },
    private val isHomeConnectQueued: () -> Boolean = { false },
    private val isTemporaryAwgMeasurement: () -> Boolean = { false },
    private val onTrafficActiveChanged: ((Boolean) -> Unit)? = null,
    private val getAutoRouteKey: () -> String? = { null },
    private val getAutoOutboundTag: () -> String? = { null },
    private val getRouteTitleView: (() -> TextView?)? = null,
    private val getEgressCountryCode: () -> String? = { null },
) {
    companion object {
        const val SELECTED_ROUTE_LATENCY_INTERVAL_MS = 5_000L
        private const val TRAFFIC_ACCOUNTING_INTERVAL_MS = 5_000L
    }

    private fun dp(value: Int): Int = host.dp(value)
    private fun uiCopy(value: String): String = host.uiCopy(value)

    lateinit var latencyText: TextView
    lateinit var downloadText: TextView
    lateinit var pingValueProgress: InlineMetricProgress
    lateinit var speedValueProgress: InlineMetricProgress
    var onQualityStripUpdated: (() -> Unit)? = null

    fun isQualityStripInitialized(): Boolean = ::latencyText.isInitialized && ::downloadText.isInitialized

    private var latencyProgress: Long? = null
    private var latencyError = false
    private var connectionLatency: Long? = null
    private var connectionSpeed: Long? = null
    private var speedProgress: Long? = null
    private var latencyFailures = 0
    private var speedFailures = 0
    private var confirmingSlowPair = false
    private var speedError: String? = null
    private var pingBypassed = false
    private var speedBypassed = false
    private var latencyAttemptAt = 0L
    private var speedAttemptAt = 0L
    var homeSpeedInFlight = false
        private set
    var selectedRouteLatencyInFlight = false
        private set
    var mapTrafficActive = false
        private set

    @Volatile var homeSpeedForeground = false
    @Volatile var homeSpeedOnHome = true
    @Volatile private var homeSpeedGeneration = 0
    private var latencyGeneration = 0
    var homeConnectionGeneration = 0L
    private var connectionConfigurationGeneration = -1L
    private var connectionConfiguration: String? = null
    private var probeKey: HomeRouteMetricKey? = null

    private val selectedRouteLatencyHandler = Handler(Looper.getMainLooper())
    private val trafficAccountingHandler = Handler(Looper.getMainLooper())
    private var trafficSample: java.util.concurrent.Future<*>? = null
    private var selectedRouteLatencyFuture: java.util.concurrent.Future<*>? = null
    private var homeSpeedFuture: java.util.concurrent.Future<*>? = null
    private var fingerprintSource: String? = null
    private var cachedProfileFingerprint: String? = null

    private val trafficAccountingTick = object : Runnable {
        override fun run() {
            if (!homeSpeedForeground || host.isFinishing || host.isDestroyed) return
            if (trafficSample?.isDone != false) {
                val context = host.applicationContext
                trafficSample = LatencyExecutor.pool.submit {
                    if (ConnectVpnService.isRunning() || AwgTunnelController.isRunning()) LocalTrafficRecorder.sample(context)
                }
            }
            trafficAccountingHandler.postDelayed(this, TRAFFIC_ACCOUNTING_INTERVAL_MS)
        }
    }

    val selectedRouteLatencyTick = object : Runnable {
        override fun run() {
            if (host.isFinishing || host.isDestroyed) return
            refreshHomeMeasurements()
            selectedRouteLatencyHandler.postDelayed(this, SELECTED_ROUTE_LATENCY_INTERVAL_MS)
        }
    }

    fun startTrafficAccounting() {
        trafficAccountingHandler.removeCallbacks(trafficAccountingTick)
        trafficAccountingHandler.post(trafficAccountingTick)
    }

    fun stopTrafficAccounting() {
        trafficAccountingHandler.removeCallbacks(trafficAccountingTick)
    }
    private fun startSelectedRouteLatencyTick() {
        selectedRouteLatencyHandler.removeCallbacks(selectedRouteLatencyTick)
        selectedRouteLatencyHandler.postDelayed(selectedRouteLatencyTick, SELECTED_ROUTE_LATENCY_INTERVAL_MS)
    }
    fun stopSelectedRouteLatencyTick() { selectedRouteLatencyHandler.removeCallbacks(selectedRouteLatencyTick) }

    fun buildQualityStrip(): View = LinearLayout(host).apply {
        orientation = LinearLayout.HORIZONTAL
        gravity = Gravity.CENTER_VERTICAL
        setPadding(0, dp(2), 0, dp(2))
        val material = DeyttUi.style == InterfaceStyle.MATERIAL
        fun metric(label: String, value: TextView, tagName: String, onClick: () -> Unit) = LinearLayout(host).apply {
            tag = tagName
            if (material) {
                val ping = tagName == "home-latency"
                val fill = if (DeyttUi.materialDark) {
                    if (ping) 0xFF392F4D.toInt() else DeyttUi.SURFACE_2
                } else if (ping) 0xFFE5DAFB.toInt() else 0xFFE9E2F8.toInt()
                background = host.rounded(fill, 26f)
            }
            orientation = LinearLayout.VERTICAL
            gravity = Gravity.START or Gravity.CENTER_VERTICAL
            minimumHeight = dp(68)
            foreground = host.ripple(DeyttUi.CONTROL_RADIUS)
            setPadding(dp(if (material) 18 else 12), 0, dp(12), 0)
            isClickable = true
            isFocusable = true
            addView(LinearLayout(host).apply {
                gravity = Gravity.CENTER_VERTICAL
                addView(host.text(label, 11f, DeyttUi.MUTED), LinearLayout.LayoutParams(0, -2, 1f))
            })
            value.minHeight = dp(29)
            value.fontFeatureSettings = "tnum"
            value.gravity = Gravity.START or Gravity.CENTER_VERTICAL
            var showingNumber = true
            value.doAfterTextChanged { editable ->
                val content = editable.toString()
                val measured = content == "—" || content.firstOrNull()?.isDigit() == true || content.startsWith("↓")
                if (measured != showingNumber) {
                    showingNumber = measured
                    value.textSize = if (measured) 20f else 13f
                }
            }
            addView(value, LinearLayout.LayoutParams(-1, -2).apply { topMargin = dp(2) })
            setOnClickListener { onClick() }
            host.pressFeedback(this)
        }
        latencyText = host.text("—", 20f, DeyttUi.TEXT, android.graphics.Typeface.BOLD).apply {
            maxLines = 1
            ellipsize = android.text.TextUtils.TruncateAt.END
            gravity = Gravity.START
            setOnClickListener { showHomeMetricExplanation(false) }
        }
        pingValueProgress = InlineMetricProgress(latencyText)
        addView(metric(uiCopy("Задержка"), latencyText, "home-latency") { showHomeMetricExplanation(false) }, LinearLayout.LayoutParams(0, -2, 1f))
        if (material) addView(android.widget.Space(host), LinearLayout.LayoutParams(dp(8), 1))
        else addView(View(host).apply { setBackgroundColor(DeyttUi.LINE) }, LinearLayout.LayoutParams(dp(1), dp(44)))
        downloadText = host.text("—", 20f, DeyttUi.TEXT, android.graphics.Typeface.BOLD).apply {
            maxLines = 1
            ellipsize = android.text.TextUtils.TruncateAt.END
        }
        speedValueProgress = InlineMetricProgress(downloadText)
        addView(metric("Скорость", downloadText, "home-speed") { showHomeMetricExplanation(true) }, LinearLayout.LayoutParams(0, -2, 1f))
    }

    fun updateQualityStrip() {
        if (!::downloadText.isInitialized || !::latencyText.isInitialized) return
        val selected = getSelectedRoute()
        val routes = getRouteCatalog()
        val route = routes.firstOrNull { it.id == selected.id }
        val connected = getCurrentPhase() == VpnPhase.CONNECTED
        getRouteTitleView?.invoke()?.let { titleView ->
            val label = when (route?.protocol) {
                RouteProtocol.AUTO -> {
                    val activeTag = getAutoOutboundTag()
                    val activeRoute = ActiveRouteSelection.configuredAutoRoute(selected, activeTag, routes, connected)
                    val egressCode = if (connected) {
                        getEgressCountryCode()?.trim()?.uppercase(Locale.ROOT)
                            ?.takeIf(RouteCatalog::isCountryCode)
                    } else null
                    when {
                        activeRoute != null -> "auto · ${ActiveRouteSelection.autoRouteLabel(activeRoute)}"
                        connected && activeTag == XrayRouteProfile.AUTO_TAG && egressCode != null ->
                            "auto · ${RouteCatalog.displayCode(egressCode)}./$serverAutoProtocol"
                        connected && activeTag == XrayRouteProfile.AUTO_TAG -> "auto · $serverAutoProtocol"
                        connected && egressCode != null -> "auto · ${RouteCatalog.displayCode(egressCode)}./$serverAutoProtocol"
                        connected -> uiCopy("определяем ноду…")
                        else -> "auto"
                    }
                }
                RouteProtocol.LTE -> if (AppLanguage.current(host) == AppLanguage.EN) "./whitelist" else "./белые списки"
                RouteProtocol.VLESS, RouteProtocol.TROJAN -> ActiveRouteSelection.autoRouteLabel(route)
                else -> route?.let { "${it.countryCode.lowercase()}./${uiCopy(it.protocol.title).replace(" ", "")}" } ?: uiCopy(selected.title)
            }
            if (DeyttUi.style == InterfaceStyle.MATERIAL && AppLanguage.current(host) == AppLanguage.RU) {
                titleView.visibility = if (label == "auto") View.GONE else View.VISIBLE
            }
            if (titleView.text.toString() != label) titleView.text = label
        }
        val metricKey = currentHomeRouteMetricKey(selected)
        if (!connected || probeKey != metricKey) clearHomeMetricSamples()
        val stored = metricKey?.takeUnless { connected }?.let { RouteQualityStore.read(host, it.routeId, it.configurationFingerprint) }
        val fresh = metricKey?.takeUnless { connected }?.let { RouteQualityStore.read(host, it.routeId, it.configurationFingerprint, freshOnly = true) }
        val probing = connected && metricKey != null && probeKey == metricKey
        val liveLatency = latencyProgress.takeIf { probing && selectedRouteLatencyInFlight }
        val latencyStale = stored?.latencyMillis != null && fresh?.latencyMillis == null && liveLatency == null
        val speedStale = stored?.downloadBytesPerSecond != null && fresh?.downloadBytesPerSecond == null
        val latency = liveLatency ?: connectionLatency.takeIf { probing } ?: stored?.latencyMillis
        val speed = speedProgress.takeIf { probing && homeSpeedInFlight }
            ?: connectionSpeed.takeIf { probing } ?: stored?.downloadBytesPerSecond
        val speedNeedsLogin = HomeMetricPresentation.speedNeedsLogin(connected, metricKey)
        val en = AppLanguage.current(host) == AppLanguage.EN
        val latencyLoading = probing && selectedRouteLatencyInFlight
        val speedLoading = probing && homeSpeedInFlight
        val prevDownload = downloadText.text?.toString()
        val prevLatency = latencyText.text?.toString()
        val nextDownload = HomeMetricPresentation.speedLabel(speed, speedBypassed, speedNeedsLogin, speedError != null, en)
        val nextLatency = HomeMetricPresentation.latencyLabel(latency, pingBypassed, latencyError, en)
        if (prevDownload != nextDownload) downloadText.text = nextDownload
        if (prevLatency != nextLatency) latencyText.text = nextLatency
        if (prevDownload == "—" && nextDownload != "—") {
            with(DeyttUi) { host.animateMetricPop(downloadText) }
        }
        if (prevLatency == "—" && nextLatency != "—") {
            with(DeyttUi) { host.animateMetricPop(latencyText) }
        }
        latencyText.setTextColor(when {
            pingBypassed -> DeyttUi.AMBER
            latencyStale -> DeyttUi.MUTED
            latencyError && latency == null -> DeyttUi.CORAL
            latencyLoading && latency == null -> DeyttUi.SKY
            latency != null -> HomeMetricPresentation.latencyColor(latency)
            else -> DeyttUi.MUTED
        })
        downloadText.setTextColor(when {
            speedStale -> DeyttUi.MUTED
            speedError != null && speed == null -> DeyttUi.CORAL
            else -> DeyttUi.TEXT
        })
        downloadText.contentDescription = when {
            speedBypassed -> uiCopy("Скорость не измеряется: приложение исключено из VPN текущими настройками обхода")
            speedNeedsLogin -> if (en) "Sign in to Telegram to measure speed" else "Для замера скорости войдите через Telegram"
            speedError != null && speed == null -> speedError
            speed != null && speedStale -> uiCopy("Последнее измерение скорости устарело")
            speed != null -> if (en) "Download speed: " + downloadText.text else "Скорость загрузки: " + downloadText.text
            speedLoading -> if (en) "Measuring download speed" else "Идёт замер скорости"
            else -> uiCopy("Скорость проверяется после подключения")
        }
        latencyText.contentDescription = when {
            pingBypassed -> uiCopy("HTTPS-отклик не проходит через VPN при текущих настройках обхода")
            latency != null && latencyStale -> uiCopy("Последнее измерение HTTPS-отклика устарело")
            latency != null -> if (en) "HTTPS response: $latency milliseconds" else "HTTPS-отклик: $latency миллисекунд"
            latencyError -> uiCopy("Отклик: нет ответа через выбранный маршрут")
            latencyLoading -> if (en) "Measuring HTTPS response" else "Идёт замер HTTPS-отклика"
            else -> uiCopy("Отклик проверяется после подключения")
        }
        pingValueProgress.setLoading(latencyLoading)
        speedValueProgress.setLoading(speedLoading)
        onQualityStripUpdated?.invoke()
    }

    private fun currentHomeRouteMetricKey(selected: SelectedRoute): HomeRouteMetricKey? {
        val routes = getRouteCatalog()
        val auto = selected.protocol == RouteProtocol.AUTO
        val connected = getCurrentPhase() == VpnPhase.CONNECTED
        val activeTag = getAutoOutboundTag()
        val route = if (auto && connected) {
            ActiveRouteSelection.configuredAutoRoute(selected, activeTag, routes, connected)
                ?: routes.firstOrNull { it.id == selected.id }?.takeIf { activeTag == XrayRouteProfile.AUTO_TAG }
        } else routes.firstOrNull { it.id == selected.id }
        if (route == null || route.engine == TunnelEngine.LOCAL) return null
        return HomeRouteMetricKey(
            routeId = route.id,
            sessionToken = TelegramSessionStore.read(host),
            configTag = route.configTag,
            activeAutoRouteKey = getAutoRouteKey().takeIf { auto },
            activeAutoOutboundTag = getAutoOutboundTag().takeIf { auto },
            connectionGeneration = homeConnectionGeneration,
            configurationFingerprint = RouteQualityStore.configurationKey(host, route, currentProfileFingerprint()),
            uplinkGeneration = ConnectVpnService.uplinkGeneration,
        )
    }

    private fun selectedRouteConfiguration(selected: SelectedRoute): String? =
        getRouteCatalog().firstOrNull { it.id == selected.id }?.let {
            RouteQualityStore.configurationKey(host, it, currentProfileFingerprint())
        }

    private var autoProtocolSource: String? = null
    private var cachedServerAutoProtocol = "vless"

    private val serverAutoProtocol: String
        get() {
            val config = getSubscriptionContent()
            if (config !== autoProtocolSource) {
                autoProtocolSource = config
                val transport = config?.let {
                    runCatching { XrayRouteProfile.describeTransports(org.json.JSONObject(it))[XrayRouteProfile.AUTO_TAG] }.getOrNull()
                }
                cachedServerAutoProtocol = transport?.let { "vless+$it" } ?: "vless"
            }
            return cachedServerAutoProtocol
        }

    private fun currentProfileFingerprint(): String {
        val configuration = getSubscriptionContent().orEmpty()
        if (configuration !== fingerprintSource) {
            fingerprintSource = configuration
            cachedProfileFingerprint = RouteQualityStore.configurationFingerprint(configuration)
        }
        return cachedProfileFingerprint.orEmpty()
    }

    fun clearHomeMetricSamples() {
        if (probeKey == null) return
        cancelSelectedRouteLatency()
        cancelHomeRouteDownload()
        probeKey = null
        latencyError = false
        speedError = null
        pingBypassed = false
        speedBypassed = false
        latencyAttemptAt = 0L
        speedAttemptAt = 0L
        latencyFailures = 0
        speedFailures = 0
        confirmingSlowPair = false
        connectionLatency = null
        connectionSpeed = null
    }

    fun cancelHomeRouteDownload() {
        if (homeSpeedInFlight) speedAttemptAt = 0L
        homeSpeedGeneration++
        homeSpeedFuture?.cancel(true)
        homeSpeedFuture = null
        homeSpeedInFlight = false
        speedProgress = null
    }

    fun cancelSelectedRouteLatency() {
        if (selectedRouteLatencyInFlight) latencyAttemptAt = 0L
        latencyGeneration++
        selectedRouteLatencyFuture?.cancel(true)
        selectedRouteLatencyFuture = null
        selectedRouteLatencyInFlight = false
        latencyProgress = null
    }

    fun scheduleHomeMeasurements() {
        if (getCurrentPhase() == VpnPhase.CONNECTED && connectionConfigurationGeneration != homeConnectionGeneration) {
            connectionConfigurationGeneration = homeConnectionGeneration
            connectionConfiguration = selectedRouteConfiguration(getSelectedRoute())
        }
        refreshHomeMeasurements()
        startSelectedRouteLatencyTick()
    }

    fun updateMapTraffic() {
        setMapTrafficActive(homeSpeedForeground && !isTrafficExplanationShowing() && isHomeSelected() &&
            getCurrentPhase() == VpnPhase.CONNECTED &&
            (ConnectVpnService.isRunning() || AwgTunnelController.isRunning()))
    }

    fun setMapTrafficActive(active: Boolean) {
        if (mapTrafficActive == active) return
        mapTrafficActive = active
        onTrafficActiveChanged?.invoke(active)
    }

    fun formatBytes(value: Long): String {
        val english = AppLanguage.current(host) == AppLanguage.EN
        if (value <= 0) return if (english) "0 B" else "0 Б"
        val units = if (english) arrayOf("B", "KB", "MB", "GB", "TB") else arrayOf("Б", "КБ", "МБ", "ГБ", "ТБ")
        var amount = value.toDouble()
        var unit = 0
        while (amount >= 1024 && unit < units.lastIndex) {
            amount /= 1024
            unit++
        }
        return if (unit == 0) "${amount.toLong()} ${units[unit]}" else String.format(Locale.US, "%.1f %s", amount, units[unit])
    }

    fun formatLatency(milliseconds: Long): String =
        if (AppLanguage.current(host) == AppLanguage.EN) "$milliseconds ms" else "$milliseconds мс"

    fun buildTrafficSummary(): View {
        val metadata = SubscriptionMetadataStore(host).read()
        val uploaded = metadata.uploadBytes.coerceAtLeast(0)
        val downloaded = metadata.downloadBytes.coerceAtLeast(0)
        val used = (uploaded.toDouble() + downloaded.toDouble()).coerceAtMost(Long.MAX_VALUE.toDouble()).toLong()
        val panel = LinearLayout(host).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(16), dp(13), dp(16), dp(14))
            background = host.rounded(DeyttUi.SURFACE, 18f, DeyttUi.LINE)
        }
        panel.addView(LinearLayout(host).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            addView(host.mono("ТРАФИК ПОДПИСКИ", 8f, DeyttUi.MUTED, 600), LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
            addView(host.text(if (metadata.totalBytes > 0) "из ${formatBytes(metadata.totalBytes)}" else "без лимита", 10f, DeyttUi.MUTED))
        })
        panel.addView(LinearLayout(host).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            addView(host.text(formatBytes(used), 19f, DeyttUi.TEXT, android.graphics.Typeface.BOLD), LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f).apply { topMargin = dp(5) })
            addView(host.text(if (used > 0) "передано" else "нет данных", 10f, DeyttUi.MUTED).apply { setPadding(0, dp(5), 0, 0) })
        })
        val usageDesc = if (metadata.totalBytes > 0) {
            "Использовано ${formatBytes(used)} из ${formatBytes(metadata.totalBytes)}. Скачано ${formatBytes(downloaded)}, отправлено ${formatBytes(uploaded)}."
        } else {
            "Передано ${formatBytes(used)} без заданного лимита. Скачано ${formatBytes(downloaded)}, отправлено ${formatBytes(uploaded)}."
        }
        panel.addView(TrafficUsageBar(host, uploaded, downloaded, metadata.totalBytes, uiCopy(usageDesc)), LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(6)).apply { topMargin = dp(10) })
        val legend = LinearLayout(host).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(0, dp(8), 0, 0)
            addView(host.text("↓ ${formatBytes(downloaded)}", 10f, DeyttUi.SKY), LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
            addView(host.text("↑ ${formatBytes(uploaded)}", 10f, DeyttUi.MINT))
        }
        panel.addView(legend)
        return panel
    }

    fun refreshHomeMeasurements(force: Boolean = false, forceSpeed: Boolean = force): Boolean {
        // The regular tick resumes once profile downloads stop competing with the probe.
        if (!force && !forceSpeed && host.subscriptionRefreshCoordinator.subscriptionRefreshInFlight) return false
        if (!isQualityStripInitialized() || !homeSpeedForeground || !homeSpeedOnHome ||
            !isHomeSelected() || host.isFinishing || host.isDestroyed ||
            getCurrentPhase() != VpnPhase.CONNECTED || isHomeConnectQueued() ||
            isTemporaryAwgMeasurement() || RouteProbeClient.isRunning(host)
        ) return false
        val selected = getSelectedRoute()
        val key = currentHomeRouteMetricKey(selected) ?: return false
        if (connectionConfiguration == null) {
            connectionConfigurationGeneration = homeConnectionGeneration
            connectionConfiguration = selectedRouteConfiguration(selected)
        }
        if (ConnectVpnService.isRunning() && ConnectVpnService.verifiedRouteId != selected.id) return false
        if (!ConnectVpnService.isRunning() && !AwgTunnelController.isRunning()) return false
        if (probeKey != key) {
            clearHomeMetricSamples()
            probeKey = key
        }
        val network = ConnectVpnService.measurementNetwork(host)
        if (network == null) {
            cancelSelectedRouteLatency()
            cancelHomeRouteDownload()
            pingBypassed = true
            speedBypassed = true
            updateQualityStrip()
            return false
        }
        pingBypassed = false
        speedBypassed = false

        // A simultaneous download distorts the RTT, including on a manual refresh.
        if (homeSpeedInFlight || selectedRouteLatencyInFlight) return false
        val now = SystemClock.elapsedRealtime()
        if (force) confirmingSlowPair = false
        val confirm = !force && !forceSpeed && HomeMetricPresentation.shouldConfirmSlowPair(
            connectionLatency, connectionSpeed, now - speedAttemptAt, confirmingSlowPair,
        )
        if (confirm) confirmingSlowPair = true
        val measureLatency = HomeMetricPresentation.shouldRefresh(
            connectionLatency != null, selectedRouteLatencyInFlight, force || confirm,
            latencyAttemptAt, now, HomeMetricPresentation.retryDelayMillis(latencyFailures),
        )
        val token = key.sessionToken?.takeIf(String::isNotBlank)
        val measureSpeed = !measureLatency && token != null && HomeMetricPresentation.shouldRefresh(
            connectionSpeed != null, homeSpeedInFlight, forceSpeed,
            speedAttemptAt, now, HomeMetricPresentation.retryDelayMillis(speedFailures),
        )

        val ownsRoute = {
            !host.isFinishing && !host.isDestroyed && getCurrentPhase() == VpnPhase.CONNECTED &&
                currentHomeRouteMetricKey(getSelectedRoute()) == key && !isHomeConnectQueued() &&
                !isTemporaryAwgMeasurement() && !RouteProbeClient.isRunning(host) &&
                ConnectVpnService.measurementNetwork(host) == network
        }
        if (measureLatency) {
            latencyAttemptAt = now
            measureHomeResponse(key, network, forceSpeed || confirm, ownsRoute)
        }
        token?.takeIf { measureSpeed }?.let { accessToken ->
            speedAttemptAt = now
            measureHomeSpeed(key, network, accessToken, ownsRoute)
        }
        if (measureLatency || measureSpeed) updateQualityStrip()
        return measureLatency || measureSpeed
    }

    private fun measureHomeResponse(key: HomeRouteMetricKey, network: Network, forceSpeed: Boolean, ownsRoute: () -> Boolean) {
        val generation = ++latencyGeneration
        val samples = mutableListOf<Long>()
        val method = RouteProbePreferences.method(host)
        latencyError = false
        latencyProgress = null
        selectedRouteLatencyInFlight = true
        selectedRouteLatencyFuture = LatencyExecutor.pool.submit {
            val result = runCatching {
                RouteProxyProbe.measureThroughSystemVpn(
                    method,
                    network,
                    sampleCount = RouteProxyProbe.HOME_LATENCY_SAMPLE_COUNT,
                ) { _, sample ->
                    if (sample != null && RouteProbeStatistics.isValidLatencyMillis(sample)) host.runOnUiThread {
                        if (generation != latencyGeneration || !selectedRouteLatencyInFlight || !ownsRoute()) return@runOnUiThread
                        samples += sample
                        latencyProgress = RouteProbeStatistics.medianLatencyMillis(samples)
                        updateQualityStrip()
                    }
                }
            }.getOrNull()?.takeIf(RouteProbeStatistics::isValidLatencyMillis)
            host.runOnUiThread {
                if (generation != latencyGeneration) return@runOnUiThread
                selectedRouteLatencyInFlight = false
                selectedRouteLatencyFuture = null
                val measured = result ?: latencyProgress
                latencyProgress = null
                if (host.isFinishing || host.isDestroyed) return@runOnUiThread
                if (ownsRoute()) {
                    latencyAttemptAt = SystemClock.elapsedRealtime()
                    latencyFailures = if (measured == null) latencyFailures + 1 else 0
                    latencyError = measured == null
                    if (measured != null) {
                        connectionLatency = measured
                        // A refreshed subscription must not receive samples from the old active profile.
                        if (connectionConfiguration == selectedRouteConfiguration(getSelectedRoute())) {
                            RouteQualityStore.writeLatency(host, key.routeId, measured, key.configurationFingerprint)
                        }
                    }
                    if (refreshHomeMeasurements(forceSpeed = forceSpeed)) return@runOnUiThread
                }
                updateQualityStrip()
            }
        }
    }

    private fun measureHomeSpeed(key: HomeRouteMetricKey, network: Network, token: String, ownsRoute: () -> Boolean) {
        val generation = ++homeSpeedGeneration
        homeSpeedInFlight = true
        speedError = null
        speedProgress = null
        val confirming = confirmingSlowPair
        val transferActive = {
            generation == homeSpeedGeneration && homeSpeedForeground && homeSpeedOnHome &&
                ConnectVpnService.uplinkGeneration == key.uplinkGeneration && ConnectVpnService.measurementNetwork(host) == network
        }
        homeSpeedFuture = LatencyExecutor.pool.submit {
            val result = runCatching {
                RouteProxyProbe.measureSystemDownload(token, network, transferActive, confirmation = confirming) { speed ->
                    if (speed > 0) host.runOnUiThread {
                        if (generation == homeSpeedGeneration && homeSpeedInFlight && ownsRoute()) {
                            speedProgress = speed
                            updateQualityStrip()
                        }
                    }
                }
            }
            host.runOnUiThread {
                if (generation != homeSpeedGeneration) return@runOnUiThread
                homeSpeedInFlight = false
                homeSpeedFuture = null
                speedProgress = null
                if (host.isFinishing || host.isDestroyed) return@runOnUiThread
                if (ownsRoute()) {
                    val speed = result.getOrNull()?.takeIf { it > 0L }
                    speedAttemptAt = SystemClock.elapsedRealtime()
                    if (speed != null) {
                        speedFailures = 0
                        connectionSpeed = speed
                        if (connectionConfiguration == selectedRouteConfiguration(getSelectedRoute())) {
                            RouteQualityStore.writeSpeed(host, key.routeId, speed, key.configurationFingerprint)
                        }
                    } else {
                        val failure = result.exceptionOrNull()
                        speedFailures = if (failure != null && !RouteProbePresentation.shouldRetryHomeDownload(failure)) 3 else speedFailures + 1
                        speedError = failure?.let { RouteProbePresentation.failure(it, AppLanguage.current(host) == AppLanguage.EN) }
                            ?: uiCopy("Сервер скорости не передал данные")
                    }
                }
                updateQualityStrip()
            }
        }
    }

    fun close() {
        cancelHomeRouteDownload()
        cancelSelectedRouteLatency()
        stopTrafficAccounting()
        stopSelectedRouteLatencyTick()
        selectedRouteLatencyHandler.removeCallbacksAndMessages(null)
        setMapTrafficActive(false)
    }

    private class TrafficUsageBar(
        context: Context,
        private val uploaded: Long,
        private val downloaded: Long,
        private val quota: Long,
        description: String,
    ) : View(context) {
        private val paint = android.graphics.Paint(android.graphics.Paint.ANTI_ALIAS_FLAG)
        private val track = android.graphics.RectF()
        private val fill = android.graphics.RectF()
        init {
            contentDescription = description
            importantForAccessibility = IMPORTANT_FOR_ACCESSIBILITY_YES
        }
        override fun onDraw(canvas: android.graphics.Canvas) {
            super.onDraw(canvas)
            val h = height.toFloat()
            if (h <= 0f || width <= 0) return
            track.set(0f, 0f, width.toFloat(), h)
            paint.color = DeyttUi.SURFACE_2
            canvas.drawRoundRect(track, h / 2f, h / 2f, paint)
            val total = uploaded.toDouble().coerceAtLeast(0.0) + downloaded.toDouble().coerceAtLeast(0.0)
            val fraction = if (total <= 0.0) 0.0 else if (quota > 0) (total / quota.toDouble()).coerceIn(0.0, 1.0) else 1.0
            val filledWidth = (width * fraction).toFloat()
            if (filledWidth <= 0f) return
            fill.set(0f, 0f, filledWidth, h)
            val downloadedEnd = filledWidth * (downloaded.toDouble().coerceAtLeast(0.0) / total).toFloat()
            canvas.save(); canvas.clipRect(0f, 0f, downloadedEnd, h); paint.color = DeyttUi.SKY; canvas.drawRoundRect(fill, h / 2f, h / 2f, paint); canvas.restore()
            canvas.save(); canvas.clipRect(downloadedEnd, 0f, filledWidth, h); paint.color = DeyttUi.MINT; canvas.drawRoundRect(fill, h / 2f, h / 2f, paint); canvas.restore()
        }
    }
}
