package space.deytt.connect

import android.graphics.Color
import android.graphics.drawable.ColorDrawable
import android.graphics.drawable.GradientDrawable
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.widget.FrameLayout
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import space.deytt.connect.AppLanguage.uiCopy
import space.deytt.connect.DeyttUi.AMBER
import space.deytt.connect.DeyttUi.LINE
import space.deytt.connect.DeyttUi.MUTED
import space.deytt.connect.DeyttUi.TEXT
import space.deytt.connect.DeyttUi.dp
import space.deytt.connect.DeyttUi.rowSurface
import space.deytt.connect.DeyttUi.header
import space.deytt.connect.DeyttUi.note
import space.deytt.connect.DeyttUi.prefersReducedMotion
import space.deytt.connect.DeyttUi.pressFeedback
import space.deytt.connect.DeyttUi.ripple
import space.deytt.connect.DeyttUi.cardSurface
import space.deytt.connect.DeyttUi.rounded
import space.deytt.connect.DeyttUi.routePairMark
import space.deytt.connect.DeyttUi.row
import space.deytt.connect.DeyttUi.screen
import space.deytt.connect.DeyttUi.sectionLabel
import space.deytt.connect.DeyttUi.spacer
import space.deytt.connect.DeyttUi.text

internal class RoutePageView(
    private val host: MainActivity,
    private val copy: (String, String) -> String,
    private val presenter: RouteProbePresenter,
) {
    var updateScrollMotion: (() -> Unit)? = null
        private set

    fun build(
        expandedCountryCodes: MutableSet<String>,
        onScrollChanged: (Int) -> Unit,
        initialScrollY: Int,
    ): View {
        val routes = host.getCachedRouteCatalog()
        val profileFingerprint = RouteQualityStore.configurationFingerprint(host.getCachedSubscriptionContent().orEmpty())
        val routeConfigurationKeys = RouteQualityStore.configurationKeys(host, routes, profileFingerprint)
        val storedSamples = RouteQualityStore.readAll(host, routeConfigurationKeys)
        val selectedId = host.getCachedSelectedRoute().id
        val countryGroups = RouteCatalog.countryGroups(routes)
        val material = DeyttUi.style == InterfaceStyle.MATERIAL
        val compactRu = material && AppLanguage.current(host) == AppLanguage.RU
        expandedCountryCodes.retainAll(countryGroups.mapTo(mutableSetOf()) { it.first })
        val root = host.screen(withBackdrop = true)
        root.addView(host.header("", "Маршруты"))
        root.addView(spacer(8, host))
        if (!material) root.addView(host.text(
            copy(
                "Откройте страну — проверим отклик её маршрутов и скорость по очереди. Дождитесь результата.",
                "Open a country to check its routes. Response checks start together; speed tests follow one by one.",
            ),
            13f,
            MUTED,
        ).apply { setPadding(0, 0, 0, host.dp(18)) })

        val subscriptionRow = host.row(
            copy("Обновить подписку", "Refresh subscription"),
            copy("Загрузить доступные маршруты", "Load available routes"),
            "SUBSCRIPTION_ICON",
        )
        val labels = (subscriptionRow as? ViewGroup)?.getChildAt(1) as? LinearLayout
        val subtitleView = labels?.getChildAt(1) as? TextView

        fun showRefreshIdle() {
            if (material) subtitleView?.visibility = View.GONE
            else {
                subtitleView?.text = host.uiCopy(copy("Загрузить доступные маршруты", "Load available routes"))
                subtitleView?.setTextColor(MUTED)
            }
        }

        fun applyRefreshState(animateSuccess: Boolean = false) {
            subtitleView?.visibility = View.VISIBLE
            if (SubscriptionRefreshState.inFlight) {
                val phaseText = SubscriptionRefreshState.phaseDescription.ifBlank {
                    copy("Обновляем подписку и маршруты…", "Refreshing subscription and routes…")
                }
                subtitleView?.text = host.uiCopy(phaseText)
                subtitleView?.setTextColor(DeyttUi.SKY)
                return
            }

            val elapsedSinceSuccess = android.os.SystemClock.elapsedRealtime() - SubscriptionRefreshState.lastSuccessTimestamp
            if (SubscriptionRefreshState.lastSuccessTimestamp > 0L && elapsedSinceSuccess < 4000L) {
                val successMsg = SubscriptionRefreshState.lastMessage.ifBlank {
                    copy("✓ Маршруты обновлены", "✓ Routes updated")
                }
                subtitleView?.text = host.uiCopy(successMsg)
                subtitleView?.setTextColor(DeyttUi.MINT)
                if (animateSuccess && !host.prefersReducedMotion()) {
                    subscriptionRow.animate()
                        .scaleX(1.03f)
                        .scaleY(1.03f)
                        .setDuration(160L)
                        .withEndAction {
                            subscriptionRow.animate()
                                .scaleX(1f)
                                .scaleY(1f)
                                .setDuration(220L)
                                .start()
                        }
                        .start()
                }
                subscriptionRow.postDelayed({
                    if (!SubscriptionRefreshState.inFlight &&
                        (android.os.SystemClock.elapsedRealtime() - SubscriptionRefreshState.lastSuccessTimestamp >= 3900L)
                    ) {
                        showRefreshIdle()
                    }
                }, (4000L - elapsedSinceSuccess).coerceAtLeast(100L))
                return
            }

            if (SubscriptionRefreshState.currentPhase == SubscriptionRefreshState.Phase.FAILURE) {
                subtitleView?.text = SubscriptionRefreshState.lastMessage.ifBlank {
                    host.uiCopy(copy("Ошибка обновления", "Update failed"))
                }
                subtitleView?.setTextColor(DeyttUi.CORAL)
                return
            }

            showRefreshIdle()
        }

        subscriptionRow.setOnClickListener {
            if (SubscriptionRefreshState.inFlight) return@setOnClickListener
            val url = SubscriptionClient.getSavedSubscriptionUrl(host)
            val token = TelegramSessionStore.read(host)
            if (url == null && token == null) {
                host.openSetup()
                return@setOnClickListener
            }
            host.refreshSubscriptionManually()
        }

        val refreshListener = {
            host.runOnUiThread {
                if (!host.isFinishing && !host.isDestroyed) {
                    val isSuccess = SubscriptionRefreshState.currentPhase == SubscriptionRefreshState.Phase.SUCCESS
                    applyRefreshState(animateSuccess = isSuccess)
                }
            }
        }
        subscriptionRow.addOnAttachStateChangeListener(object : View.OnAttachStateChangeListener {
            override fun onViewAttachedToWindow(v: View) {
                SubscriptionRefreshState.addListener(refreshListener)
                applyRefreshState(false)
            }
            override fun onViewDetachedFromWindow(v: View) {
                SubscriptionRefreshState.removeListener(refreshListener)
            }
        })
        applyRefreshState(false)
        root.addView(subscriptionRow)
        root.addView(spacer(14, host))

        val quickGroup = routeGroup()
        routes.firstOrNull { it.protocol == RouteProtocol.LOCAL }?.let { route ->
            appendToGroup(quickGroup, host.row("byedpi", if (compactRu) "без смены ip" else copy("без смены ip · автоматический подбор", "keeps ip · automatic strategy"), "ROUTE_AUTO",
                copy("подобрать", "check"), emphasis = selectedId == route.id)
                .apply { setOnClickListener {
                    LocalStrategyDialog.show(host)
                } })
        }
        routes.firstOrNull { it.protocol == RouteProtocol.AUTO }?.let { route ->
            val isSelected = selectedId == route.id
            val actionText = if (isSelected) copy("выбрано", "selected") else copy("выбрать", "select")
            val autoRow = host.row("Автоподбор", if (compactRu) "" else "Выберем доступный узел", "ROUTE_AUTO", actionText, emphasis = isSelected)
                .apply {
                    if (compactRu) (getChildAt(1) as LinearLayout).getChildAt(1).visibility = View.GONE
                    setOnClickListener { host.selectRoute(route) }
                }
            appendToGroup(quickGroup, autoRow)
        }
        routes.firstOrNull { it.protocol == RouteProtocol.RU_DE || it.protocol == RouteProtocol.LTE }?.let { route ->
            appendToGroup(quickGroup, buildLteWhitelistRow(route, selectedId == route.id))
        }
        if (quickGroup.childCount > 0) {
            if (!compactRu) root.addView(host.sectionLabel("быстрый выбор"))
            root.addView(quickGroup)
        }

        root.addView(spacer(24, host))
        root.addView(host.sectionLabel(copy("Страны", "Countries")))
        val countryCards = ArrayList<View>(countryGroups.size)
        countryGroups.forEachIndexed { countryIndex, (code, countryRoutes) ->
            val networkRoutes = countryRoutes.filter { it.engine == TunnelEngine.LIBBOX }
                .sortedBy { presenter.routeProtocolOrder(it.protocol) }
            val awgRoutes = countryRoutes.filter { it.engine == TunnelEngine.AMNEZIAWG }
            val first = countryRoutes.first()
            val cachedSamples = countryRoutes.mapNotNull { route -> storedSamples[route.id] }
            val measuredCached = cachedSamples.filter { it.latencyMillis?.let(RouteProbeStatistics::isValidLatencyMillis) == true }
            val bestCachedId: String? = when {
                measuredCached.isEmpty() -> null
                measuredCached.size == 1 -> measuredCached.first().routeId
                else -> RouteProbeScoring.bestRouteId(cachedSamples) ?: measuredCached.minByOrNull { it.latencyMillis!! }?.routeId
            }
            val worstCachedId: String? = when {
                measuredCached.size < 2 -> null
                else -> measuredCached.filter { it.routeId != bestCachedId }.maxByOrNull { it.latencyMillis!! }?.routeId
            }
            val protocolSummary = countryRoutes.map { route ->
                when (route.protocol) {
                    RouteProtocol.LOCAL -> "byedpi"
                    RouteProtocol.AWG15 -> "awg1.5"
                    RouteProtocol.AWG31 -> "awg3.1"
                    else -> when (route.engine) {
                        TunnelEngine.LIBBOX -> route.protocol.title
                        TunnelEngine.AMNEZIAWG -> route.protocol.title
                        TunnelEngine.OPENFLUX -> route.protocol.title
                        TunnelEngine.LOCAL -> route.protocol.title
                        TunnelEngine.L3AP -> route.protocol.title
                    }
                }
            }.distinct().joinToString(" · ")
            val headerDivider = View(host).apply {
                setBackgroundColor(LINE)
                visibility = if (code in expandedCountryCodes) View.VISIBLE else View.GONE
            }
            val detail = LinearLayout(host).apply {
                orientation = LinearLayout.VERTICAL
                visibility = if (code in expandedCountryCodes) View.VISIBLE else View.GONE
                if (material) {
                    background = host.rounded(if (DeyttUi.materialDark) DeyttUi.SURFACE_2 else DeyttUi.BG, 18f)
                    clipToOutline = true
                    setPadding(host.dp(4), host.dp(4), host.dp(4), host.dp(4))
                } else {
                    setBackgroundColor(Color.TRANSPARENT)
                    setPadding(0, 0, 0, 0)
                }
            }
            val summary = host.text(
                presenter.styling.cachedLatencySummary(cachedSamples) ?: copy("Отклик: —", "Response: —"),
                11f,
                MUTED,
            ).apply {
                maxLines = 2
                setPadding(0, host.dp(8), 0, host.dp(8))
            }
            val summaryProgress = InlineMetricProgress(summary)
            summary.visibility = View.GONE
            val countryState = lazy(LazyThreadSafetyMode.NONE) {
                val rowById = linkedMapOf<String, ProbeRouteRow>()
                countryRoutes.forEachIndexed { index, route ->
                    if (index > 0 && !material) detail.addView(View(host).apply { setBackgroundColor(LINE) },
                        LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, host.dp(1)).apply {
                            leftMargin = host.dp(58)
                            rightMargin = host.dp(16)
                        })
                    val isAwg = route.engine == TunnelEngine.AMNEZIAWG
                    val isTrial = route.isTrialRoute()
                    val isDirect = !route.isCascadeRoute()
                    val mark = if (isDirect) "[⚡]" else "[🛰️]"
                    val mode = if (isDirect) "(speed)" else "(stable)"
                    val cc = if (isTrial) route.profileName ?: "de-2 · trial" else RouteCatalog.displayCode(route.countryCode)
                    val proto = when (route.protocol) {
                        RouteProtocol.VLESS -> route.transportLabel
                        RouteProtocol.TROJAN -> "trojan"
                        RouteProtocol.HYSTERIA2 -> "hysteria"
                        RouteProtocol.TUIC -> "tuic"
                        RouteProtocol.L3AP -> "l3ap"
                        RouteProtocol.AWG15 -> "amneziawg 1.5"
                        RouteProtocol.AWG31 -> "amneziawg 3.1"
                        else -> route.profileName ?: route.protocol.title.lowercase()
                    }
                    val rowTitle = when (route.protocol) {
                        RouteProtocol.LTE -> "lte • белые списки"
                        else -> "$mark $cc • $proto $mode"
                    }
                    val rowSubtitle = if (isTrial) {
                        copy("прямой · триальный", "direct · trial")
                    } else if (isAwg) {
                        if (isDirect) copy("прямой · amneziawg", "direct · amneziawg") else copy("каскадный · amneziawg", "cascade · amneziawg")
                    } else when (route.protocol) {
                        RouteProtocol.VLESS, RouteProtocol.TROJAN,
                        RouteProtocol.HYSTERIA2, RouteProtocol.TUIC, RouteProtocol.ANYTLS,
                        RouteProtocol.L3AP ->
                            if (compactRu) { if (isDirect) "напрямую" else "каскад" }
                            else if (isDirect) copy("прямой маршрут", "direct route") else copy("каскадный маршрут", "cascade route")
                        else -> route.protocol.detail
                    }
                    val cached = storedSamples[route.id]
                    val isBest = route.id == bestCachedId
                    val isWorst = route.id == worstCachedId
                    val grade = when {
                        isBest -> RouteGrade.GOOD
                        isWorst -> RouteGrade.POOR
                        cached?.latencyMillis != null -> RouteGrade.MEDIUM
                        else -> RouteGrade.UNRATED
                    }
                    val showPing = RouteProbePreferences.measurePing(host)
                    val showSpeed = RouteProbePreferences.measureSpeed(host)
                    val metric = host.text(
                        presenter.styling.sampleLabel(
                            cached ?: RouteProbeSample(route.id, null, null),
                            isBest, isWorst, showPing = showPing, showSpeed = showSpeed,
                        ),
                        11f,
                        presenter.styling.gradeColor(grade),
                    ).apply {
                        maxLines = 2
                        setPadding(0, host.dp(4), 0, host.dp(8))
                        if (isBest || isWorst) setTypeface(null, android.graphics.Typeface.BOLD)
                    }
                    val progress = InlineMetricProgress(metric)
                    val leading = when {
                        isAwg -> if (isDirect) "⚡" else "🛰️"
                        else -> presenter.protocolMark(route.protocol, route.countryCode)
                    }
                    val item = host.row(rowTitle, rowSubtitle, leading, "",
                        emphasis = route.id == selectedId)
                    presenter.styling.applyRankBackground(item, grade, route.id == selectedId)
                    if (material) {
                        item.setPadding(host.dp(10), host.dp(8), host.dp(10), host.dp(8))
                    }
                    val materialLight = DeyttUi.materialLight
                    val protocolDrawable = when (route.protocol) {
                        RouteProtocol.AWG15, RouteProtocol.AWG31 ->
                            if (materialLight) R.drawable.ic_amneziawg_material_light else R.drawable.ic_amneziawg
                        RouteProtocol.VLESS ->
                            if (materialLight) R.drawable.ic_xray_material_light else R.drawable.ic_xray
                        RouteProtocol.TROJAN ->
                            if (materialLight) R.drawable.ic_trojan_material_light else R.drawable.ic_trojan
                        RouteProtocol.HYSTERIA2 ->
                            if (materialLight) R.drawable.ic_hysteria_material_light else R.drawable.ic_hysteria
                        RouteProtocol.TUIC ->
                            if (materialLight) R.drawable.ic_tuic_material_light else R.drawable.ic_tuic
                        RouteProtocol.ANYTLS ->
                            if (materialLight) R.drawable.ic_anytls_material_light else R.drawable.ic_anytls
                        RouteProtocol.L3AP ->
                            if (materialLight) R.drawable.ic_l3ap_material_light else R.drawable.ic_l3ap
                        else -> null
                    }
                    protocolDrawable?.let { resource ->
                        val old = item.getChildAt(0)
                        val params = old.layoutParams
                        item.removeViewAt(0)
                        item.addView(android.widget.ImageView(host).apply {
                            setImageResource(resource)
                            scaleType = android.widget.ImageView.ScaleType.FIT_CENTER
                            setPadding(host.dp(5), host.dp(5), host.dp(5), host.dp(5))
                            contentDescription = route.protocol.title
                        }, 0, params)
                    }
                    val metricsColumn = item.getChildAt(1) as LinearLayout
                    if (material) {
                        (metricsColumn.getChildAt(0) as? TextView)?.apply {
                            textSize = 14f
                            setTextColor(TEXT)
                        }
                        (metricsColumn.getChildAt(1) as? TextView)?.apply {
                            textSize = 11f
                            maxLines = Int.MAX_VALUE
                            ellipsize = null
                        }
                    }
                    if (material) metric.setPadding(0, host.dp(4), 0, host.dp(2))
                    metricsColumn.addView(metric)
                    item.setOnClickListener { host.selectRoute(route) }
                    val probeRow = ProbeRouteRow(route, metric, progress, item)
                    if (isAwg) {
                        metric.text = presenter.styling.sampleLabel(
                            cached ?: RouteProbeSample(route.id, null, null),
                            isBest, isWorst, showPing = showPing, showSpeed = showSpeed,
                        )
                        metric.setOnClickListener { presenter.startAwgProbe(probeRow) }
                    }
                    rowById[route.id] = probeRow
                    if (material) {
                        detail.addView(item, LinearLayout.LayoutParams(
                            ViewGroup.LayoutParams.MATCH_PARENT,
                            ViewGroup.LayoutParams.WRAP_CONTENT,
                        ).apply {
                            topMargin = host.dp(2)
                            bottomMargin = host.dp(2)
                        })
                    } else detail.addView(item)
                }
                CountryProbeState(code, networkRoutes + awgRoutes + countryRoutes.filter { it.engine == TunnelEngine.L3AP }, rowById, summary, summaryProgress)
            }
            if (code in expandedCountryCodes) countryState.value
            val countryTitle = if (RouteCatalog.isCountryCode(code)) AppLanguage.countryName(host, code) else first.country
            val countrySelected = countryRoutes.any { it.id == selectedId }
            fun flagSurface(expanded: Boolean) = when {
                countrySelected -> PetalBadge(DeyttUi.SURFACE)
                expanded -> PetalBadge()
                else -> host.rounded(DeyttUi.SURFACE_2, 20f)
            }
            fun countrySurface(expanded: Boolean) = GradientDrawable().apply {
                val top = host.dp(if (countryIndex == 0 || expanded) 26 else 7).toFloat()
                val bottom = host.dp(if (countryIndex == countryGroups.lastIndex || expanded) 26 else 7).toFloat()
                cornerRadii = floatArrayOf(top, top, top, top, bottom, bottom, bottom, bottom)
                setColor(when {
                    countrySelected -> DeyttUi.SELECTED
                    expanded -> DeyttUi.SURFACE_2
                    else -> DeyttUi.SURFACE
                })
            }
            val countryGroup = routeGroup()
            val countryHeader = host.row(
                countryTitle,
                if (protocolSummary.isBlank()) "Маршруты не найдены" else protocolSummary,
                first.flag,
                "⌄",
                emphasis = countrySelected,
            ).apply {
                contentDescription = host.uiCopy("Раскрыть выходы $countryTitle; откроется проверка HTTP маршрутов")
                background = ColorDrawable(Color.TRANSPARENT)
                if (material) {
                    minimumHeight = host.dp(68)
                    setPadding(host.dp(14), host.dp(10), host.dp(14), host.dp(10))
                    (getChildAt(0) as? TextView)?.apply {
                        background = flagSurface(code in expandedCountryCodes)
                        letterSpacing = 0f
                        setTextSize(android.util.TypedValue.COMPLEX_UNIT_DIP, 21f)
                    }
                    val labels = getChildAt(1) as? LinearLayout
                    (labels?.getChildAt(0) as? TextView)?.apply {
                        textSize = 16f
                        setTextColor(TEXT)
                    }
                    (labels?.getChildAt(1) as? TextView)?.apply {
                        textSize = 11f
                        maxLines = Int.MAX_VALUE
                        ellipsize = null
                        setTextColor(MUTED)
                    }
                }
                findViewWithTag<android.widget.ImageView>("country-chevron")?.rotation = if (code in expandedCountryCodes) 270f else 90f
                setOnClickListener {
                    val expanded = detail.visibility != View.VISIBLE
                    detail.animate().cancel()
                    for (i in 0 until detail.childCount) {
                        detail.getChildAt(i).animate().cancel()
                    }
                    detail.visibility = if (expanded) View.VISIBLE else View.GONE
                    headerDivider.visibility = if (expanded) View.VISIBLE else View.GONE
                    if (expanded) expandedCountryCodes.add(code) else expandedCountryCodes.remove(code)
                    if (material) {
                        countryGroup.background = countrySurface(expanded)
                        getChildAt(0).background = flagSurface(expanded)
                        host.animateBadge(getChildAt(0))
                    }
                    val chevron = findViewWithTag<android.widget.ImageView>("country-chevron")
                    val targetRotation = if (expanded) 270f else 90f
                    val canAnimate = with(DeyttUi) { host.motionAllowed() }
                    chevron?.animate()?.cancel()
                    if (canAnimate && chevron != null) {
                        chevron.animate()
                            .rotation(targetRotation)
                            .setDuration(260L)
                            .setInterpolator(DeyttUi.appleEase)
                            .start()
                    } else {
                        chevron?.rotation = targetRotation
                    }
                    if (expanded && canAnimate) {
                        detail.alpha = 0f
                        detail.translationY = -host.dp(6).toFloat()
                        detail.animate()
                            .alpha(1f)
                            .translationY(0f)
                            .setDuration(240L)
                            .setInterpolator(DeyttUi.appleEase)
                            .start()
                        for (i in 0 until detail.childCount) {
                            val child = detail.getChildAt(i)
                            child.alpha = 0f
                            child.translationY = host.dp(6).toFloat()
                            child.animate()
                                .alpha(1f)
                                .translationY(0f)
                                .setStartDelay(minOf(i * 22L, 140L))
                                .setDuration(220L)
                                .setInterpolator(DeyttUi.appleEase)
                                .start()
                        }
                    } else {
                        detail.alpha = 1f
                        detail.translationY = 0f
                        for (i in 0 until detail.childCount) {
                            val child = detail.getChildAt(i)
                            child.alpha = 1f
                            child.translationY = 0f
                        }
                    }
                    if (expanded) presenter.startCountryProbe(countryState.value)
                    else presenter.cancelCountryProbe(countryState.value)
                }
            }
            countryCards.add(countryGroup)
            countryGroup.background = if (material) countrySurface(code in expandedCountryCodes)
                else host.rowSurface(countrySelected, 22f)
            countryGroup.clipToOutline = true
            if (material) countryGroup.setPadding(0, 0, 0, 0)
            countryGroup.addView(countryHeader)
            countryGroup.addView(headerDivider, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, host.dp(1)).apply {
                if (material) {
                    leftMargin = host.dp(16)
                    rightMargin = host.dp(16)
                }
            })
            countryGroup.addView(detail, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
                if (material) {
                    leftMargin = host.dp(4)
                    rightMargin = host.dp(4)
                    bottomMargin = host.dp(4)
                }
            })
            root.addView(countryGroup)
            root.addView(spacer(if (material) 3 else 8, host))
        }
        if (routes.isEmpty()) {
            root.addView(host.note("Пока нет маршрутов. Обновите подписку по ссылке, с которой открывали приложение.", AMBER))
        }
        root.addView(spacer(18, host))
        return ScrollView(host).apply {
            isFillViewport = true
            isVerticalScrollBarEnabled = false
            clipToPadding = false
            overScrollMode = View.OVER_SCROLL_NEVER
            addView(root)
            val distance = host.dp(64)
            val travel = host.dp(8)
            val dock = host.dp(LiquidGlassDock.HEIGHT_DP + 12)
            val applyMotion = {
                val viewport = height - dock
                for (i in countryCards.indices) {
                    val card = countryCards[i]
                    val edge = if (host.pageMotionEnabled && viewport > distance * 2) {
                        PageMotion.edge(card.top - scrollY, card.bottom - scrollY, viewport, distance)
                    } else 0f
                    val amount = kotlin.math.abs(edge)
                    card.translationY = edge * travel
                    card.alpha = 1f - .42f * amount
                    card.scaleX = 1f - .045f * amount
                    card.scaleY = card.scaleX
                }
            }
            updateScrollMotion = applyMotion
            root.addOnLayoutChangeListener { _, _, _, _, _, _, _, _, _ -> applyMotion() }
            setOnScrollChangeListener { _, _, scrollY, _, _ ->
                onScrollChanged(scrollY)
                applyMotion()
            }
            post { scrollTo(0, initialScrollY) }
        }
    }

    internal fun buildLteWhitelistRow(route: DeyttRoute, selected: Boolean): View {
        val material = DeyttUi.style == InterfaceStyle.MATERIAL
        val root = LinearLayout(host).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            minimumHeight = host.dp(64)
            setPadding(host.dp(8), host.dp(8), host.dp(8), host.dp(8))
            background = if (material) ColorDrawable(Color.TRANSPARENT) else host.rowSurface(selected, 22f)
            isClickable = true
            isFocusable = true
            foreground = host.ripple(22f)
            host.pressFeedback(this, .99f)
            setOnClickListener { host.selectRoute(route) }
        }
        val leadingMark = host.routePairMark(selected)
        root.addView(leadingMark, LinearLayout.LayoutParams(host.dp(40), host.dp(40)).apply { marginEnd = host.dp(10) })

        val meta = SubscriptionMetadataStore(host).read()
        val middle = LinearLayout(host).apply {
            orientation = LinearLayout.VERTICAL
            val title = host.text(copy("LTE · белые списки", "LTE · whitelist"), 15f, TEXT, android.graphics.Typeface.BOLD)
            addView(title)

            val limit = meta.lteLimitBytes
            val used = (meta.lteUsedBytes ?: 0L).coerceAtLeast(0L)
            val fraction = when {
                limit == null || limit <= 0L -> 0f
                used <= 0L -> 0f
                else -> (used.toDouble() / limit.toDouble()).toFloat().coerceIn(0.02f, 1f)
            }
            val barTrack = LinearLayout(host).apply {
                orientation = LinearLayout.HORIZONTAL
                weightSum = 1f
                background = host.rounded(
                    if (material) DeyttUi.SURFACE_2 else 0x28FFFFFF,
                    3f,
                    Color.TRANSPARENT,
                )
                if (fraction > 0f) {
                    val fill = View(host).apply {
                        val gd = GradientDrawable(
                            GradientDrawable.Orientation.LEFT_RIGHT,
                            if (material) intArrayOf(DeyttUi.SKY, DeyttUi.MINT)
                            else intArrayOf(0xFF38BDF8.toInt(), 0xFF10B981.toInt()),
                        )
                        gd.cornerRadius = host.dp(3).toFloat()
                        background = gd
                    }
                    addView(fill, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MATCH_PARENT, fraction))
                }
                if (fraction < 1f) {
                    addView(View(host), LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MATCH_PARENT, 1f - fraction))
                }
            }
            addView(barTrack, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, host.dp(4)).apply {
                topMargin = host.dp(5)
                bottomMargin = host.dp(4)
                marginEnd = host.dp(8)
            })

            val sub = host.text(lteRenewalText(meta), 11f, MUTED)
            addView(sub)
        }
        root.addView(middle, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))

        val action = host.text(
            if (selected) copy("выбрано", "selected") else copy("выбрать", "select"),
            12f,
            if (selected) DeyttUi.SKY else DeyttUi.TEXT,
            android.graphics.Typeface.BOLD
        ).apply {
            gravity = Gravity.CENTER
            maxLines = 1
            ellipsize = android.text.TextUtils.TruncateAt.END
            minWidth = host.dp(60)
            maxWidth = host.dp(84)
            minHeight = host.dp(36)
            setPadding(host.dp(8), host.dp(6), host.dp(8), host.dp(6))
            background = host.rowSurface(selected, 18f)
            isClickable = false
            isFocusable = false
        }
        root.addView(action, LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            leftMargin = host.dp(8)
        })
        return root
    }

    internal fun lteRenewalText(meta: SubscriptionMetadata): String {
        val cal = java.util.Calendar.getInstance()
        cal.add(java.util.Calendar.MONTH, 1)
        val ruMonth = when (cal.get(java.util.Calendar.MONTH)) {
            java.util.Calendar.JANUARY -> "января"
            java.util.Calendar.FEBRUARY -> "февраля"
            java.util.Calendar.MARCH -> "марта"
            java.util.Calendar.APRIL -> "апреля"
            java.util.Calendar.MAY -> "мая"
            java.util.Calendar.JUNE -> "июня"
            java.util.Calendar.JULY -> "июля"
            java.util.Calendar.AUGUST -> "августа"
            java.util.Calendar.SEPTEMBER -> "сентября"
            java.util.Calendar.OCTOBER -> "октября"
            java.util.Calendar.NOVEMBER -> "ноября"
            java.util.Calendar.DECEMBER -> "декабря"
            else -> "числа"
        }
        val enMonth = when (cal.get(java.util.Calendar.MONTH)) {
            java.util.Calendar.JANUARY -> "Jan 1"
            java.util.Calendar.FEBRUARY -> "Feb 1"
            java.util.Calendar.MARCH -> "Mar 1"
            java.util.Calendar.APRIL -> "Apr 1"
            java.util.Calendar.MAY -> "May 1"
            java.util.Calendar.JUNE -> "Jun 1"
            java.util.Calendar.JULY -> "Jul 1"
            java.util.Calendar.AUGUST -> "Aug 1"
            java.util.Calendar.SEPTEMBER -> "Sep 1"
            java.util.Calendar.OCTOBER -> "Oct 1"
            java.util.Calendar.NOVEMBER -> "Nov 1"
            java.util.Calendar.DECEMBER -> "Dec 1"
            else -> "the 1st"
        }
        val limit = meta.lteLimitBytes
        if (limit != null && limit > 0L) {
            val used = (meta.lteUsedBytes ?: 0L).coerceAtLeast(0L)
            val usedText = if (used == 0L) "0" else String.format(java.util.Locale.US, "%.1f", used / 1_000_000_000.0)
            val limitGb = Math.round(limit / 1_000_000_000.0)
            return copy("$usedText / $limitGb ГБ · до 1 $ruMonth", "$usedText / $limitGb GB · until $enMonth")
        }
        return copy("обход белых списков · до 1 $ruMonth", "whitelist bypass · until $enMonth")
    }

    internal fun routeGroup(): LinearLayout = LinearLayout(host).apply {
        orientation = LinearLayout.VERTICAL
        clipChildren = false
        clipToPadding = false
        if (DeyttUi.style == InterfaceStyle.MATERIAL) {
            background = host.cardSurface(radius = 20f)
            clipToOutline = true
            setPadding(host.dp(4), host.dp(4), host.dp(4), host.dp(4))
        }
    }

    internal fun appendToGroup(group: LinearLayout, item: View) {
        if (DeyttUi.style == InterfaceStyle.MATERIAL) {
            if (group.childCount > 0) {
                group.addView(View(host).apply { setBackgroundColor(LINE) }, LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT,
                    host.dp(1),
                ).apply {
                    leftMargin = host.dp(54)
                    rightMargin = host.dp(12)
                })
            }
            item.background = ColorDrawable(Color.TRANSPARENT)
            group.addView(item, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT))
        } else {
            group.addView(item, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
                if (group.childCount > 0) topMargin = host.dp(7)
            })
        }
    }

}
