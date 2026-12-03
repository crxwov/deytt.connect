package space.deytt.connect

import android.content.Context
import android.content.Intent
import android.content.res.ColorStateList
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.text.TextUtils
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.widget.LinearLayout
import android.widget.ImageView
import android.widget.ProgressBar
import android.widget.ScrollView
import android.widget.TextView
import space.deytt.connect.DeyttUi.button
import space.deytt.connect.DeyttUi.dp
import space.deytt.connect.DeyttUi.mono
import space.deytt.connect.DeyttUi.ripple
import space.deytt.connect.DeyttUi.rounded
import space.deytt.connect.DeyttUi.rowSurface
import space.deytt.connect.DeyttUi.text

private data class StrategyCellViews(
    val root: LinearLayout,
    val label: TextView,
    val spinner: ProgressBar,
)

private data class StrategyDetailRowViews(
    val name: String,
    val cells: List<StrategyCellViews>,
)

private data class StrategyRowViews(
    val strategy: String,
    val root: LinearLayout,
    val selectArea: LinearLayout,
    val name: TextView,
    val disclosure: TextView,
    val cells: List<StrategyCellViews>,
    val detailError: TextView,
    val detailTable: LinearLayout,
    val details: LinearLayout,
    val detailRows: List<StrategyDetailRowViews>,
    var lastResult: LocalStrategyResult? = null,
    var expanded: Boolean = false,
)

internal object LocalStrategyDialog {
    private val DETAIL_COLUMNS = floatArrayOf(1.7f, .85f, .95f, .95f)

    fun show(host: MainActivity) {
        fun copy(ru: String, en: String) = if (AppLanguage.current(host) == AppLanguage.EN) en else ru
        val preferences = host.getSharedPreferences("local_bypass", Context.MODE_PRIVATE)
        var applied = preferences.getString("strategy", LocalBypassProfile.DEFAULT_STRATEGY)
            ?: LocalBypassProfile.DEFAULT_STRATEGY
        var candidate = applied
        val strategies = LocalBypassProfile.strategies.keys.toList()
        val total = strategies.size.coerceAtLeast(1)
        val handler = Handler(Looper.getMainLooper())
        var closed = false
        var waiting = false
        var measuring = false
        var observedStart = false
        var requestedAt = 0L
        var previousGeneration = LocalStrategyProbe.generation
        var outcome: String? = null

        fun newCell(size: Float = 11f): StrategyCellViews {
            val label = host.text("—", size, DeyttUi.MUTED).apply {
                gravity = Gravity.CENTER
                maxLines = 1
                ellipsize = TextUtils.TruncateAt.END
            }
            val spinner = ProgressBar(host, null, android.R.attr.progressBarStyleSmall).apply {
                isIndeterminate = true
                indeterminateTintList = ColorStateList.valueOf(DeyttUi.MUTED)
                visibility = View.GONE
            }
            val root = LinearLayout(host).apply {
                gravity = Gravity.CENTER
                contentDescription = copy("ожидание", "pending")
                addView(label, LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT))
                addView(spinner, LinearLayout.LayoutParams(host.dp(12), host.dp(12)))
            }
            return StrategyCellViews(root, label, spinner)
        }

        fun stateLabel(state: LocalStrategyCellState): String = when (state) {
            LocalStrategyCellState.OK -> copy("✓ ok", "✓ ok")
            LocalStrategyCellState.FAILED -> copy("× нет", "× fail")
            LocalStrategyCellState.CHECKING -> ""
            LocalStrategyCellState.PENDING -> "—"
            LocalStrategyCellState.UNSUPPORTED -> copy("н/п", "n/a")
            LocalStrategyCellState.UNVERIFIED -> copy("нет замера", "untested")
        }

        fun stateDescription(state: LocalStrategyCellState): String = when (state) {
            LocalStrategyCellState.OK -> copy("доступно", "ok")
            LocalStrategyCellState.FAILED -> copy("ошибка", "failed")
            LocalStrategyCellState.CHECKING -> copy("проверяется", "checking")
            LocalStrategyCellState.PENDING -> copy("ожидает проверки", "pending")
            LocalStrategyCellState.UNSUPPORTED -> copy("не поддерживается", "unsupported")
            LocalStrategyCellState.UNVERIFIED -> copy("видео не проверено", "video unverified")
        }

        fun updateCell(cell: StrategyCellViews, state: LocalStrategyCellState, value: String? = null) {
            val checking = state == LocalStrategyCellState.CHECKING
            cell.spinner.visibility = if (checking) View.VISIBLE else View.GONE
            cell.label.visibility = if (checking) View.GONE else View.VISIBLE
            cell.label.text = value ?: stateLabel(state)
            cell.label.setTextColor(if (state == LocalStrategyCellState.OK) DeyttUi.MINT else DeyttUi.MUTED)
            cell.root.contentDescription = stateDescription(state)
        }

        val title = host.text(copy("подбор byedpi", "byedpi strategy finder"), 20f, DeyttUi.TEXT).apply {
            maxLines = 1
        }
        val description = host.text(copy(
            "youtube, discord и cloudflare",
            "youtube, discord and cloudflare",
        ), 13f, DeyttUi.MUTED).apply {
            maxLines = 2
            setLineSpacing(host.dp(2).toFloat(), 1f)
        }
        val close = host.button("×", secondary = true).apply {
            textSize = 20f
            minWidth = host.dp(44)
            minHeight = host.dp(44)
            setPadding(0, 0, 0, 0)
            contentDescription = copy("закрыть", "close")
        }
        val header = LinearLayout(host).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            addView(LinearLayout(host).apply {
                orientation = LinearLayout.VERTICAL
                addView(title)
                addView(description, LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
                    topMargin = host.dp(4)
                })
            }, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
            addView(close, LinearLayout.LayoutParams(host.dp(44), host.dp(44)).apply {
                marginStart = host.dp(8)
            })
        }

        val progressCount = host.mono(copy("проверено 0 из $total", "0/$total checked"), 12f, DeyttUi.TEXT)
        val progressState = host.text(copy("подготовка проверки…", "preparing checks…"), 12f, DeyttUi.MUTED).apply {
            accessibilityLiveRegion = View.ACCESSIBILITY_LIVE_REGION_POLITE
        }
        val progress = ProgressBar(host, null, android.R.attr.progressBarStyleHorizontal).apply {
            max = total
            progressTintList = ColorStateList.valueOf(DeyttUi.TEXT)
            progressBackgroundTintList = ColorStateList.valueOf(DeyttUi.LINE)
            contentDescription = copy("прогресс проверки стратегий", "strategy check progress")
        }
        val progressBlock = LinearLayout(host).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(0, host.dp(12), 0, host.dp(12))
            addView(progressCount)
            addView(progress, LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, host.dp(4)).apply { topMargin = host.dp(8) })
            addView(progressState, LinearLayout.LayoutParams(-1, -2).apply { topMargin = host.dp(8) })
        }

        fun column(parent: LinearLayout, child: View, weight: Float, height: Int = ViewGroup.LayoutParams.MATCH_PARENT) {
            parent.addView(child, LinearLayout.LayoutParams(0, height, weight))
        }

        fun serviceStatus(icon: Int, label: String, cell: StrategyCellViews): LinearLayout = LinearLayout(host).apply {
            orientation = LinearLayout.VERTICAL
            gravity = Gravity.CENTER
            addView(LinearLayout(host).apply {
                gravity = Gravity.CENTER
                addView(ImageView(host).apply {
                    imageTintList = ColorStateList.valueOf(DeyttUi.MUTED)
                    setImageResource(icon)
                    importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO
                }, LinearLayout.LayoutParams(host.dp(14), host.dp(14)).apply { marginEnd = host.dp(4) })
                addView(host.text(label, 12f, DeyttUi.MUTED))
            })
            addView(cell.root, LinearLayout.LayoutParams(-1, host.dp(24)))
        }

        val rows = LinearLayout(host).apply { orientation = LinearLayout.VERTICAL }
        val scroll = ScrollView(host).apply {
            isFillViewport = false
            overScrollMode = View.OVER_SCROLL_NEVER
            addView(rows, ViewGroup.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT))
        }
        val strategyRows = linkedMapOf<String, StrategyRowViews>()
        val detailNames = LocalStrategyProbe.detailNames

        strategies.forEach { strategy ->
            val cells = listOf(newCell(), newCell(), newCell(), newCell())
            val name = host.text(strategy.lowercase(), 14f, DeyttUi.TEXT).apply {
                gravity = Gravity.CENTER_VERTICAL
                maxLines = 1
                ellipsize = TextUtils.TruncateAt.END
            }
            val disclosure = host.text("⌄", 15f, DeyttUi.MUTED).apply {
                gravity = Gravity.CENTER
                minWidth = host.dp(44)
                minimumHeight = host.dp(44)
                isClickable = true
                isFocusable = true
                contentDescription = copy("показать подробности", "show details")
                foreground = host.ripple(8f)
            }
            val main = LinearLayout(host).apply {
                orientation = LinearLayout.VERTICAL
                gravity = Gravity.CENTER_VERTICAL
                setPadding(host.dp(12), 0, host.dp(8), host.dp(4))
                isClickable = true
                isFocusable = true
                foreground = host.ripple(8f)
            }
            val nameCell = LinearLayout(host).apply {
                gravity = Gravity.CENTER_VERTICAL
                addView(name, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MATCH_PARENT, 1f))
                addView(cells[3].root, LinearLayout.LayoutParams(-2, host.dp(44)))
                addView(disclosure, LinearLayout.LayoutParams(host.dp(44), host.dp(44)))
            }
            main.addView(nameCell, LinearLayout.LayoutParams(-1, host.dp(44)))
            main.addView(LinearLayout(host).apply {
                column(this, serviceStatus(R.drawable.ic_service_youtube, "youtube", cells[0]), 1f, -2)
                column(this, serviceStatus(R.drawable.ic_service_discord, "discord", cells[1]), 1f, -2)
                column(this, serviceStatus(R.drawable.ic_service_cloudflare, "cloudflare", cells[2]), 1.15f, -2)
            })

            val detailError = host.text("", 10f, DeyttUi.MUTED).apply {
                visibility = View.GONE
                maxLines = 2
                ellipsize = TextUtils.TruncateAt.END
                setPadding(host.dp(4), host.dp(6), host.dp(4), host.dp(6))
            }
            val detailTable = LinearLayout(host).apply { orientation = LinearLayout.VERTICAL }
            val detailHeader = LinearLayout(host).apply {
                gravity = Gravity.CENTER_VERTICAL
                setPadding(host.dp(2), host.dp(4), host.dp(2), host.dp(4))
                val labels = listOf(copy("ресурс", "resource"), "http", "tls 1.3", "http ping")
                labels.forEachIndexed { index, label ->
                    column(this, host.mono(label, 10f, DeyttUi.MUTED).apply {
                        gravity = if (index == 0) Gravity.CENTER_VERTICAL else Gravity.CENTER
                        maxLines = 1
                        ellipsize = TextUtils.TruncateAt.END
                    }, DETAIL_COLUMNS[index], host.dp(24))
                }
            }
            detailTable.addView(detailHeader)
            val detailRows = detailNames.map { resourceName ->
                val detailLabel = host.text(resourceName, 11f, DeyttUi.MUTED).apply {
                    gravity = Gravity.CENTER_VERTICAL
                    contentDescription = resourceName
                }
                val detailCells = listOf(newCell(), newCell(), newCell())
                val detailLine = LinearLayout(host).apply {
                    gravity = Gravity.CENTER_VERTICAL
                    minimumHeight = host.dp(32)
                    setPadding(host.dp(2), 0, host.dp(2), 0)
                    column(this, detailLabel, DETAIL_COLUMNS[0], -2)
                    detailCells.forEachIndexed { index, cell ->
                        column(this, cell.root, DETAIL_COLUMNS[index + 1], host.dp(32))
                    }
                }
                detailTable.addView(detailLine)
                detailTable.addView(View(host).apply {
                    setBackgroundColor(DeyttUi.LINE)
                }, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 1))
                StrategyDetailRowViews(resourceName, detailCells)
            }
            val details = LinearLayout(host).apply {
                orientation = LinearLayout.VERTICAL
                visibility = View.GONE
                setPadding(host.dp(6), host.dp(4), host.dp(6), host.dp(8))
                addView(detailError)
                addView(detailTable)
            }
            val row = LinearLayout(host).apply {
                orientation = LinearLayout.VERTICAL
                addView(main)
                addView(details)
            }
            val item = StrategyRowViews(
                strategy, row, main, name, disclosure, cells, detailError, detailTable, details, detailRows,
            )
            strategyRows[strategy] = item
            rows.addView(row, LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply { bottomMargin = host.dp(8) })
        }

        val stop = host.button(copy("остановить", "stop"), secondary = true).apply {
            textSize = 13f
            minHeight = host.dp(44)
            setPadding(host.dp(8), host.dp(6), host.dp(8), host.dp(6))
        }
        val findBest = host.button(copy("проверить", "check"), secondary = true).apply {
            textSize = 13f
            minHeight = host.dp(44)
            setPadding(host.dp(6), host.dp(6), host.dp(6), host.dp(6))
            maxLines = 1
            ellipsize = TextUtils.TruncateAt.END
        }
        val apply = host.button(copy("применить $candidate", "apply $candidate"), secondary = false).apply {
            textSize = 13f
            minHeight = host.dp(44)
            setPadding(host.dp(6), host.dp(6), host.dp(6), host.dp(6))
            maxLines = 1
            ellipsize = TextUtils.TruncateAt.END
        }
        val actions = LinearLayout(host).apply {
            gravity = Gravity.CENTER_VERTICAL
            setPadding(0, host.dp(8), 0, 0)
            addView(stop, LinearLayout.LayoutParams(0, host.dp(48), 1f).apply {
                marginEnd = host.dp(6)
            })
            addView(findBest, LinearLayout.LayoutParams(0, host.dp(48), 1f).apply {
                marginEnd = host.dp(6)
            })
            addView(apply, LinearLayout.LayoutParams(0, host.dp(48), 1.25f))
        }
        val content = LinearLayout(host).apply {
            orientation = LinearLayout.VERTICAL
            addView(header)
            addView(progressBlock)
            addView(scroll, LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT,
                (host.resources.displayMetrics.heightPixels - host.dp(300)).coerceIn(host.dp(76), host.dp(420)),
            ))
            addView(View(host).apply { setBackgroundColor(DeyttUi.LINE) },
                LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 1))
            addView(actions)
        }
        val dialog = AppDialog.Builder(host).setTitle(null).setView(content).create()

        fun progressStateText(): String = when {
            waiting -> copy("ожидание остановки соединения…", "waiting for connection to stop…")
            measuring -> copy("проверка стратегий…", "checking strategies…")
            else -> outcome ?: copy("результаты проверки", "check results")
        }

        fun refreshSelection() {
            strategyRows.values.forEach { row ->
                val selected = row.strategy == candidate
                row.root.background = if (selected) host.rowSurface(true, 12f)
                    else host.rounded(DeyttUi.SURFACE_2, 12f, DeyttUi.LINE)
                row.name.setTextColor(if (selected) DeyttUi.MINT else DeyttUi.TEXT)
                row.name.contentDescription = copy(
                    "${row.strategy.lowercase()}${if (selected) ", выбрана" else ""}",
                    "${row.strategy.lowercase()}${if (selected) ", selected" else ""}",
                )
                row.root.isSelected = selected
            }
            val label = copy("применить $candidate", "apply $candidate")
            if (apply.text != label) apply.text = label
            apply.contentDescription = copy("применить стратегию $candidate", "apply strategy $candidate")
        }

        fun refreshActions() {
            val busy = waiting || measuring
            stop.isEnabled = busy
            stop.visibility = if (busy) View.VISIBLE else View.GONE
            findBest.isEnabled = !busy
            findBest.visibility = if (busy) View.GONE else View.VISIBLE
            apply.isEnabled = !busy && candidate in LocalBypassProfile.strategies
            apply.alpha = if (apply.isEnabled) 1f else .45f
            strategyRows.values.forEach { row -> row.root.isEnabled = !busy }
        }

        fun refreshProgress(results: List<LocalStrategyResult>) {
            val checked = LocalStrategyPresentation.checkedCount(results, total)
            val percentValue = checked * 100 / total
            progress.progress = checked
            val count = copy("проверено $checked из $total", "$checked/$total checked")
            if (progressCount.text != count) progressCount.text = count
            progress.contentDescription = copy(
                "проверено $checked из $total стратегий, $percentValue процентов",
                "$checked of $total strategies checked, $percentValue percent",
            )
            val state = progressStateText()
            if (progressState.text != state) progressState.text = state
            progressState.contentDescription = state
        }

        fun refreshResults(results: List<LocalStrategyResult>) {
            val byStrategy = results.associateBy { it.strategy }
            strategyRows.values.forEach { row ->
                val result = byStrategy[row.strategy] ?: LocalStrategyResult(row.strategy, "pending", emptyList())
                if (row.lastResult != result) {
                    row.lastResult = result
                    listOf("youtube", "discord", "cloudflare").forEachIndexed { index, target ->
                        val state = LocalStrategyPresentation.serviceState(result, target)
                        updateCell(row.cells[index], state, stateLabel(state))
                        row.cells[index].root.contentDescription = "$target: ${stateDescription(state)}"
                    }
                    val ping = LocalStrategyPresentation.pingMillis(result)
                    val pingState = LocalStrategyPresentation.pingState(result)
                    updateCell(row.cells[3], pingState, ping?.let { copy("$it мс", "$it ms") } ?: stateLabel(pingState))
                    row.cells[3].root.contentDescription = copy(
                        ping?.let { "ping: $it миллисекунд" } ?: "ping: ${stateDescription(pingState)}",
                        ping?.let { "ping: $it milliseconds" } ?: "ping: ${stateDescription(pingState)}",
                    )

                    val engineError = result.resources.firstOrNull { it.name == "engine" }?.error
                    row.detailError.visibility = if (engineError.isNullOrBlank()) View.GONE else View.VISIBLE
                    row.detailError.text = engineError?.lowercase()
                    row.detailTable.visibility = if (engineError.isNullOrBlank()) View.VISIBLE else View.GONE
                    val measured = result.resources.associateBy { it.name }
                    row.detailRows.forEach { detail ->
                        val resource = measured[detail.name]
                        listOf(resource?.http, resource?.tls13).forEachIndexed { index, raw ->
                            val state = LocalStrategyPresentation.fieldState(result.state, raw)
                            val text = when {
                                state == LocalStrategyCellState.OK && index == 0 && resource?.httpStatus != null ->
                                    "✓ ${resource.httpStatus}"
                                state == LocalStrategyCellState.OK -> "✓ ok"
                                state == LocalStrategyCellState.FAILED ->
                                    "× ${raw?.substringBefore(' ')?.take(5) ?: "fail"}"
                                else -> stateLabel(state)
                            }
                            updateCell(detail.cells[index], state, text)
                            detail.cells[index].root.contentDescription =
                                "${detail.name}: ${stateDescription(state)}"
                        }
                        val resourcePing = resource?.millis
                        val resourcePingState = when {
                            resourcePing != null -> LocalStrategyCellState.OK
                            result.state == "running" -> LocalStrategyCellState.CHECKING
                            result.state == "pending" -> LocalStrategyCellState.PENDING
                            else -> LocalStrategyCellState.FAILED
                        }
                        updateCell(detail.cells[2], resourcePingState,
                            resourcePing?.let { copy("$it мс", "$it ms") } ?: stateLabel(resourcePingState))
                        detail.cells[2].root.contentDescription = copy(
                            resourcePing?.let { "ping: $it миллисекунд" }
                                ?: "ping: ${stateDescription(resourcePingState)}",
                            resourcePing?.let { "ping: $it milliseconds" }
                                ?: "ping: ${stateDescription(resourcePingState)}",
                        )
                    }
                }
            }
            refreshProgress(results)
        }

        fun finish(message: String, failed: Boolean) {
            waiting = false
            measuring = false
            outcome = message
            progressState.setTextColor(if (failed) DeyttUi.MUTED else DeyttUi.TEXT)
            refreshActions()
            refreshProgress(LocalStrategyProbe.results)
        }

        strategyRows.values.forEach { row ->
            row.selectArea.setOnClickListener {
                if (!waiting && !measuring && candidate != row.strategy) {
                    candidate = row.strategy
                    refreshSelection()
                }
            }
            row.disclosure.setOnClickListener {
                row.expanded = !row.expanded
                row.details.visibility = if (row.expanded) View.VISIBLE else View.GONE
                row.disclosure.text = if (row.expanded) "⌃" else "⌄"
                row.disclosure.contentDescription = copy(
                    if (row.expanded) "скрыть подробности" else "показать подробности",
                    if (row.expanded) "hide details" else "show details",
                )
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                    row.disclosure.stateDescription = copy(
                        if (row.expanded) "подробности открыты" else "подробности скрыты",
                        if (row.expanded) "details expanded" else "details collapsed",
                    )
                }
            }
        }

        val tick = object : Runnable {
            override fun run() {
                if (closed) return
                if (waiting) {
                    if (!ConnectVpnService.isRunning() && !AwgTunnelController.isRunning() &&
                        !AwgTunnelController.isStopping()
                    ) {
                        waiting = false
                        measuring = true
                        observedStart = false
                        previousGeneration = LocalStrategyProbe.generation
                        requestedAt = SystemClock.elapsedRealtime()
                        refreshActions()
                        refreshProgress(LocalStrategyProbe.results)
                        val intent = Intent(host, ConnectVpnService::class.java)
                            .setAction(ConnectVpnService.ACTION_START)
                            .putExtra("local_measure", true)
                        try {
                            if (Build.VERSION.SDK_INT >= 26) host.startForegroundService(intent)
                            else host.startService(intent)
                        } catch (_: Exception) {
                            finish(copy("не удалось запустить проверку", "could not start checks"), true)
                        }
                    } else if (SystemClock.elapsedRealtime() - requestedAt > 15000) {
                        finish(copy("соединение не остановилось. повторите", "connection did not stop. retry"), true)
                    }
                }
                if (measuring) {
                    if (LocalStrategyProbe.generation != previousGeneration) observedStart = true
                    if (observedStart) {
                        val results = LocalStrategyProbe.results
                        refreshResults(results)
                        if (!LocalStrategyProbe.running && !ConnectVpnService.isRunning()) {
                            val best = if (LocalStrategyProbe.completed)
                                LocalStrategyProbe.recommend(results, applied) else null
                            if (best != null) candidate = best
                            refreshSelection()
                            finish(
                                LocalStrategyProbe.failure
                                    ?: best?.let {
                                        if (results.any { row -> row.strategy == best && row.youtubeReachable })
                                            copy("лучшая стратегия: $it", "best strategy: $it")
                                        else copy("для discord: $it · видео youtube не подтверждено",
                                            "for discord: $it · youtube video unverified")
                                    }
                                    ?: copy("подходящая стратегия не найдена", "no working strategy found"),
                                best == null,
                            )
                        }
                    } else if (SystemClock.elapsedRealtime() - requestedAt > 5000) {
                        finish(copy("проверка не запустилась. повторите", "checks did not start. retry"), true)
                    }
                }
                if (waiting || measuring) handler.postDelayed(this, 200)
            }
        }

        fun begin() {
            if (closed || waiting || measuring) return
            if (host.requestRouteProbePermission(localBypass = true) { if (!closed) begin() }) return
            outcome = null
            waiting = true
            requestedAt = SystemClock.elapsedRealtime()
            refreshActions()
            refreshResults(emptyList())
            progressState.setTextColor(DeyttUi.MUTED)
            if (ConnectVpnService.isRunning())
                host.startService(Intent(host, ConnectVpnService::class.java).setAction(ConnectVpnService.ACTION_STOP))
            if (AwgTunnelController.isRunning()) AwgTunnelController.stop(host, publishStatus = false)
            handler.post(tick)
        }

        stop.setOnClickListener {
            if (!waiting && !measuring) return@setOnClickListener
            if (measuring) {
                LocalStrategyProbe.cancel()
                if (ConnectVpnService.isRunning())
                    host.startService(Intent(host, ConnectVpnService::class.java).setAction(ConnectVpnService.ACTION_STOP))
            }
            waiting = false
            measuring = false
            finish(copy("проверка остановлена", "check stopped"), false)
        }
        findBest.setOnClickListener { begin() }
        apply.setOnClickListener {
            if (waiting || measuring || candidate !in LocalBypassProfile.strategies) return@setOnClickListener
            preferences.edit().putString("strategy", candidate).apply()
            applied = candidate
            host.getCachedRouteCatalog().firstOrNull { it.protocol == RouteProtocol.LOCAL }
                ?.let { host.selectRoute(it, navigateHome = false) }
            dialog.dismiss()
        }
        close.setOnClickListener { dialog.dismiss() }
        dialog.setOnDismissListener {
            closed = true
            handler.removeCallbacksAndMessages(null)
            if (measuring) {
                LocalStrategyProbe.cancel()
                host.startService(Intent(host, ConnectVpnService::class.java).setAction(ConnectVpnService.ACTION_STOP))
            }
        }

        refreshSelection()
        refreshActions()
        refreshResults(LocalStrategyProbe.results)
        dialog.show()
        if (ConnectVpnService.isRunning() || AwgTunnelController.isRunning()) {
            outcome = copy("отключите текущее соединение для проверки", "disconnect the current connection to run checks")
            finish(outcome!!, false)
        } else begin()
    }
}
