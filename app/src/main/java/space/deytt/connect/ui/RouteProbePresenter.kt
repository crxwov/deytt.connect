package space.deytt.connect

import android.content.Intent
import android.graphics.Color
import android.graphics.drawable.ColorDrawable
import android.net.VpnService
import android.os.Handler
import android.os.Looper
import space.deytt.connect.AppLanguage.uiCopy
import space.deytt.connect.DeyttUi.AMBER
import space.deytt.connect.DeyttUi.CORAL
import space.deytt.connect.DeyttUi.MINT
import space.deytt.connect.DeyttUi.SKY
import space.deytt.connect.DeyttUi.TEXT
import space.deytt.connect.DeyttUi.cardSurface
import space.deytt.connect.DeyttUi.dp
import space.deytt.connect.DeyttUi.text
import java.util.concurrent.Executors

internal class RouteProbePresenter(
    private val host: MainActivity,
    private val copy: (String, String) -> String,
    private val onRouteDiagnosticsIdle: () -> Unit = {},
) {
    val styling = RouteRankStyling(host, copy)
    private val diagnosticExecutor = Executors.newSingleThreadExecutor()
    private val pendingCountries = linkedMapOf<String, CountryProbeState>()
    private val preemptedCountries = mutableSetOf<String>()
    private var awgMeasurementRunning = false
    private var activeAwgCountry: CountryProbeState? = null
    private var diagnosticForeground = true
    private var awgCompletion: ((Boolean) -> Unit)? = null
    private val routeProbeStates = mutableMapOf<String, CountryProbeState>()
    private val singleAwgProbeRows = mutableMapOf<String, ProbeRouteRow>()
    private val singleAwgProbeSamples = mutableMapOf<String, RouteProbeSample>()
    private val singleAwgProbeConfigurationKeys = mutableMapOf<String, String>()
    private var probeSessions = mutableMapOf<String, String?>()
    private var measurementPromptOpen = false
    private var closed = false

    private val updateHandler = Handler(Looper.getMainLooper())
    private val nextCountryCheck = object : Runnable {
        override fun run() {
            if (closed || host.isDestroyed || !diagnosticForeground) return
            if (RouteProbeClient.isRunning(host) || routeProbeStates.isNotEmpty() || awgMeasurementRunning) {
                if (pendingCountries.isNotEmpty()) updateHandler.postDelayed(this, 100L)
                return
            }
            val next = pendingCountries.values.firstOrNull()
            if (next != null) {
                pendingCountries.remove(next.code)
                startCountryProbe(next)
            } else onRouteDiagnosticsIdle()
        }
    }

    fun routeProtocolOrder(protocol: RouteProtocol): Int = when (protocol) {
        RouteProtocol.VLESS -> 0
        RouteProtocol.TROJAN -> 1
        RouteProtocol.HYSTERIA2 -> 2
        RouteProtocol.TUIC -> 3
        RouteProtocol.ANYTLS -> 4
        RouteProtocol.L3AP -> 5
        else -> 6
    }

    fun protocolMark(protocol: RouteProtocol, countryCode: String = ""): String = when (protocol) {
        RouteProtocol.VLESS, RouteProtocol.TROJAN -> if (countryCode.equals("RU", ignoreCase = true)) "⚡" else "🛰️"
        RouteProtocol.HYSTERIA2, RouteProtocol.TUIC, RouteProtocol.ANYTLS,
        RouteProtocol.AWG15, RouteProtocol.AWG31 ->
            if (countryCode.equals("DE", ignoreCase = true)) "🛰️" else "⚡"
        RouteProtocol.L3AP -> "⚡"
        RouteProtocol.LTE -> "LTE"
        RouteProtocol.OPENFLUX -> "DE"
        else -> "·"
    }

    fun shortMark(route: DeyttRoute): String = when (route.countryCode) {
        "NL" -> "NL"
        "DE" -> "DE"
        "RU" -> "RU"
        "FI" -> "FI"
        else -> route.profileName ?: "AWG"
    }

    fun showMeasurementModeDialog(cancelable: Boolean, onSaved: () -> Unit = {}) {
        if (measurementPromptOpen || host.isFinishing || host.isDestroyed) return
        measurementPromptOpen = true
        var pingChecked = RouteProbePreferences.measurePing(host)
        var speedChecked = RouteProbePreferences.measureSpeed(host)
        val container = android.widget.LinearLayout(host).apply {
            orientation = android.widget.LinearLayout.VERTICAL
            setPadding(host.dp(4), host.dp(8), host.dp(4), host.dp(4))
        }
        fun addOption(title: String, subtitle: String, initial: Boolean, onToggle: (Boolean) -> Unit): android.widget.CheckBox {
            val cb = android.widget.CheckBox(host).apply {
                isChecked = initial
                buttonTintList = android.content.res.ColorStateList.valueOf(MINT)
            }
            val row = android.widget.LinearLayout(host).apply {
                orientation = android.widget.LinearLayout.HORIZONTAL
                gravity = android.view.Gravity.CENTER_VERTICAL
                setPadding(host.dp(10), host.dp(10), host.dp(10), host.dp(10))
                background = host.cardSurface(radius = 14f)
                isClickable = true
                isFocusable = true
                addView(cb, android.widget.LinearLayout.LayoutParams(-2, -2))
                addView(android.widget.LinearLayout(host).apply {
                    orientation = android.widget.LinearLayout.VERTICAL
                    setPadding(host.dp(10), 0, 0, 0)
                    addView(host.text(title, 14f, TEXT, android.graphics.Typeface.BOLD))
                    addView(host.text(subtitle, 12f, DeyttUi.MUTED))
                }, android.widget.LinearLayout.LayoutParams(0, -2, 1f))
                setOnClickListener {
                    cb.isChecked = !cb.isChecked
                    onToggle(cb.isChecked)
                }
            }
            cb.setOnCheckedChangeListener { _, checked -> onToggle(checked) }
            container.addView(row, android.widget.LinearLayout.LayoutParams(-1, -2).apply {
                topMargin = host.dp(8)
            })
            return cb
        }
        lateinit var pingBox: android.widget.CheckBox
        lateinit var speedBox: android.widget.CheckBox
        pingBox = addOption(
            copy("Пинг (отклик)", "Ping (response)"),
            copy("Параллельный быстрый замер", "Fast parallel check"),
            pingChecked,
        ) { checked ->
            if (!checked && !speedChecked) {
                pingBox.isChecked = true
                pingChecked = true
            } else pingChecked = checked
        }
        speedBox = addOption(
            copy("Скорость загрузки", "Download speed"),
            copy("По очереди для точных цифр", "Sequential for accuracy"),
            speedChecked,
        ) { checked ->
            if (!checked && !pingChecked) {
                speedBox.isChecked = true
                speedChecked = true
            } else speedChecked = checked
        }
        val builder = AppDialog.Builder(host)
            .setTitle(copy("Замеры маршрутов", "Route measurements"))
            .setMessage(copy(
                "Выберите показатели для замера стран. На главной странице скорость измеряется всегда.",
                "Choose metrics to measure for countries. Home screen speed is always measured.",
            ))
            .setView(container)
            .setPositiveButton(copy("Сохранить", "Save")) { dialog, _ ->
                measurementPromptOpen = false
                RouteProbePreferences.saveMeasurementIndicators(host, pingChecked, speedChecked)
                dialog.dismiss()
                onSaved()
            }
            .setCancelable(cancelable)
        if (cancelable) {
            builder.setNegativeButton(host.uiCopy("Отмена")) { dialog, _ ->
                measurementPromptOpen = false
                dialog.dismiss()
            }
        }
        builder.show()
    }

    fun ensureMeasurementModeChosen(onChosen: () -> Unit = {}): Boolean {
        if (RouteProbePreferences.hasMeasureChoice(host)) return true
        showMeasurementModeDialog(cancelable = false, onSaved = onChosen)
        return false
    }

    fun startCountryProbe(country: CountryProbeState) {
        if (country.routes.isEmpty() || closed || !diagnosticForeground) return
        if (!ensureMeasurementModeChosen { if (!country.cancelled) startCountryProbe(country) }) return
        val measurePing = RouteProbePreferences.measurePing(host)
        val measureSpeed = RouteProbePreferences.measureSpeed(host)
        if (routeProbeStates.values.any { it === country } || activeAwgCountry === country) {
            if (country.cancelled) {
                pendingCountries[country.code] = country
                launchNextCountry()
            }
            return
        }
        country.cancelled = false
        preemptedCountries.remove(country.code)
        pendingCountries.remove(country.code)
        if (RouteProbeClient.isRunning(host) || routeProbeStates.isNotEmpty() || awgMeasurementRunning) {
            val activeCountries = routeProbeStates.values.distinctBy { it.code }.filter { it !== country }
            val reordered = linkedMapOf<String, CountryProbeState>()
            reordered[country.code] = country
            activeCountries.forEach { active ->
                if (!active.cancelled) {
                    val hasUnfinished = active.routes.any { route ->
                        route.engine != TunnelEngine.OPENFLUX &&
                            route.id !in active.errors &&
                            active.samples[route.id]?.let { it.latencyMillis == null && it.downloadBytesPerSecond == null } != false
                    }
                    active.isChecking = false
                    active.summaryProgress.setLoading(false)
                    if (hasUnfinished) {
                        preemptedCountries.add(active.code)
                        active.summary.text = copy("В очереди · продолжится после новой проверки", "Queued · resumes after current check")
                        active.summary.contentDescription = active.summary.text
                        active.rows.values.forEach { row ->
                            val s = active.samples[row.route.id]
                            if (s?.latencyMillis == null && s?.downloadBytesPerSecond == null) {
                                row.progress.setLoading(false)
                                row.status.text = copy("В очереди…", "Queued…")
                            }
                        }
                        reordered[active.code] = active
                    }
                }
            }
            activeAwgCountry?.takeIf { it !== country && !it.cancelled }?.let { active ->
                preemptedCountries.add(active.code)
                active.isChecking = false
                reordered.putIfAbsent(active.code, active)
            }
            pendingCountries.forEach { (k, v) -> reordered.putIfAbsent(k, v) }
            pendingCountries.clear()
            pendingCountries.putAll(reordered)
            country.isChecking = true
            country.summary.text = copy("Подготавливаем проверку…", "Preparing route check…")
            country.summary.contentDescription = country.summary.text
            country.summaryProgress.setLoading(true)
            country.rows.values.forEach { row ->
                if (row.route.engine != TunnelEngine.OPENFLUX) {
                    row.status.text = styling.sampleLabel(
                        RouteProbeSample(row.route.id, null, null),
                        showPing = measurePing, showSpeed = measureSpeed,
                    )
                    row.status.setTextColor(SKY)
                    row.status.setTypeface(null, android.graphics.Typeface.NORMAL)
                    row.progress.setLoading(true)
                }
            }
            routeProbeStates.keys.toList().forEach { RouteProbeClient.cancel(host, it) }
            if (awgMeasurementRunning) host.cancelAwgMeasurement()
            launchNextCountry()
            return
        }
        country.isChecking = true
        country.selectionAtStart = SelectedRouteStore(host).read().id
        country.samples.clear()
        country.pingTraces.clear()
        country.errors.clear()
        country.summary.text = copy("Отклик: —", "Response: —")
        country.summary.contentDescription = country.summary.text
        country.summaryProgress.setLoading(true)
        if (VpnService.prepare(host) != null) {
            country.isChecking = false
            country.summary.text = copy("Разрешите проверку маршрутов в Android", "Allow route checks in Android")
            country.summaryProgress.setLoading(false)
            if (host.requestRouteProbePermission { if (!country.cancelled) startCountryProbe(country) }) return
            country.isChecking = true
            country.summary.text = copy("Отклик: —", "Response: —")
            country.summaryProgress.setLoading(true)
        }
        val config = SubscriptionStore(host).readCurrent() ?: run {
            country.isChecking = false
            country.summary.text = copy("Подписка недоступна · обновите маршруты", "Subscription unavailable · refresh routes")
            country.summaryProgress.setLoading(false)
            return
        }
        val profileFingerprint = RouteQualityStore.configurationFingerprint(config)
        country.routeConfigurationKeys.clear()
        country.routeConfigurationKeys.putAll(RouteQualityStore.configurationKeys(host, country.routes, profileFingerprint))
        val cachedSamples = RouteQualityStore.readAll(host, country.routeConfigurationKeys)
        val token = TelegramSessionStore.read(host)
        country.pingCheckEnabled = measurePing
        country.speedCheckEnabled = measureSpeed && !token.isNullOrBlank()
        val selectedRouteId = SelectedRouteStore(host).read().id
        country.rows.values.forEach { row ->
            val isSelected = selectedRouteId == row.route.id
            if (isSelected) {
                styling.applyRankBackground(row.surface, RouteGrade.UNRATED, selected = true)
            } else {
                styling.clearRankBackground(row.surface)
            }
            if (row.route.engine == TunnelEngine.OPENFLUX) {
                row.progress.setLoading(false)
                row.status.text = copy("Проверка после подключения", "Measure after connecting")
                return@forEach
            }
            row.status.text = styling.sampleLabel(
                RouteProbeSample(row.route.id, null, null),
                showPing = measurePing, showSpeed = measureSpeed,
            )
            row.status.setTextColor(SKY)
            row.status.setTypeface(null, android.graphics.Typeface.NORMAL)
            row.progress.setLoading(true)
            country.pingTraces[row.route.id] = mutableListOf()
        }
        val networkRoutes = country.routes.filter { it.engine == TunnelEngine.LIBBOX }
        val awgRoutes = country.routes.filter { it.engine == TunnelEngine.AMNEZIAWG }
        val l3apRoutes = country.routes.filter { it.engine == TunnelEngine.L3AP }
        if (networkRoutes.isEmpty() && awgRoutes.isEmpty() && l3apRoutes.isEmpty()) { finishCountryProbe(country); return }
        runCatching {
            RouteProbeClient.start(
                host,
                config,
                networkRoutes.map(DeyttRoute::configTag),
                RouteProbePreferences.method(host),
                token,
                latencyOnly = !measureSpeed,
                measurePing = measurePing,
                awgRouteIds = awgRoutes.map(DeyttRoute::id),
                l3apRouteTags = l3apRoutes.map(DeyttRoute::configTag),
            )
        }.onSuccess { requestId ->
            routeProbeStates[requestId] = country
            probeSessions[requestId] = token
        }
            .onFailure {
                country.rows.values.forEach { row ->
                    row.progress.setLoading(false)
                    row.status.text = host.uiCopy("ошибка")
                    row.status.setTextColor(CORAL)
                }
                finishCountryProbe(country)
            }
    }

    fun onRouteProbeEvent(event: Intent) {
        val requestId = event.getStringExtra(RouteProbeClient.EXTRA_REQUEST_ID).orEmpty()
        val stage = event.getStringExtra(RouteProbeClient.EXTRA_STAGE).orEmpty()
        val complete = event.getBooleanExtra(RouteProbeClient.EXTRA_COMPLETE, false)
        val sameSession = requestId in probeSessions && probeSessions[requestId] == TelegramSessionStore.read(host)
        if (complete) probeSessions.remove(requestId)
        val tag = event.getStringExtra(RouteProbeClient.EXTRA_ROUTE_TAG).orEmpty()
        val error = event.getStringExtra(RouteProbeClient.EXTRA_ERROR).orEmpty()
        android.util.Log.i("DeyttRouteProbe", "onRouteProbeEvent req=$requestId stage=$stage tag=$tag complete=$complete error=$error")
        val singleRow = singleAwgProbeRows[requestId]
        if (singleRow != null) {
            handleSingleAwgProbeEvent(requestId, singleRow, event, stage, complete, error, sameSession)
            return
        }
        val country = routeProbeStates[requestId] ?: run {
            if (complete) launchNextCountry()
            return
        }
        if (event.getStringExtra(RouteProbeClient.EXTRA_STAGE) == "cancelled") {
            if (event.getBooleanExtra(RouteProbeClient.EXTRA_COMPLETE, false)) {
                routeProbeStates.remove(requestId)
                if (preemptedCountries.remove(country.code)) {
                    launchNextCountry()
                    return
                }
                country.cancelled = true
                country.rows.values.filter { it.route.engine != TunnelEngine.OPENFLUX }.forEach { row ->
                    row.progress.setLoading(false)
                    val sample = country.samples[row.route.id]
                    if (sample?.latencyMillis == null && sample?.downloadBytesPerSecond == null) {
                        row.status.text = copy("Проверка отменена · откройте страну снова", "Measurement cancelled · reopen country")
                    }
                }
                launchNextCountry()
            }
            return
        }
        if (country.cancelled) {
            if (event.getBooleanExtra(RouteProbeClient.EXTRA_COMPLETE, false)) {
                routeProbeStates.remove(requestId)
                launchNextCountry()
            }
            return
        }
        if (tag.isBlank() && (stage == "accepted" || stage.startsWith("startup_"))) {
            val elapsed = event.getLongExtra(RouteProbeClient.EXTRA_ELAPSED_MILLIS, -1L)
            country.summary.text = copy("Подготавливаем проверку…", "Preparing route check…") +
                elapsed.takeIf { it >= 0L }?.let { " · ${it} мс" }.orEmpty()
            country.summary.contentDescription = country.summary.text
            country.summaryProgress.setLoading(true)
        }
        if (tag.isNotBlank()) {
            val row = country.rows.values.firstOrNull { it.route.configTag == tag || it.route.id == tag }
            if (row != null) {
                val previous = country.samples[row.route.id] ?: RouteProbeSample(row.route.id, null, null)
                val probeStage = event.getStringExtra(RouteProbeClient.EXTRA_STAGE)
                    ?: if (!event.getStringExtra(RouteProbeClient.EXTRA_ERROR).isNullOrBlank()) "failed" else ""
                val pingTrace = country.pingTraces.getOrPut(row.route.id) { mutableListOf() }
                val reportedLatency = event.getLongExtra(RouteProbeClient.EXTRA_MILLISECONDS, -1L)
                    .takeIf(RouteProbeStatistics::isValidLatencyMillis)
                if (probeStage == "latency_sample") reportedLatency?.let(pingTrace::add)
                val latency = if (probeStage == "latency_sample") {
                    RouteProbeStatistics.medianLatencyMillis(pingTrace) ?: previous.latencyMillis
                } else reportedLatency ?: previous.latencyMillis
                val reportedSpeed = event.getLongExtra(RouteProbeClient.EXTRA_BYTES_PER_SECOND, -1L)
                    .takeIf { it > 0L }
                val speed = if (probeStage == "download_progress") previous.downloadBytesPerSecond
                    else reportedSpeed ?: previous.downloadBytesPerSecond
                val sample = RouteProbeSample(row.route.id, latency, speed)
                country.samples[row.route.id] = sample
                val configurationKey = country.routeConfigurationKeys[row.route.id]
                val english = AppLanguage.current(host) == AppLanguage.EN
                event.getStringExtra(RouteProbeClient.EXTRA_ERROR)?.takeIf(String::isNotBlank)
                    ?.let { country.errors[row.route.id] = it }
                val measurePing = country.pingCheckEnabled
                val measureSpeed = RouteProbePreferences.measureSpeed(host)
                when (probeStage) {
                    "latency", "latency_sample", "latency_retry", "waiting_download" -> {
                        row.status.text = styling.sampleLabel(sample, showPing = measurePing, showSpeed = measureSpeed)
                        row.status.setTextColor(TEXT)
                        row.status.setTypeface(null, android.graphics.Typeface.NORMAL)
                        row.progress.setLoading(true)
                    }
                    "download", "download_progress" -> {
                        if (measureSpeed) {
                            row.status.text = if (!measurePing) {
                                copy("Скорость: ↓ ", "Speed: ↓ ") + (reportedSpeed?.let(styling::formatSpeed) ?: "—")
                            } else {
                                RouteProbePresentation.speedProgress(
                                    latency?.let(styling::formatLatency),
                                    english,
                                    reportedSpeed,
                                )
                            }
                            row.status.setTextColor(SKY)
                            row.progress.setLoading(true)
                        }
                    }
                    "complete", "failed" -> {
                        row.progress.setLoading(false)
                        val baseText = styling.sampleLabel(sample, showPing = measurePing, showSpeed = measureSpeed)
                        val missingPing = measurePing && latency == null
                        val missingSpeed = measureSpeed && speed == null
                        if (missingPing && !measureSpeed) {
                            val reason = country.errors[row.route.id]?.let {
                                RouteProbePresentation.failureMessage(it, english)
                            } ?: copy("Нет ответа", "No response")
                            row.status.text = "$baseText · $reason"
                        } else if (missingSpeed) {
                            val reason = country.errors[row.route.id]?.let {
                                RouteProbePresentation.failureMessage(it, english)
                            } ?: if (!country.speedCheckEnabled) {
                                copy("Войдите через Telegram, чтобы проверить скорость", "Link Telegram to measure speed")
                            } else {
                                copy("Скорость не измерена · нажмите страну для повтора", "Speed unavailable · reopen country to retry")
                            }
                            row.status.text = "$baseText · $reason"
                        } else {
                            row.status.text = baseText
                        }
                        row.status.setTextColor(DeyttUi.MUTED)
                        row.status.setTypeface(null, android.graphics.Typeface.NORMAL)
                        if (sameSession && configurationKey != null) {
                            RouteQualityStore.write(host, sample, configurationKey)
                        }
                        val selectedRouteId = SelectedRouteStore(host).read().id
                        styling.applyCountryRanking(country, selectedRouteId)
                    }
                }
                event.getStringExtra(RouteProbeClient.EXTRA_ERROR)?.let { error ->
                    if (error.isNotBlank() && probeStage !in setOf("complete", "failed")) {
                        row.status.contentDescription = host.uiCopy(error)
                    } else if (probeStage in setOf("complete", "failed")) {
                        row.status.contentDescription = row.status.text
                    }
                }
                styling.updateCountryLatencySummary(country)
            }
        }
        if (event.getBooleanExtra(RouteProbeClient.EXTRA_COMPLETE, false)) {
            routeProbeStates.remove(requestId)
            val requestError = event.getStringExtra(RouteProbeClient.EXTRA_ERROR)
            if (!requestError.isNullOrBlank()) country.rows.values.forEach { row ->
                if (country.samples[row.route.id]?.downloadBytesPerSecond == null) {
                    row.progress.setLoading(false)
                    row.status.text = styling.sampleLabel(country.samples[row.route.id] ?: RouteProbeSample(row.route.id, null, null)) +
                        " · " + RouteProbePresentation.failureMessage(requestError, AppLanguage.current(host) == AppLanguage.EN)
                }
            }
            styling.updateCountryLatencySummary(country)
            finishCountryProbe(country)
        }
    }

    private fun handleSingleAwgProbeEvent(
        requestId: String,
        row: ProbeRouteRow,
        event: Intent,
        stage: String,
        complete: Boolean,
        error: String,
        sameSession: Boolean,
    ) {
        val english = AppLanguage.current(host) == AppLanguage.EN
        val previous = singleAwgProbeSamples[requestId] ?: RouteProbeSample(row.route.id, null, null)
        val reportedLatency = event.getLongExtra(RouteProbeClient.EXTRA_MILLISECONDS, -1L)
            .takeIf(RouteProbeStatistics::isValidLatencyMillis)
        val reportedSpeed = event.getLongExtra(RouteProbeClient.EXTRA_BYTES_PER_SECOND, -1L)
            .takeIf { it > 0L }
        val latency = reportedLatency ?: previous.latencyMillis
        val speed = if (stage == "download_progress") previous.downloadBytesPerSecond else reportedSpeed ?: previous.downloadBytesPerSecond
        val sample = RouteProbeSample(row.route.id, latency, speed)
        singleAwgProbeSamples[requestId] = sample
        val configurationKey = singleAwgProbeConfigurationKeys[requestId]
        val cached = cachedSample(row.route, configurationKey)
        when (stage) {
            "latency", "latency_sample", "latency_retry", "waiting_download" -> {
                row.status.text = styling.sampleLabel(RouteQualityStore.merge(sample, cached ?: sample))
                row.status.setTextColor(TEXT)
                row.progress.setLoading(true)
            }
            "download", "download_progress" -> {
                row.status.text = RouteProbePresentation.speedProgress(
                    (latency ?: cached?.latencyMillis)?.let(styling::formatLatency), english,
                    reportedSpeed ?: cached?.downloadBytesPerSecond,
                )
                row.status.setTextColor(SKY)
                row.progress.setLoading(true)
            }
            "complete", "failed" -> {
                row.progress.setLoading(false)
                val baseText = styling.sampleLabel(RouteQualityStore.merge(cached, sample))
                if (speed == null) {
                    val reason = error.takeIf(String::isNotBlank)?.let { RouteProbePresentation.failureMessage(it, english) }
                        ?: if (TelegramSessionStore.read(host).isNullOrBlank()) copy("Войдите через Telegram, чтобы проверить скорость", "Link Telegram to measure speed")
                        else copy("Скорость не измерена · повторите", "Speed unavailable · retry")
                    row.status.text = "$baseText · $reason"
                } else {
                    row.status.text = baseText
                }
                row.status.setTextColor(when {
                    speed != null -> MINT
                    latency != null -> AMBER
                    else -> CORAL
                })
                if (sameSession && configurationKey != null) {
                    RouteQualityStore.write(host, sample, configurationKey)
                }
            }
        }
        if (complete) {
            row.progress.setLoading(false)
            singleAwgProbeRows.remove(requestId)
            singleAwgProbeSamples.remove(requestId)
            singleAwgProbeConfigurationKeys.remove(requestId)
            launchNextCountry()
        }
    }

    private fun finishCountryProbe(country: CountryProbeState) {
        if (country.cancelled || closed || !diagnosticForeground) { launchNextCountry(); return }
        country.isChecking = false
        country.summaryProgress.setLoading(false)
        val selectedRouteId = SelectedRouteStore(host).read().id
        styling.applyCountryRanking(country, selectedRouteId)
        styling.updateCountryLatencySummary(country)
        country.routeConfigurationKeys.clear()
        launchNextCountry()
    }

    fun cancelCountryProbe(country: CountryProbeState) {
        pendingCountries.remove(country.code)
        preemptedCountries.remove(country.code)
        country.cancelled = true
        country.isChecking = false
        country.summaryProgress.setLoading(false)
        country.rows.values.forEach {
            it.progress.setLoading(false)
            val sample = country.samples[it.route.id]
            if (sample?.latencyMillis == null && sample?.downloadBytesPerSecond == null) {
                it.status.text = copy("Проверка отменена · откройте страну снова", "Measurement cancelled · reopen country")
            }
        }
        routeProbeStates.entries.firstOrNull { it.value === country }?.key?.let { RouteProbeClient.cancel(host, it) }
        if (activeAwgCountry === country) host.cancelAwgMeasurement()
        launchNextCountry()
    }

    fun launchNextCountry() {
        updateHandler.removeCallbacks(nextCountryCheck)
        updateHandler.post(nextCountryCheck)
    }

    fun startAwgProbe(row: ProbeRouteRow) {
        if (awgMeasurementRunning || RouteProbeClient.isRunning(host) || closed) return
        if (VpnService.prepare(host) != null && host.requestRouteProbePermission { startAwgProbe(row) }) return
        val config = SubscriptionStore(host).readCurrent().orEmpty()
        val token = TelegramSessionStore.read(host)
        val configurationKey = RouteQualityStore.configurationKey(
            host,
            row.route,
            RouteQualityStore.configurationFingerprint(config),
        )
        row.progress.setLoading(true)
        row.status.text = styling.sampleLabel(cachedSample(row.route, configurationKey) ?: RouteProbeSample(row.route.id, null, null))
        row.status.setTextColor(SKY)
        runCatching {
            RouteProbeClient.start(
                host,
                config,
                emptyList(),
                RouteProbePreferences.method(host),
                token,
                awgRouteIds = listOf(row.route.id),
            )
        }.onSuccess { requestId ->
            singleAwgProbeRows[requestId] = row
            singleAwgProbeConfigurationKeys[requestId] = configurationKey
            probeSessions[requestId] = token
        }.onFailure {
            row.progress.setLoading(false)
            row.status.text = copy("Проверка недоступна · повторите", "Measurement unavailable · retry")
            row.status.setTextColor(CORAL)
            launchNextCountry()
        }
    }

    fun startForegroundDiagnostics() {
        diagnosticForeground = true
        if (!RouteProbeClient.isRunning(host) && !awgMeasurementRunning) {
            routeProbeStates.clear()
            singleAwgProbeRows.clear()
            singleAwgProbeSamples.clear()
            singleAwgProbeConfigurationKeys.clear()
            probeSessions.clear()
        }
        launchNextCountry()
    }

    fun stopForegroundDiagnostics() {
        diagnosticForeground = false
        pendingCountries.clear()
        preemptedCountries.clear()
        routeProbeStates.values.forEach { it.cancelled = true }
        singleAwgProbeRows.values.forEach { it.progress.setLoading(false) }
        singleAwgProbeRows.clear()
        singleAwgProbeSamples.clear()
        singleAwgProbeConfigurationKeys.clear()
        probeSessions.clear()
        activeAwgCountry?.let { cancelCountryProbe(it) }
        if (awgMeasurementRunning) host.cancelAwgMeasurement()
        updateHandler.removeCallbacks(nextCountryCheck)
    }

    fun cancelRouteDiagnosticsForSelection() {
        pendingCountries.clear()
        preemptedCountries.clear()
        routeProbeStates.values.forEach { it.cancelled = true }
        singleAwgProbeRows.values.forEach { it.progress.setLoading(false) }
        singleAwgProbeRows.clear()
        singleAwgProbeSamples.clear()
        singleAwgProbeConfigurationKeys.clear()
        probeSessions.clear()
        activeAwgCountry?.cancelled = true
        if (RouteProbeClient.isRunning(host)) RouteProbeClient.cancel(host)
    }

    fun hasActiveRouteDiagnostics(): Boolean = RouteProbeClient.isRunning(host) ||
        routeProbeStates.isNotEmpty() || singleAwgProbeRows.isNotEmpty() || pendingCountries.isNotEmpty() || awgMeasurementRunning || activeAwgCountry != null

    fun close() {
        closed = true
        awgCompletion?.also { awgCompletion = null }?.invoke(false)
        updateHandler.removeCallbacks(nextCountryCheck)
        diagnosticExecutor.shutdownNow()
        routeProbeStates.values.forEach { it.cancelled = true }
        singleAwgProbeRows.clear()
        singleAwgProbeSamples.clear()
        singleAwgProbeConfigurationKeys.clear()
        probeSessions.clear()
        pendingCountries.clear()
        if (routeProbeStates.isNotEmpty() || RouteProbeClient.isRunning(host)) RouteProbeClient.cancel(host)
    }

    private fun cachedSample(route: DeyttRoute, key: String?): RouteProbeSample? =
        key?.let { RouteQualityStore.read(host, route.id, it) }
}
