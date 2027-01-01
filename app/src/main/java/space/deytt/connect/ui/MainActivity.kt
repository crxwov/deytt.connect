package space.deytt.connect

import android.Manifest
import android.app.Activity
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.graphics.Bitmap
import android.graphics.Color
import android.os.Build
import android.os.Bundle
import android.view.Gravity
import android.view.HapticFeedbackConstants
import android.view.MotionEvent
import android.view.View
import android.view.ViewGroup
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import androidx.core.content.ContextCompat
import androidx.core.view.ViewCompat
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.viewpager2.widget.ViewPager2
import space.deytt.connect.AppLanguage.uiCopy
import space.deytt.connect.DeyttUi.brandHeader
import space.deytt.connect.DeyttUi.button
import space.deytt.connect.DeyttUi.connectionSurface
import space.deytt.connect.DeyttUi.displayText
import space.deytt.connect.DeyttUi.dp
import space.deytt.connect.DeyttUi.mono
import space.deytt.connect.DeyttUi.note
import space.deytt.connect.DeyttUi.pressFeedback
import space.deytt.connect.DeyttUi.ripple
import space.deytt.connect.DeyttUi.rounded
import space.deytt.connect.DeyttUi.screen
import space.deytt.connect.DeyttUi.spacer
import space.deytt.connect.DeyttUi.text

class MainActivity : Activity() {
    private lateinit var globe: RouteGlobeView
    private var routeWave: RouteWave? = null
    private var subscriptionNotice: TextView? = null
    private val warningListener = android.content.SharedPreferences.OnSharedPreferenceChangeListener { _, key ->
        if (key == "subscription_warning" || key == null) updateSubscriptionNotice()
    }
    internal lateinit var globeBackdrop: FrameLayout
    internal lateinit var globeStage: FrameLayout
    internal lateinit var daytiMascot: DaytiMascotView
    private lateinit var shellRoot: LinearLayout
    internal lateinit var pager: ViewPager2
    private var navigationBar: LiquidGlassDock? = null
    internal lateinit var pageAdapter: TopLevelViewPagerAdapter
    internal lateinit var primaryPages: PrimaryPages
    private lateinit var statusInset: View
    internal lateinit var homeDestinationTitle: TextView
    internal lateinit var homeDestinationFlag: TextView
    internal lateinit var homeDestinationIcon: ImageView
    internal lateinit var action: TextView
    internal lateinit var routeTitleText: TextView

    internal var homeMapSlot: FrameLayout? = null
    internal var pageMotionEnabled = true
        private set
    private var pendingRoute: SelectedRoute? = null
    private var initialPage = 0
    private var cachedRouteCatalog: List<DeyttRoute>? = null
    private var cachedSubscriptionContent: String? = null
    private var cachedSelectedRoute: SelectedRoute? = null

    internal val floatingBannerPresenter: FloatingBannerPresenter by lazy {
        FloatingBannerPresenter(this, { if (::globeStage.isInitialized) globeStage else null }, { if (::statusInset.isInitialized) statusInset else null })
    }
    internal val telegramIdentityBridge: TelegramIdentityBridge by lazy {
        TelegramIdentityBridge(this, { if (::primaryPages.isInitialized) primaryPages.updateTelegramAvatar(it) }, { refreshAccountViews() })
    }
    internal val networkLocationCoordinator: NetworkLocationCoordinator by lazy {
        NetworkLocationCoordinator(this, ::isHomeApplicationRoutedByTunnel, { if (::pager.isInitialized) updatePrimaryPageMotion() }, { ::globe.isInitialized }, { if (::globe.isInitialized) globe else null }, { tunnelConnectionCoordinator.currentAutoRouteKey },
            onEgressLocationChanged = {
                val sel = SelectedRouteStore(this).read()
                if (sel.id == "auto") {
                    tunnelConnectionCoordinator.updateRouteFlow(sel)
                    homeMetricsCoordinator.updateQualityStrip()
                }
            })
    }
    internal val onboardingCoordinator: OnboardingCoordinator by lazy {
        OnboardingCoordinator(this)
    }
    private val mapRoutePickerSheet: MapRoutePickerSheet by lazy {
        MapRoutePickerSheet(this, ::selectRoute, ::selectTab, { networkLocationCoordinator.currentNetworkLocation })
    }
    internal val homeMetricExplanationSheet: HomeMetricExplanationSheet by lazy {
        HomeMetricExplanationSheet(this, { homeMetricsCoordinator.setMapTrafficActive(it) },
            { if (::globeStage.isInitialized) DeyttUi.setStarfieldMotion(globeStage, active = it) },
            { paused -> if (homeMetricsCoordinator.isQualityStripInitialized()) { homeMetricsCoordinator.pingValueProgress.setPaused(paused); homeMetricsCoordinator.speedValueProgress.setPaused(paused) } },
            { if (homeMetricsCoordinator.homeSpeedForeground && !isFinishing && !isDestroyed) { updatePrimaryPageMotion(); homeMetricsCoordinator.updateMapTraffic() } },
            { if (::globe.isInitialized) globe.selectTrafficFlow(it) })
    }
    internal val homeMetricsCoordinator: HomeMetricsCoordinator by lazy {
        HomeMetricsCoordinator(this, ::getCachedSelectedRoute, ::getCachedRouteCatalog, ::getCachedSubscriptionContent,
            { tunnelConnectionCoordinator.renderedPhase }, { homeMetricExplanationSheet.showHomeMetricExplanation(it) },
            { homeMetricExplanationSheet.isTrafficExplanationShowing() }, { ::pager.isInitialized && pager.currentItem == 0 },
            { tunnelConnectionCoordinator.homeConnectQueued }, { awgMeasurementCoordinator.temporaryAwgMeasurement },
            { if (::globe.isInitialized) globe.setTrafficActive(it) }, { tunnelConnectionCoordinator.currentAutoRouteKey },
            { tunnelConnectionCoordinator.currentAutoOutboundTag }, { if (::routeTitleText.isInitialized) routeTitleText else null },
            getEgressCountryCode = { networkLocationCoordinator.currentEgressLocation?.countryCode })
    }
    internal val tunnelConnectionCoordinator: TunnelConnectionCoordinator by lazy {
        TunnelConnectionCoordinator(this,
            getActionButton = { if (::action.isInitialized) action else null }, getGlobe = { if (::globe.isInitialized) globe else null },
            getPrimaryPages = { if (::primaryPages.isInitialized) primaryPages else null }, refreshPageAdapter = { if (::pageAdapter.isInitialized) pageAdapter.refresh(it) },
            rebuildRouteRow = ::rebuildRouteRow, cancelHomeRouteDownload = { homeMetricsCoordinator.cancelHomeRouteDownload() },
            cancelSelectedRouteLatency = { homeMetricsCoordinator.cancelSelectedRouteLatency() }, clearHomeMetricSamples = { homeMetricsCoordinator.clearHomeMetricSamples() },
            scheduleHomeMeasurements = { homeMetricsCoordinator.scheduleHomeMeasurements() }, updateMapTraffic = { homeMetricsCoordinator.updateMapTraffic() },
            refreshNetworkLocation = ::refreshNetworkLocation, isTemporaryAwgMeasurement = { awgMeasurementCoordinator.temporaryAwgMeasurement },
            restoreAwgMeasurement = { awgMeasurementCoordinator.restoreAwgMeasurement?.invoke() },
            cancelAwgMeasurementForSelection = { awgMeasurementCoordinator.cancelAwgMeasurementForSelection?.invoke() },
            selectTab = ::selectTab, invalidateRouteCatalogCache = ::invalidateRouteCatalogCache, updateQualityStrip = { homeMetricsCoordinator.updateQualityStrip() },
            updateNetworkLocationViews = { networkLocationCoordinator.updateNetworkLocationViews() }, setSelectedDestination = ::setSelectedDestination,
            onConnectionGenerationIncremented = { homeMetricsCoordinator.homeConnectionGeneration++ },
            onRouteSelected = { cachedSelectedRoute = null; homeMetricsCoordinator.clearHomeMetricSamples() },
            migrateRemovedSelectedRouteDelegate = ::migrateRemovedSelectedRoute,
            getEgressCountryCode = { networkLocationCoordinator.currentEgressLocation?.countryCode },
            isEgressLookupInFlight = { networkLocationCoordinator.egressRequestInFlight })
    }
    internal val awgMeasurementCoordinator: AwgMeasurementCoordinator by lazy {
        AwgMeasurementCoordinator(this, { homeMetricsCoordinator.clearHomeMetricSamples() },
            { tunnelConnectionCoordinator.pendingRoute = null; pendingRoute = null }, { refreshNetworkLocation(force = true) },
            ::rebuildRouteRow, { tunnelConnectionCoordinator.renderStoredState() }, { tunnelConnectionCoordinator.isSystemTunnelActive() },
            { waitForDiag, onFail, act -> tunnelConnectionCoordinator.awaitEnginesStopped(act, waitForDiagnostics = waitForDiag, onFailure = onFail) })
    }
    internal val subscriptionRefreshCoordinator: SubscriptionRefreshCoordinator by lazy {
        SubscriptionRefreshCoordinator(this, invalidateCache = ::invalidateRouteCatalogCache, rebuildRouteRow = ::rebuildRouteRow,
            onSetupRequested = ::openSetup, refreshPages = {
                if (::globe.isInitialized) globe.setAvailableLocations(availableMapLocations().map { it.key }.toSet())
                if (::pageAdapter.isInitialized) { pageAdapter.refresh(1); pageAdapter.refresh(2) }
            })
    }

    private val globalSubscriptionRefreshListener = {
        runOnUiThread {
            if (!isFinishing && !isDestroyed) {
                val isEn = AppLanguage.current(this@MainActivity) == AppLanguage.EN
                if (SubscriptionRefreshState.currentPhase == SubscriptionRefreshState.Phase.SUCCESS) {
                    val count = SubscriptionRefreshState.lastSuccessRoutesCount
                    val text = if (isEn) (if (count > 0) "Subscription updated · $count " + (if (count == 1) "route" else "routes") else "Subscription updated successfully")
                    else (if (count > 0) "Подписка обновлена · $count маршрутов" else "Подписка успешно обновлена")
                    val warning = SubscriptionClient.activeSubscriptionWarning(
                        getSharedPreferences("profile_settings", MODE_PRIVATE).getString("subscription_warning", null)
                    )
                    val detail = if (isEn) "Routes and keys synchronized" else "Маршруты и ключи синхронизированы"
                    showFloatingBanner(text, warning?.let { uiCopy(it.lineSequence().first()) } ?: detail, isSuccess = warning == null)
                } else if (SubscriptionRefreshState.currentPhase == SubscriptionRefreshState.Phase.FAILURE) {
                    val msg = SubscriptionRefreshState.lastMessage.ifBlank { if (isEn) "Update failed" else "Ошибка обновления" }
                    showFloatingBanner(if (isEn) "Subscription update failed" else "Ошибка обновления подписки", uiCopy(msg), isSuccess = false)
                }
            }
        }
    }

    private val statusReceiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context?, intent: Intent?) {
            if (intent?.action == ConnectVpnService.ACTION_ACTIVE_ROUTE) {
                val prevKey = tunnelConnectionCoordinator.currentAutoRouteKey
                val prevTag = tunnelConnectionCoordinator.currentAutoOutboundTag
                tunnelConnectionCoordinator.currentAutoRouteKey = RouteGlobeView.autoRouteKey(
                    intent.getStringExtra(ConnectVpnService.EXTRA_ACTIVE_ROUTE_KEY)
                )
                tunnelConnectionCoordinator.currentAutoOutboundTag = intent.getStringExtra(ConnectVpnService.EXTRA_ACTIVE_OUTBOUND_TAG)
                if (::globe.isInitialized) {
                    globe.setActiveAutoRoute(tunnelConnectionCoordinator.currentAutoRouteKey)
                    if (SelectedRouteStore(this@MainActivity).read().id == "auto") {
                        globe.setConnectionPhase(tunnelConnectionCoordinator.renderedPhase.name, isAuto = true, targetRoute = tunnelConnectionCoordinator.currentAutoRouteKey)
                    }
                }
                val sel = SelectedRouteStore(this@MainActivity).read()
                if ((prevKey != tunnelConnectionCoordinator.currentAutoRouteKey || prevTag != tunnelConnectionCoordinator.currentAutoOutboundTag) && sel.id == "auto" && sel.protocol == RouteProtocol.AUTO) {
                    tunnelConnectionCoordinator.updateRouteFlow(sel)
                    homeMetricsCoordinator.clearHomeMetricSamples()
                    homeMetricsCoordinator.updateQualityStrip()
                    if (tunnelConnectionCoordinator.renderedPhase == VpnPhase.CONNECTED) homeMetricsCoordinator.scheduleHomeMeasurements()
                }
                return
            }
            val phase = intent?.getStringExtra(ConnectVpnService.STATE_PHASE)?.let { runCatching { VpnPhase.valueOf(it) }.getOrNull() }
            if (ConnectVpnService.isRunning() || phase == VpnPhase.ERROR) { tunnelConnectionCoordinator.pendingRoute = null; pendingRoute = null }
            val statusText = intent?.getStringExtra(ConnectVpnService.EXTRA_STATUS)
            val errorText = intent?.getStringExtra(ConnectVpnService.EXTRA_ERROR)
            tunnelConnectionCoordinator.renderStatus(phase, statusText, errorText)
            if (phase != null) onboardingCoordinator.onVpnPhaseChanged(phase, errorText ?: statusText)
            if (phase == VpnPhase.CONNECTED || phase == VpnPhase.IDLE || phase == VpnPhase.ERROR) refreshNetworkLocation() else networkLocationCoordinator.updateNetworkLocationViews()
        }
    }

    private val routeProbeReceiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context?, intent: Intent?) {
            val event = intent ?: return
            if (event.getBooleanExtra(RouteProbeClient.EXTRA_COMPLETE, false)) RouteProbeClient.clear(this@MainActivity, event.getStringExtra(RouteProbeClient.EXTRA_REQUEST_ID).orEmpty())
            if (::primaryPages.isInitialized) primaryPages.onRouteProbeEvent(event)

        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        if (handleDebugL3apLaunch(intent)) return
        if (openIncomingSubscription(intent)) { finish(); return }
        if (getCachedSubscriptionContent() == null) { startActivity(Intent(this, SetupActivity::class.java)); finish(); return }
        val replayOnboarding = intent?.getBooleanExtra(EXTRA_START_ONBOARDING, false) == true
        if (replayOnboarding) intent.removeExtra(EXTRA_START_ONBOARDING)
        val runOnboarding = replayOnboarding || OnboardingPreferences.shouldRunOnLaunch(this)
        val skipSplash = runOnboarding || savedInstanceState != null || ConnectVpnService.isRunning() || AwgTunnelController.isRunning()
        StartupAnimationView.configureSystemSplash(this, skip = skipSplash); migrateRemovedSelectedRoute()
        initialPage = savedInstanceState?.getInt(STATE_SELECTED_TAB)
            ?: intent?.takeIf { it.hasExtra(EXTRA_START_TAB) }?.getIntExtra(EXTRA_START_TAB, 0)
            ?: getSharedPreferences(UI_STATE_PREFS, MODE_PRIVATE).getInt(STATE_SELECTED_TAB, 0)
        initialPage = if (runOnboarding) 0 else initialPage.coerceIn(0, 3)
        buildScreen()
        SubscriptionRefreshWorker.schedule(this)
        if (runOnboarding) {
            onboardingCoordinator.start(savedInstanceState, isReplay = replayOnboarding)
        } else {
            if (!skipSplash && Build.VERSION.SDK_INT < Build.VERSION_CODES.S) showStartupAnimation()
            window.decorView.post { networkLocationCoordinator.showNetworkLocationConsentIfNeeded() }
            requestNotificationPermissionIfNeeded()
        }
        SubscriptionRefreshState.addListener(globalSubscriptionRefreshListener)
    }

    override fun onStart() {
        super.onStart()
        getSharedPreferences("profile_settings", MODE_PRIVATE).registerOnSharedPreferenceChangeListener(warningListener)
        updateSubscriptionNotice()
        homeMetricsCoordinator.homeSpeedForeground = true; homeMetricsCoordinator.startTrafficAccounting()
        val filter = IntentFilter().apply { addAction(ConnectVpnService.ACTION_STATUS); addAction(ConnectVpnService.ACTION_ACTIVE_ROUTE) }
        ContextCompat.registerReceiver(this, statusReceiver, filter, ContextCompat.RECEIVER_NOT_EXPORTED)
        ContextCompat.registerReceiver(this, routeProbeReceiver, IntentFilter(RouteProbeClient.ACTION_RESULT), ContextCompat.RECEIVER_NOT_EXPORTED)
        tunnelConnectionCoordinator.currentAutoRouteKey = RouteGlobeView.autoRouteKey(
            getSharedPreferences(ConnectVpnService.STATE_PREFS, MODE_PRIVATE)
                .getString(ConnectVpnService.EXTRA_ACTIVE_ROUTE_KEY, null)
        )
        tunnelConnectionCoordinator.currentAutoOutboundTag = ConnectVpnService.activeAutoOutboundTag(this)
        if (::action.isInitialized) { tunnelConnectionCoordinator.renderStoredState(); rebuildRouteRow() }
        if (::globe.isInitialized) { globe.resumeTimers(); globe.onResume() }
        if (onboardingCoordinator.isActive) {
            if (::globeStage.isInitialized) DeyttUi.setStarfieldMotion(globeStage, active = false)
        } else {
            resumeHomeForegroundWork()
        }
        onboardingCoordinator.onStart()
    }

    internal fun resumeHomeForegroundWork() {
        refreshNetworkLocation(); refreshTelegramAccount(); refreshSubscriptionIfNeeded()
        if (::primaryPages.isInitialized) primaryPages.startForegroundUpdates()
        homeMetricsCoordinator.scheduleHomeMeasurements()
        homeMetricsCoordinator.updateMapTraffic()
        if (::pager.isInitialized) updatePrimaryPageMotion()
    }

    override fun onStop() {
        getSharedPreferences("profile_settings", MODE_PRIVATE).unregisterOnSharedPreferenceChangeListener(warningListener)
        if (::pager.isInitialized) {
            getSharedPreferences(UI_STATE_PREFS, MODE_PRIVATE).edit()
                .putInt(STATE_SELECTED_TAB, pager.currentItem)
                .apply()
        }
        if (::daytiMascot.isInitialized) daytiMascot.hide()
        onboardingCoordinator.onStop()
        if (::globe.isInitialized) { globe.onPause(); globe.pauseTimers() }
        homeMetricsCoordinator.homeSpeedForeground = false; homeMetricExplanationSheet.dismiss(); mapRoutePickerSheet.dismiss()
        homeMetricsCoordinator.stopTrafficAccounting(); homeMetricsCoordinator.setMapTrafficActive(false)
        homeMetricsCoordinator.cancelHomeRouteDownload(); tunnelConnectionCoordinator.homeConnectQueued = false
        tunnelConnectionCoordinator.homeConnectGeneration++; homeMetricsCoordinator.cancelSelectedRouteLatency()
        awgMeasurementCoordinator.cancelAwgMeasurement()
        runCatching { unregisterReceiver(statusReceiver) }; runCatching { unregisterReceiver(routeProbeReceiver) }
        if (::primaryPages.isInitialized) primaryPages.stopForegroundUpdates()
        if (RouteProbeClient.isRunning(this)) {
            runCatching { RouteProbeClient.cancel(this) }
            if (::action.isInitialized) { action.isEnabled = true; action.alpha = 1f }
        }
        homeMetricsCoordinator.stopSelectedRouteLatencyTick(); tunnelConnectionCoordinator.close()
        if (::globeStage.isInitialized) DeyttUi.setStarfieldMotion(globeStage, active = false)
        super.onStop()
    }

    override fun onSaveInstanceState(outState: Bundle) {
        if (::pager.isInitialized) outState.putInt(STATE_SELECTED_TAB, pager.currentItem)
        onboardingCoordinator.onSaveInstanceState(outState)
        super.onSaveInstanceState(outState)
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent); setIntent(intent)
        if (handleDebugL3apLaunch(intent)) return
        if (openIncomingSubscription(intent)) return
        if (intent.getBooleanExtra(EXTRA_START_ONBOARDING, false)) {
            startOnboardingReplay()
            return
        }
        intent.getIntExtra(EXTRA_START_TAB, -1).takeIf { it in 0..3 }?.let { selectTab(it) }
    }

    private var styleOverlay: InterfaceStyleOverlay? = null

    @Deprecated("Back navigation is delegated to the selected primary tab")
    override fun onBackPressed() {
        if (onboardingCoordinator.onBackPressed()) return
        val overlay = styleOverlay
        if (overlay != null) { overlay.dismiss(); return }
        if (::pager.isInitialized && pager.currentItem != 0) selectTab(0) else super.onBackPressed()
    }

    internal fun startOnboardingReplay() {
        if (isFinishing || isDestroyed) return
        OnboardingPreferences.resetForReplay(this)
        if (::pager.isInitialized) pager.setCurrentItem(0, false)
        onboardingCoordinator.start(savedInstanceState = null, isReplay = true)
    }

    internal fun showInterfaceStylePage() {
        if (isFinishing || isDestroyed || styleOverlay != null || !::globeStage.isInitialized || !::globe.isInitialized) return
        val data = InterfaceStyleOverlay.HomePreviewData(
            flag = if (::homeDestinationFlag.isInitialized) homeDestinationFlag.text.toString() else "",
            title = if (::homeDestinationTitle.isInitialized) homeDestinationTitle.text.toString() else "",
            subtitle = if (::routeTitleText.isInitialized) routeTitleText.text.toString() else "",
            phase = tunnelConnectionCoordinator.renderedPhase,
            actionText = if (::action.isInitialized) action.text.toString() else "",
            pingText = if (homeMetricsCoordinator.isQualityStripInitialized()) homeMetricsCoordinator.latencyText.text.toString() else "—",
            speedText = if (homeMetricsCoordinator.isQualityStripInitialized()) homeMetricsCoordinator.downloadText.text.toString() else "—",
            avatar = TelegramIdentityCache.avatar,
        )
        val overlay = InterfaceStyleOverlay(
            this,
            globe = globe,
            previewData = data,
            onApply = { style, dark ->
                if (style.supportsLightScheme) {
                    getSharedPreferences("profile_settings", MODE_PRIVATE).edit()
                        .putBoolean("material_dark", dark).apply()
                    DeyttUi.materialDark = dark
                }
                style.save(this)
                applyInterfaceChangeInPlace()
            },
            onRestoreGlobe = { restoreGlobeAfterStyleOverlay() },
            onDismiss = { styleOverlay = null },
        )
        styleOverlay = overlay
        globeStage.addView(overlay, FrameLayout.LayoutParams(-1, -1))
        if (with(DeyttUi) { motionAllowed() }) {
            overlay.alpha = 0f
            overlay.translationY = dp(28).toFloat()
            overlay.animate().alpha(1f).translationY(0f).setDuration(220L)
                .setInterpolator(android.view.animation.DecelerateInterpolator()).start()
        }
    }

    private fun restoreGlobeAfterStyleOverlay() {
        if (!::globe.isInitialized || !::globeBackdrop.isInitialized) return
        (globe.parent as? ViewGroup)?.removeView(globe)
        globeBackdrop.addView(globe, FrameLayout.LayoutParams(-1, -1))
        globe.applyPalette(DeyttUi.style == InterfaceStyle.MATERIAL, DeyttUi.materialDark)
        if (::pager.isInitialized) syncGlobeHost(pager.currentItem)
        updateHomeMapAnchor()
    }

    internal fun applyInterfaceChangeInPlace(languageChanged: Boolean = false) {
        if (isFinishing || isDestroyed) return
        styleOverlay?.let {
            (it.parent as? ViewGroup)?.removeView(it)
            styleOverlay = null
        }
        val currentTab = if (::pager.isInitialized) pager.currentItem else initialPage
        val snapshot = if (!onboardingCoordinator.isActive && (languageChanged || DeyttUi.style != InterfaceStyle.MATERIAL) &&
            ::globeStage.isInitialized && globeStage.width > 0 && globeStage.height > 0 &&
            with(DeyttUi) { motionAllowed() }
        ) {
            runCatching {
                android.graphics.Bitmap.createBitmap(
                    globeStage.width,
                    globeStage.height,
                    android.graphics.Bitmap.Config.ARGB_8888,
                ).also { globeStage.draw(android.graphics.Canvas(it)) }
            }.getOrNull()
        } else null
        if (::daytiMascot.isInitialized) daytiMascot.hide()
        if (::primaryPages.isInitialized) primaryPages.close()
        floatingBannerPresenter.close()
        val onboardingActive = onboardingCoordinator.isActive
        if (onboardingActive) {
            onboardingCoordinator.hostView?.let { (it.parent as? ViewGroup)?.removeView(it) }
            onboardingCoordinator.confettiView?.let { (it.parent as? ViewGroup)?.removeView(it) }
        }
        initialPage = currentTab
        if (languageChanged) globe.refreshLanguage()
        buildScreen(reuseGlobe = true)
        if (onboardingActive) {
            onboardingCoordinator.reattachAfterRebuild(globeStage)
        }
        tunnelConnectionCoordinator.renderStoredState()
        rebuildRouteRow()
        homeMetricsCoordinator.updateQualityStrip()
        if (::primaryPages.isInitialized) primaryPages.startForegroundUpdates()
        updateSubscriptionNotice()
        homeMetricsCoordinator.updateMapTraffic()
        if (snapshot != null) {
            val cover = android.widget.ImageView(this).apply {
                setImageBitmap(snapshot)
                scaleType = android.widget.ImageView.ScaleType.FIT_XY
                isClickable = false
                isFocusable = false
            }
            globeStage.addView(cover, FrameLayout.LayoutParams(-1, -1))
            cover.animate().alpha(0f).setDuration(180L)
                .setInterpolator(android.view.animation.DecelerateInterpolator())
                .withEndAction {
                    globeStage.removeView(cover)
                    snapshot.recycle()
                }.start()
        }
    }

    override fun onDestroy() {
        if (LocalStrategyProbe.running) {
            LocalStrategyProbe.cancel()
            startService(Intent(this, ConnectVpnService::class.java).setAction(ConnectVpnService.ACTION_STOP))
        }
        SubscriptionRefreshState.removeListener(globalSubscriptionRefreshListener)
        floatingBannerPresenter.close(); subscriptionRefreshCoordinator.close(); awgMeasurementCoordinator.cancelAwgMeasurement()
        networkLocationCoordinator.close(); telegramIdentityBridge.close(); homeMetricsCoordinator.close(); tunnelConnectionCoordinator.close()
        onboardingCoordinator.onDestroy()
        if (::primaryPages.isInitialized) primaryPages.close()
        if (::globe.isInitialized) globe.destroy()
        super.onDestroy()
    }

    @Deprecated("Android VPN permission API")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        super.onActivityResult(requestCode, resultCode, data)
        if (requestCode == ROUTE_PROBE_PERMISSION_REQUEST) {
            val continuation = awgMeasurementCoordinator.pendingRouteProbeAuthorization
            awgMeasurementCoordinator.pendingRouteProbeAuthorization = null
            if (resultCode == RESULT_OK) continuation?.invoke()
            return
        }
        if (requestCode == VPN_PERMISSION_REQUEST) {
            if (onboardingCoordinator.isActive) {
                onboardingCoordinator.onVpnPermissionResult(resultCode == RESULT_OK)
                pendingRoute = tunnelConnectionCoordinator.pendingRoute
                return
            }
            if (resultCode == RESULT_OK && tunnelConnectionCoordinator.pendingRoute != null) tunnelConnectionCoordinator.startSelectedTunnel() else tunnelConnectionCoordinator.pendingRoute = null
            pendingRoute = tunnelConnectionCoordinator.pendingRoute
        }
    }

    private fun handleDebugL3apLaunch(intent: Intent?): Boolean {
        if (!BuildConfig.DEBUG) return false
        val json = intent?.getStringExtra("debug_l3ap_profile_json")?.takeIf { it.isNotBlank() } ?: return false
        intent.removeExtra("debug_l3ap_profile_json")
        space.deytt.connect.storage.L3apProfileStore.save(this, json)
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
        tunnelConnectionCoordinator.requestSelectedTunnel(SelectedRouteStore(this).read())
        return true
    }

    private fun buildScreen(reuseGlobe: Boolean = false) {
        WindowCompat.setDecorFitsSystemWindows(window, false)
        window.setBackgroundDrawable(android.graphics.drawable.ColorDrawable(DeyttUi.BG))
        window.statusBarColor = Color.TRANSPARENT; window.navigationBarColor = Color.TRANSPARENT
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) { window.isStatusBarContrastEnforced = false; window.isNavigationBarContrastEnforced = false }
        WindowCompat.getInsetsController(window, window.decorView).apply { isAppearanceLightStatusBars = DeyttUi.materialLight; isAppearanceLightNavigationBars = isAppearanceLightStatusBars }

        if (reuseGlobe && ::globe.isInitialized) {
            (globe.parent as? ViewGroup)?.removeView(globe)
            globe.applyPalette(DeyttUi.style == InterfaceStyle.MATERIAL, DeyttUi.materialDark)
            globe.setConnected(ConnectVpnService.isRunning() || AwgTunnelController.isRunning())
            globe.setAvailableLocations(availableMapLocations().map { it.key }.toSet())
            globe.setUserLocation(if (isNetworkLocationEnabled()) networkLocationCoordinator.mapOrigin else null)
        } else {
            globe = RouteGlobeView(this).apply {
                setOverviewMode(true); setConnected(ConnectVpnService.isRunning() || AwgTunnelController.isRunning())
                onMapNodeTapped = { mapRoutePickerSheet.show(it) }; onTrafficTapped = { homeMetricExplanationSheet.showTrafficExplanation(it) }
                val sel = SelectedRouteStore(this@MainActivity).read(); val auto = sel.id == "auto"
                focus(sel.id, animate = false)
                setRouteHops(RouteGlobeView.routeHopsFor(SubscriptionStore(this@MainActivity).readCurrent(), sel.id))
                setAvailableLocations(availableMapLocations().map { it.key }.toSet())
                setUserLocation(networkLocationCoordinator.mapOrigin)
                setConnectionPhase(VpnStateStore(this@MainActivity).read().phase.name, auto, if (auto) tunnelConnectionCoordinator.currentAutoRouteKey else sel.id)
            }
        }
        tunnelConnectionCoordinator.globe = globe
        globeBackdrop = FrameLayout(this).apply { tag = "globe-underlay"; clipChildren = false; clipToPadding = false; addView(globe, FrameLayout.LayoutParams(-1, -1)) }
        primaryPages = PrimaryPages(this) { if (::pageAdapter.isInitialized) pageAdapter.flushDeferredRouteRefresh() }
        tunnelConnectionCoordinator.primaryPages = primaryPages

        val classic = DeyttUi.style == InterfaceStyle.CLASSIC
        val material = DeyttUi.style == InterfaceStyle.MATERIAL
        val dockSide = dp(16)
        val dockBottomGap = dp(8)
        val barHeight = dp(if (material) 68 else LiquidGlassDock.HEIGHT_DP)
        val dockHeight = barHeight + dockBottomGap
        var currentBottomInset = 0
        val pageBaseBottomPadding = java.util.WeakHashMap<View, Int>()
        fun applyPageBottomClearance(page: View) {
            val scroll = (page as? android.widget.ScrollView) ?: page.findViewWithTag<android.widget.ScrollView>("home-scroll")
            val content = scroll?.getChildAt(0) ?: page
            scroll?.clipToPadding = false
            val base = pageBaseBottomPadding.getOrPut(content) { content.paddingBottom }
            val target = base + dockHeight + currentBottomInset
            if (content.paddingBottom != target) {
                content.setPadding(content.paddingLeft, content.paddingTop, content.paddingRight, target)
            }
        }
        pageAdapter = TopLevelViewPagerAdapter(shouldDeferRouteRefresh = { ::primaryPages.isInitialized && primaryPages.hasActiveRouteDiagnostics() }) { pos ->
            val page = if (pos == 0) buildHomePage() else primaryPages.create(pos)
            applyPageBottomClearance(page)
            page
        }
        pager = ViewPager2(this).apply {
            orientation = ViewPager2.ORIENTATION_HORIZONTAL; offscreenPageLimit = 3; isUserInputEnabled = true; adapter = pageAdapter
            setPageTransformer { page, position ->
                val depth = if (pageMotionEnabled) PageMotion.depth(position) else 0f
                page.alpha = 1f - depth * .55f
                page.translationY = page.height * .042f * depth
                page.translationX = -page.width * .08f * position * depth
                val scale = 1f - depth * .10f
                page.scaleX = scale
                page.scaleY = scale
            }
        }
        val bar = if (classic) LiquidGlassDock(this, initialPage, { globeStage }, ::selectTab)
            .also { navigationBar = it }
        else StyledNavigation(this, initialPage, ::selectTab).also { navigationBar = null }
        val dock = FrameLayout(this).apply {
            setPadding(dockSide, 0, dockSide, dockBottomGap)
            addView(bar, FrameLayout.LayoutParams(if (classic) dp(256) else minOf(dp(300), resources.displayMetrics.widthPixels - 2 * dockSide), barHeight, Gravity.CENTER_HORIZONTAL or Gravity.BOTTOM))
        }
        val accountHeader = brandHeader().apply { tag = "shell-header"; setPadding(dp(20), dp(6), dp(20), dp(6)) }
        telegramIdentityBridge.bindViews(accountHeader.findViewWithTag("telegram-account-name"), accountHeader.findViewWithTag("telegram-avatar-fallback"), accountHeader.findViewWithTag("telegram-avatar-image"))
        accountHeader.setOnClickListener { selectTab(2) }
        TelegramIdentityCache.bind(TelegramSessionStore.read(this))
        updateTelegramIdentity(TelegramIdentityCache.username, TelegramIdentityCache.avatar)
        statusInset = View(this)
        pager.addOnLayoutChangeListener { _, _, top, _, bottom, _, oldTop, _, oldBottom ->
            if (bottom - top > 0 && bottom - top != oldBottom - oldTop) { updateHomeMapAnchor(); updatePrimaryPageMotion() }
        }
        val contentStage = FrameLayout(this@MainActivity).apply {
            clipChildren = false
            clipToPadding = false
            addView(pager, FrameLayout.LayoutParams(-1, -1))
            addView(dock, FrameLayout.LayoutParams(-1, dockHeight, Gravity.BOTTOM))
        }
        shellRoot = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL; tag = "shell-starfield"; clipChildren = false; clipToPadding = false
            addView(statusInset, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0))
            addView(accountHeader, LinearLayout.LayoutParams(-1, dp(64))); addView(primaryPages.createUpdateBanner())
            addView(contentStage, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f))
        }
        ViewCompat.setOnApplyWindowInsetsListener(shellRoot) { _, insets ->
            val status = insets.getInsets(WindowInsetsCompat.Type.statusBars() or WindowInsetsCompat.Type.displayCutout()).top
            val bottom = insets.getInsets(WindowInsetsCompat.Type.navigationBars() or WindowInsetsCompat.Type.displayCutout()).bottom
            val statusParams = statusInset.layoutParams as LinearLayout.LayoutParams
            if (statusParams.height != status) { statusParams.height = status; statusInset.layoutParams = statusParams }
            val targetDockHeight = dockHeight + bottom
            val dockParams = dock.layoutParams as FrameLayout.LayoutParams
            if (dockParams.height != targetDockHeight) { dock.setPadding(dockSide, 0, dockSide, dockBottomGap + bottom); dockParams.height = targetDockHeight; dock.layoutParams = dockParams }
            if (currentBottomInset != bottom) {
                currentBottomInset = bottom
                pageAdapter.cachedPages().forEach { (_, page) -> applyPageBottomClearance(page) }
            }
            insets
        }
        var lastHapticPage = initialPage
        pager.registerOnPageChangeCallback(object : ViewPager2.OnPageChangeCallback() {
            private val refreshHome = Runnable {
                if (pager.currentItem == 0 && homeMetricsCoordinator.homeSpeedForeground &&
                    pager.scrollState == ViewPager2.SCROLL_STATE_IDLE
                ) {
                    homeMetricsCoordinator.updateQualityStrip()
                    homeMetricsCoordinator.scheduleHomeMeasurements()
                    homeMetricsCoordinator.updateMapTraffic()
                }
            }

            private fun scheduleHomeRefresh() {
                if (pager.currentItem != 0) return
                pager.removeCallbacks(refreshHome)
                pager.post(refreshHome)
            }

            private fun updateDock(position: Int, offset: Float) {
                navigationBar?.setPageOffset(position, offset)
                (bar as? StyledNavigation)?.setPageOffset(position, offset)
            }

            private fun confirmSelection() {
                updateDock(pager.currentItem, 0f)
                if (pager.currentItem != lastHapticPage) {
                    pager.performHapticFeedback(HapticFeedbackConstants.CLOCK_TICK)
                    lastHapticPage = pager.currentItem
                }
            }
            override fun onPageScrolled(pos: Int, off: Float, px: Int) {
                // Gesture feedback tracks the pager even when autonomous animations are disabled.
                updateDock(pos, off)
                val progress = if (pager.scrollState == ViewPager2.SCROLL_STATE_IDLE) {
                    if (pager.currentItem == 0) 0f else 1f
                } else {
                    (pos + off).coerceIn(0f, 1f)
                }
                setGlobeProgress(progress)
            }
            override fun onPageSelected(pos: Int) {
                navigationBar?.onPagerSelected(pos)
                (bar as? StyledNavigation)?.onPagerSelected(pos)
                if (pos == 0) routeWave?.showPhase(tunnelConnectionCoordinator.renderedPhase)
                homeMetricsCoordinator.homeSpeedOnHome = pos == 0
                if (pos == 1) primaryPages.ensureMeasurementModeChosen()
                if (pos != 0) {
                    homeMetricsCoordinator.cancelHomeRouteDownload()
                    homeMetricsCoordinator.cancelSelectedRouteLatency()
                    homeMetricsCoordinator.setMapTrafficActive(false)
                }
                if (pager.scrollState == ViewPager2.SCROLL_STATE_IDLE) {
                    confirmSelection()
                    syncGlobeHost(pos)
                    scheduleHomeRefresh()
                }
            }
            override fun onPageScrollStateChanged(state: Int) {
                if (state == ViewPager2.SCROLL_STATE_DRAGGING) navigationBar?.beginPagerGesture()
                if (state == ViewPager2.SCROLL_STATE_IDLE) navigationBar?.endPagerGesture()
                if (state == ViewPager2.SCROLL_STATE_DRAGGING || state == ViewPager2.SCROLL_STATE_SETTLING) {
                    if (::globeStage.isInitialized) DeyttUi.setStarfieldMotion(globeStage, active = false)
                }
                else if (state == ViewPager2.SCROLL_STATE_IDLE) {
                    confirmSelection(); syncGlobeHost(pager.currentItem); updateHomeMapAnchor(); if (::globeStage.isInitialized) updatePrimaryPageMotion()
                    scheduleHomeRefresh()
                }
            }
        })
        daytiMascot = DaytiMascotView(this)
        daytiMascot.setDock(dock)
        tunnelConnectionCoordinator.onPhaseChanged = { phase, detail ->
            onboardingCoordinator.onVpnPhaseChanged(phase, detail)
            routeWave?.showPhase(phase)
            val en = AppLanguage.current(this) == AppLanguage.EN
            val (label, tone) = when (phase) {
                VpnPhase.CONNECTED -> (if (en) "connected" else "подключено") to "good"
                VpnPhase.ERROR -> (if (en) "connection error" else "ошибка подключения") to "error"
                VpnPhase.STARTING, VpnPhase.CHECKING -> (if (en) "connecting" else "подключаюсь") to "pending"
                VpnPhase.STOPPING -> (if (en) "disconnecting" else "отключаюсь") to "idle"
                VpnPhase.IDLE -> (if (en) "disconnected" else "отключено") to "idle"
            }
            val destination = tunnelConnectionCoordinator.selectedExitLabel(SelectedRouteStore(this).read())
            if (phase != VpnPhase.IDLE) daytiMascot.onTunnelStatusChanged(label, tone, destination)
        }
        globeStage = FrameLayout(this).apply {
            tag = "globe-stage"; background = DeyttUi.starfieldBackground(this@MainActivity)
            addView(globeBackdrop, FrameLayout.LayoutParams(-1, -1)); addView(shellRoot, FrameLayout.LayoutParams(-1, -1))
            addOnLayoutChangeListener { _, _, _, _, _, _, _, _, _ -> updateHomeMapAnchor() }
        }
        setContentView(globeStage); ViewCompat.requestApplyInsets(shellRoot); pager.setCurrentItem(initialPage, false)
        shellRoot.post { syncGlobeHost(pager.currentItem); updatePrimaryPageMotion() }
    }

    data class RouteMapLocation(val key: String) { override fun toString(): String = key }

    companion object {
        const val EXTRA_START_TAB = "space.deytt.connect.extra.START_TAB"
        const val EXTRA_START_ONBOARDING = "space.deytt.connect.extra.START_ONBOARDING"
        private const val UI_STATE_PREFS = "ui_state"
        private const val STATE_SELECTED_TAB = "selected_primary_tab"
        private const val VPN_PERMISSION_REQUEST = 701
        private const val NOTIFICATION_REQUEST = 702
        private const val ROUTE_PROBE_PERMISSION_REQUEST = 703
    }

    internal fun openIncomingSubscription(incoming: Intent?): Boolean {
        val url = SubscriptionImportLink.parse(incoming?.action, incoming?.dataString) ?: return false
        startActivity(Intent(this, SetupActivity::class.java).putExtra(SetupActivity.EXTRA_SUBSCRIPTION_URL, url))
        return true
    }

    internal fun buildHomePage(): View {
        val root = screen(withBackdrop = true)
        val material = DeyttUi.style == InterfaceStyle.MATERIAL
        val mapSlot = FrameLayout(this).apply {
            tag = "home-map-gesture"; clipChildren = false; clipToPadding = false; minimumHeight = dp(128)
            addOnLayoutChangeListener { _, _, _, _, _, _, _, _, _ -> updateHomeMapAnchor() }
            var rotating = false
            val slotLoc = IntArray(2)
            val globeLoc = IntArray(2)
            setOnTouchListener { view, event ->
                val action = event.actionMasked
                if (action == MotionEvent.ACTION_DOWN) rotating = globe.containsTouch(event.x, event.y, view)
                if (!rotating) return@setOnTouchListener true

                // Release a single drag to the pager once it exits the disk. Keep pinches together.
                val exited = action == MotionEvent.ACTION_MOVE && event.pointerCount == 1 &&
                    !globe.containsTouch(event.x, event.y, view)
                val forwarded = MotionEvent.obtain(event)
                try {
                    if (exited) forwarded.action = MotionEvent.ACTION_CANCEL
                    view.getLocationOnScreen(slotLoc)
                    globe.getLocationOnScreen(globeLoc)
                    forwarded.offsetLocation((slotLoc[0] - globeLoc[0]).toFloat(), (slotLoc[1] - globeLoc[1]).toFloat())
                    globe.dispatchTouchEvent(forwarded)
                    RouteGlobeView.parentInterceptPolicy(forwarded.actionMasked, rotating)?.let {
                        rotating = it
                        view.parent?.requestDisallowInterceptTouchEvent(it)
                    }
                } finally {
                    forwarded.recycle()
                }
                true
            }
        }
        homeMapSlot = mapSlot; root.addView(mapSlot, LinearLayout.LayoutParams(-1, 0, 1f))
        val routeHeading = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL or Gravity.START; minimumHeight = dp(62); foreground = ripple(DeyttUi.PANEL_RADIUS); isClickable = true; isFocusable = true
            setOnClickListener { selectTab(1) }; pressFeedback(this)
        }
        val destinationBadge = FrameLayout(this).apply {
            background = if (material) PetalBadge() else rounded(DeyttUi.ROW_FILL, 14f)
            importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO
        }
        homeDestinationFlag = text("", 22f).apply {
            gravity = Gravity.CENTER
            visibility = View.GONE
            importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO
        }
        homeDestinationIcon = ImageView(this).apply {
            setImageResource(if (material) R.drawable.ms_public else R.drawable.ic_route)
            imageTintList = android.content.res.ColorStateList.valueOf(DeyttUi.TEXT)
            importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO
        }
        destinationBadge.addView(homeDestinationFlag, FrameLayout.LayoutParams(-1, -1, Gravity.CENTER))
        destinationBadge.addView(homeDestinationIcon, FrameLayout.LayoutParams(dp(22), dp(22), Gravity.CENTER))
        routeHeading.addView(destinationBadge, LinearLayout.LayoutParams(dp(48), dp(48)).apply { marginEnd = dp(12) })
        routeHeading.addView(LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL; gravity = Gravity.START
            homeDestinationTitle = displayText("", 23f).apply { maxLines = 2; ellipsize = android.text.TextUtils.TruncateAt.END }
            addView(homeDestinationTitle); routeTitleText = mono("", 11f, DeyttUi.MUTED).apply { setPadding(0, dp(4), 0, 0) }; addView(routeTitleText)
        }, LinearLayout.LayoutParams(0, -2, 1f))
        if (DeyttUi.style != InterfaceStyle.CLASSIC) {
            routeHeading.setPadding(dp(12), dp(10), dp(14), dp(10))
            routeHeading.background = rounded(DeyttUi.ROW_FILL, if (material) 32f else DeyttUi.PANEL_RADIUS)
            if (material) routeHeading.addView(RouteWave(this).also { routeWave = it; it.showPhase(tunnelConnectionCoordinator.renderedPhase) }, LinearLayout.LayoutParams(dp(54), dp(32)).apply { marginEnd = dp(12) })
            routeHeading.addView(text("›", 26f, DeyttUi.ACTIVE))
            if (material) {
                destinationBadge.isDuplicateParentStateEnabled = true
                destinationBadge.stateListAnimator = android.animation.StateListAnimator().apply {
                    fun turn(angle: Float) = android.animation.ObjectAnimator.ofFloat(destinationBadge, View.ROTATION, angle).apply {
                        duration = if (angle == 0f) 380L else 120L
                        interpolator = DeyttUi.appleSpring
                    }
                    addState(intArrayOf(android.R.attr.state_pressed), turn(-18f))
                    addState(intArrayOf(), turn(0f))
                }.takeIf { DeyttUi.run { motionAllowed() } }
            }
        }
        root.addView(routeHeading); root.addView(spacer(12, this))
        action = if (DeyttUi.style == InterfaceStyle.MATERIAL) {
            ExpressiveConnectButton(this).apply {
                text = uiCopy("Подключить")
                isAllCaps = false
                insetTop = 0
                insetBottom = 0
                setIconResource(R.drawable.ms_power_settings_new)
                iconGravity = com.google.android.material.button.MaterialButton.ICON_GRAVITY_TEXT_START
            }
        } else button("Подключить")
        action.apply {
            tag = "connection-action"; maxLines = 1; ellipsize = android.text.TextUtils.TruncateAt.END; textSize = 15f; setPadding(dp(14), dp(4), dp(14), dp(4))
            accessibilityLiveRegion = View.ACCESSIBILITY_LIVE_REGION_POLITE
            if (DeyttUi.style != InterfaceStyle.MATERIAL) background = connectionSurface(VpnPhase.IDLE)
            setOnClickListener { tunnelConnectionCoordinator.toggleTunnel() }
        }
        tunnelConnectionCoordinator.actionButton = action
        val metrics = homeMetricsCoordinator.buildQualityStrip()
        val controls = if (material) LinearLayout(this).also {
            it.clipChildren = false
            it.clipToPadding = false
            root.addView(it, LinearLayout.LayoutParams(-1, dp(68)))
        } else root
        controls.addView(action, if (material) LinearLayout.LayoutParams(0, -1, 1f)
            else LinearLayout.LayoutParams(-1, dp(56)))
        root.addView(spacer(12, this))
        root.addView(metrics)
        val refreshBtn = button("Обновить замер", secondary = true).apply {
            background = null
            setTextColor(DeyttUi.MUTED)
            textSize = 13f
            tag = "home-refresh"
            getDrawable(R.drawable.ic_sync)?.mutate()?.let { icon ->
                icon.setBounds(0, 0, dp(16), dp(16))
                icon.setTint(DeyttUi.MUTED)
                setCompoundDrawablesRelative(icon, null, null, null)
                compoundDrawablePadding = dp(7)
            }
            setOnClickListener {
                if (homeMetricsCoordinator.refreshHomeMeasurements(force = true) && ::daytiMascot.isInitialized) {
                    daytiMascot.onMeasureStarted(this)
                }
            }
        }
        if (::daytiMascot.isInitialized) {
            daytiMascot.registerPlatform("action", action)
            daytiMascot.registerPlatform("measure", refreshBtn)
        }
        val refreshLabel = refreshBtn.text
        if (material) {
            refreshBtn.text = ""
            refreshBtn.setPadding(0, 0, 0, 0)
            refreshBtn.compoundDrawablePadding = 0
            refreshBtn.setCompoundDrawablesRelative(null, null, null, null)
            refreshBtn.background = rounded(if (DeyttUi.materialDark) 0xFF64365C.toInt() else 0xFFF9CFF3.toInt(), 23f)
            refreshBtn.foreground = android.graphics.drawable.LayerDrawable(arrayOf(
                getDrawable(R.drawable.ic_sync)!!.mutate().apply { setTint(if (DeyttUi.materialDark) 0xFFFFD6F6.toInt() else 0xFF62265C.toInt()) },
                ripple(23f)
            )).apply { setLayerInset(0, dp(21), dp(21), dp(21), dp(21)) }
            controls.addView(refreshBtn, LinearLayout.LayoutParams(dp(68), -1).apply { marginStart = dp(8) })
        }
        val en = AppLanguage.current(this) == AppLanguage.EN
        homeMetricsCoordinator.onQualityStripUpdated = {
            val label = when {
                homeMetricsCoordinator.selectedRouteLatencyInFlight -> if (en) "measuring ping…" else "измеряем пинг…"
                homeMetricsCoordinator.homeSpeedInFlight -> if (en) "measuring speed…" else "измеряем скорость…"
                else -> refreshLabel
            }
            if (material) refreshBtn.contentDescription = label
            else if (refreshBtn.text != label) refreshBtn.text = label
            val idle = !homeMetricsCoordinator.homeSpeedInFlight && !homeMetricsCoordinator.selectedRouteLatencyInFlight
            refreshBtn.isEnabled = idle && tunnelConnectionCoordinator.renderedPhase == VpnPhase.CONNECTED
            if (material) {
                refreshBtn.alpha = if (idle && !refreshBtn.isEnabled) .55f else 1f
                if (!idle && refreshBtn.rotation == 0f && DeyttUi.run { this@MainActivity.motionAllowed() }) {
                    refreshBtn.animate().rotationBy(360f).setDuration(680).withEndAction { refreshBtn.rotation = 0f }.start()
                }
            }
            if (idle && ::daytiMascot.isInitialized) {
                daytiMascot.onMeasureCompleted(
                    homeMetricsCoordinator.downloadText.text?.toString(),
                    homeMetricsCoordinator.latencyText.text?.toString()
                )
            }
        }
        if (!material) root.addView(refreshBtn, LinearLayout.LayoutParams(-2, dp(DeyttUi.CONTROL_HEIGHT)).apply {
            gravity = Gravity.CENTER_HORIZONTAL
            topMargin = dp(8)
        })
        tunnelConnectionCoordinator.updateRouteFlow(SelectedRouteStore(this).read()); networkLocationCoordinator.updateNetworkLocationViews()
        root.addView(spacer(12, this))
        subscriptionNotice = note("", DeyttUi.AMBER).apply {
            setPadding(dp(12), dp(7), dp(12), dp(7))
            root.addView(this)
        }
        updateSubscriptionNotice()
        rebuildRouteRow(); tunnelConnectionCoordinator.renderStoredState()
        root.post { if (::pager.isInitialized) syncGlobeHost(pager.currentItem) }
        val scroll = ScrollView(this).apply {
            tag = "home-scroll"
            isFillViewport = true
            clipToPadding = false
            isVerticalScrollBarEnabled = false
            overScrollMode = View.OVER_SCROLL_IF_CONTENT_SCROLLS
            addView(root, FrameLayout.LayoutParams(-1, -1))
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.M) {
                setOnScrollChangeListener { _, _, _, _, _ ->
                    updateHomeMapAnchor()
                    if (::daytiMascot.isInitialized) daytiMascot.updatePlatformBounds()
                }
            }
        }
        val homeContainer = FrameLayout(this).apply {
            clipChildren = false
            clipToPadding = false
            addView(scroll, FrameLayout.LayoutParams(-1, -1))
            if (::daytiMascot.isInitialized) {
                (daytiMascot.parent as? android.view.ViewGroup)?.removeView(daytiMascot)
                addView(daytiMascot, FrameLayout.LayoutParams(-2, -2))
                addOnLayoutChangeListener { _, _, _, _, _, _, _, _, _ -> daytiMascot.updatePlatformBounds() }
            }
        }
        return homeContainer
    }

    internal fun updateHomeMapAnchor() {
        if (onboardingCoordinator.ownsGlobe) return
        val slot = homeMapSlot ?: return
        if (!::globe.isInitialized || !::pager.isInitialized || pager.currentItem != 0 || pager.scrollState != ViewPager2.SCROLL_STATE_IDLE || slot.width <= 0 || slot.height <= 0) return
        val sLoc = IntArray(2).also(slot::getLocationOnScreen); val gLoc = IntArray(2).also(globe::getLocationOnScreen)
        globe.setViewportAnchor(sLoc[0] - gLoc[0], sLoc[1] - gLoc[1], slot.width, slot.height)
    }

    internal fun setGlobeProgress(progress: Float) {
        if (onboardingCoordinator.ownsGlobe) return
        val depth = if (pageMotionEnabled) PageMotion.depth(progress) else if (progress >= .5f) 1f else 0f
        globeBackdrop.translationX = if (pageMotionEnabled) -globeBackdrop.width * .22f * depth else 0f
        val globeScale = if (pageMotionEnabled) 1f - .08f * depth else 1f
        globeBackdrop.scaleX = globeScale
        globeBackdrop.scaleY = globeScale
        globe.setBackdropProgress(depth)
    }

    internal fun syncGlobeHost(page: Int) {
        if (onboardingCoordinator.ownsGlobe) return
        if (!::globe.isInitialized || !::globeBackdrop.isInitialized) return
        if (page == 0) homeMapSlot?.post { updateHomeMapAnchor() }
        globe.setBackdropStage(page != 0)
        if (!::pager.isInitialized || pager.scrollState == ViewPager2.SCROLL_STATE_IDLE) setGlobeProgress(if (page == 0) 0f else 1f)
        globe.importantForAccessibility = if (page == 0) View.IMPORTANT_FOR_ACCESSIBILITY_AUTO else View.IMPORTANT_FOR_ACCESSIBILITY_NO_HIDE_DESCENDANTS
        if (::daytiMascot.isInitialized) {
            if (!onboardingCoordinator.isActive && page == 0 && homeMetricsCoordinator.homeSpeedForeground && isDaytiEnabled()) daytiMascot.show() else daytiMascot.hide()
        }
    }

    internal fun showStartupAnimation() {
        val startup = StartupAnimationView(this, isReducedMotionEnabled()); globeStage.addView(startup, FrameLayout.LayoutParams(-1, -1)); startup.start()
    }

    internal fun updatePrimaryPageMotion() {
        if (!::pageAdapter.isInitialized) return
        val motion = with(DeyttUi) { motionAllowed() }
        val reduced = !motion
        if (pageMotionEnabled != motion) {
            pageMotionEnabled = motion
            pager.requestTransform()
            primaryPages.updateRouteMotion()
            setGlobeProgress(if (pager.currentItem == 0) 0f else 1f)
        }
        if (::globe.isInitialized) globe.setReducedMotion(reduced)
        if (::daytiMascot.isInitialized) {
            daytiMascot.setMotionEnabled(!reduced)
            if (!onboardingCoordinator.isActive && homeMetricsCoordinator.homeSpeedForeground && pager.currentItem == 0 && isDaytiEnabled()) daytiMascot.show() else daytiMascot.hide()
        }
        if (::globeStage.isInitialized) DeyttUi.setStarfieldMotion(
            globeStage,
            active = homeMetricsCoordinator.homeSpeedForeground && !isFinishing && !homeMetricExplanationSheet.isTrafficExplanationShowing(),
            reducedMotion = reduced,
            profileVisible = pager.currentItem == 2 && pager.scrollState == ViewPager2.SCROLL_STATE_IDLE,
        )
    }

    internal fun setSelectedDestination(label: String) {
        val hasFlag = label.isNotEmpty() && label.codePointAt(0) in 0x1F1E6..0x1F1FF
        val flag = if (hasFlag) label.substringBefore(' ') else ""; val title = if (hasFlag) label.substringAfter(' ') else label
        if (::homeDestinationTitle.isInitialized) {
            val nextTitle = title.lowercase(java.util.Locale.ROOT)
            val changed = homeDestinationTitle.text?.toString() != nextTitle
            val badgeChanged = (homeDestinationFlag.visibility == View.VISIBLE) != hasFlag ||
                (hasFlag && homeDestinationFlag.text.toString() != flag)
            if (hasFlag) {
                homeDestinationFlag.text = flag
                homeDestinationFlag.visibility = View.VISIBLE
                if (::homeDestinationIcon.isInitialized) homeDestinationIcon.visibility = View.GONE
            } else {
                homeDestinationFlag.visibility = View.GONE
                if (::homeDestinationIcon.isInitialized) homeDestinationIcon.visibility = View.VISIBLE
            }
            if (badgeChanged && DeyttUi.style == InterfaceStyle.MATERIAL) {
                animateBadge(if (hasFlag) homeDestinationFlag else homeDestinationIcon)
            }
            homeDestinationTitle.text = nextTitle
            homeDestinationTitle.contentDescription = uiCopy("Выбранный выход: $title")
            if (changed && with(DeyttUi) { motionAllowed() }) {
                homeDestinationTitle.animate().cancel()
                homeDestinationTitle.alpha = 0.35f
                homeDestinationTitle.translationY = dp(6).toFloat()
                homeDestinationTitle.animate()
                    .alpha(1f)
                    .translationY(0f)
                    .setDuration(220L)
                    .setInterpolator(DeyttUi.appleEase)
                    .start()
            }
        }
    }

    internal fun isHomeApplicationRoutedByTunnel(config: String): Boolean =
        UserSplitTunnelStore(this).let { RouteProxyProbe.isApplicationRoutedByTunnel(config, packageName, customPackages = it.readPackages(), splitMode = it.readMode()) }

    internal fun migrateRemovedSelectedRoute(): Boolean {
        if (ConnectVpnService.isRunning() || AwgTunnelController.isRunning() || tunnelConnectionCoordinator.isSystemTunnelActive()) return false
        val store = SelectedRouteStore(this); val selected = store.read()
        if (selected.id != "openflux:DE" && selected.engine != TunnelEngine.OPENFLUX) return false
        val config = SubscriptionStore(this).readCurrent() ?: return false
        val automatic = RouteCatalog.from(config, AwgProfileStore(this).profiles()).firstOrNull { it.protocol == RouteProtocol.AUTO } ?: return false
        store.save(automatic); return true
    }

    internal fun requestNotificationPermissionIfNeeded() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS), NOTIFICATION_REQUEST)
    }

    internal fun selectRoute(route: DeyttRoute, navigateHome: Boolean = true): Unit = tunnelConnectionCoordinator.selectRoute(route, navigateHome)

    internal fun selectTab(index: Int): Unit {
        if (!::pager.isInitialized || index !in 0..3) return
        pager.setCurrentItem(index, pageMotionEnabled)
    }

    internal fun openSetup(): Unit = startActivity(Intent(this, SetupActivity::class.java))

    internal fun rebuildRouteRow(): Unit {
        cachedSelectedRoute = null; val selected = getCachedSelectedRoute()
        if (::globe.isInitialized) {
            globe.focus(selected.id, animate = false)
            globe.setRouteHops(RouteGlobeView.routeHopsFor(cachedSubscriptionContent ?: SubscriptionStore(this).readCurrent(), selected.id))
        }
        tunnelConnectionCoordinator.updateRouteFlow(selected); homeMetricsCoordinator.updateQualityStrip()
    }

    internal fun refreshNetworkLocation(force: Boolean = false): Unit = networkLocationCoordinator.refreshNetworkLocation(force)

    internal fun isDaytiEnabled(): Boolean =
        getSharedPreferences("profile_settings", MODE_PRIVATE).getBoolean("dayti_enabled", true)

    internal fun setDaytiEnabled(enabled: Boolean) {
        getSharedPreferences("profile_settings", MODE_PRIVATE).edit().putBoolean("dayti_enabled", enabled).apply()
        if (::daytiMascot.isInitialized) {
            if (enabled && homeMetricsCoordinator.homeSpeedForeground && (!::pager.isInitialized || pager.currentItem == 0)) daytiMascot.show() else daytiMascot.hide()
        }
    }

    internal fun showFloatingBanner(title: String, subtitle: String? = null, isSuccess: Boolean = true): Unit =
        floatingBannerPresenter.showFloatingBanner(title, subtitle, isSuccess)

    internal fun refreshSubscriptionManually(onComplete: ((Boolean, String) -> Unit)? = null): Unit =
        subscriptionRefreshCoordinator.refreshSubscriptionManually(onComplete)

    private fun updateSubscriptionNotice() {
        val view = subscriptionNotice ?: return
        val stored = getSharedPreferences("profile_settings", MODE_PRIVATE).getString("subscription_warning", null)
        val warning = SubscriptionClient.activeSubscriptionWarning(stored)
        view.text = warning?.lineSequence()?.joinToString("\n") { uiCopy(it) }
        view.visibility = if (warning == null) View.GONE else View.VISIBLE
    }

    internal fun refreshSubscriptionIfNeeded(): Unit = subscriptionRefreshCoordinator.refreshSubscriptionIfNeeded()

    internal fun requestAwgMeasurement(route: DeyttRoute, onComplete: (Boolean) -> Unit = {}, measure: ((Boolean) -> Unit) -> Unit): Unit =
        awgMeasurementCoordinator.requestAwgMeasurement(route, onComplete, measure)

    internal fun requestAwgMeasurements(routes: List<DeyttRoute>, onComplete: (Boolean) -> Unit, onRouteFailure: (DeyttRoute) -> Unit, onRouteStarting: (DeyttRoute) -> Unit = {}, measure: (DeyttRoute, (Boolean) -> Unit) -> Unit): Unit =
        awgMeasurementCoordinator.requestAwgMeasurements(routes, onComplete, onRouteFailure, onRouteStarting, measure)

    internal fun cancelAwgMeasurement(): Unit = awgMeasurementCoordinator.cancelAwgMeasurement()

    internal fun requestRouteProbePermission(localBypass: Boolean = false, afterGrant: () -> Unit): Boolean = awgMeasurementCoordinator.requestRouteProbePermission(localBypass, afterGrant)

    internal fun updateTelegramIdentity(username: String?, avatar: Bitmap?): Unit = telegramIdentityBridge.updateTelegramIdentity(username, avatar)

    internal fun updateTelegramUsername(username: String?): Unit = telegramIdentityBridge.updateTelegramUsername(username)

    internal fun refreshTelegramAccount(): Unit = telegramIdentityBridge.refreshTelegramAccount()

    internal fun refreshAccountViews() {
        if (!::pageAdapter.isInitialized) return
        for (position in 0..3) pageAdapter.refresh(position)
    }

    internal fun customMapPoint() = networkLocationCoordinator.customMapPoint

    internal fun setCustomMapPoint(point: IpNetworkLocation?) = networkLocationCoordinator.setCustomMapPoint(point)

    internal fun isNetworkLocationEnabled(): Boolean = networkLocationCoordinator.isNetworkLocationEnabled()

    internal fun setNetworkLocationEnabled(enabled: Boolean): Unit = networkLocationCoordinator.setNetworkLocationEnabled(enabled)

    internal fun isReducedMotionEnabled(): Boolean = networkLocationCoordinator.isReducedMotionEnabled()

    internal fun setReducedMotionEnabled(enabled: Boolean): Unit = networkLocationCoordinator.setReducedMotionEnabled(enabled)

    internal fun getCachedRouteCatalog(): List<DeyttRoute> {
        cachedRouteCatalog?.let { return it }
        val config = getCachedSubscriptionContent() ?: return emptyList()
        val routes = runCatching {
            RouteCatalog.from(
                config,
                AwgProfileStore(this).profiles(),
                OpenFluxProfileStore(this).profiles(this),
                hasL3apProfile = space.deytt.connect.storage.L3apProfileStore.load(this) != null,
            )
        }.getOrNull().orEmpty()
        cachedRouteCatalog = routes; return routes
    }

    internal fun getCachedSubscriptionContent(): String? {
        cachedSubscriptionContent?.let { return it }
        val content = SubscriptionStore(this).readCurrent(); cachedSubscriptionContent = content; return content
    }

    internal fun getCachedSelectedRoute(): SelectedRoute {
        cachedSelectedRoute?.let { return it }
        val selected = SelectedRouteStore(this).read(); cachedSelectedRoute = selected; return selected
    }

    internal fun invalidateRouteCatalogCache(): Unit { cachedRouteCatalog = null; cachedSubscriptionContent = null; cachedSelectedRoute = null }

    internal fun refreshActiveRouteCatalog(): Unit { invalidateRouteCatalogCache(); rebuildRouteRow() }

    internal fun isGlobeInitialized(): Boolean = ::globe.isInitialized

    internal fun getGlobe(): RouteGlobeView = globe

    internal fun availableMapLocations(): List<RouteMapLocation> {
        return getCachedRouteCatalog().mapNotNull { route ->
            route.countryCode.takeIf { RouteCatalog.isCountryCode(it) && it != "EU" }
                ?.let { RouteMapLocation(it.lowercase()) }
        }.distinct()
    }

}
