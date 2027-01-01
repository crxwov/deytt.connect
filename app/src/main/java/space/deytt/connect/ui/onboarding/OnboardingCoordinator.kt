package space.deytt.connect

import android.content.Context
import android.graphics.Color
import android.graphics.RectF
import android.os.Bundle
import android.view.View
import android.view.ViewGroup
import android.widget.FrameLayout
import androidx.core.view.WindowCompat

/**
 * Coordinates the native onboarding state machine inside MainActivity.
 * Reuses the real RouteGlobeView, DeyttUi tokens, NetworkLocationCoordinator,
 * TunnelConnectionCoordinator, and MainActivity's real Home screen.
 */
internal class OnboardingCoordinator(private val host: MainActivity) {

    var isActive = false
        private set
    var ownsGlobe = false
        private set

    var state = OnboardingUiState()
        private set

    var hostView: OnboardingHostView? = null
        private set
    var confettiView: OnboardingConfettiView? = null
        private set

    private var startupView: StartupAnimationView? = null
    private var welcomeView: WelcomeSceneView? = null
    private var locationView: LocationSceneView? = null
    private var styleView: StyleSelectionSceneView? = null
    private var connectionView: FirstConnectionSpotlightView? = null
    private var companionGlobe: RouteGlobeView? = null
    private var homeRevealScheduled = false
    private var locationGlobePrepared = false
    private var confirmingStyle = false

    fun start(savedInstanceState: Bundle?, isReplay: Boolean) {
        if (isActive || host.isFinishing || host.isDestroyed) return
        val (defaultStyle, defaultDark) = OnboardingPreferences.defaultStyle(host)
        val restoredStep = if (isReplay && savedInstanceState?.containsKey(STATE_STEP) != true) {
            OnboardingStep.STARTUP
        } else {
            val savedName = savedInstanceState?.getString(STATE_STEP)
                ?: OnboardingPreferences.savedStep(host)?.name
            val raw = savedName?.let { runCatching { OnboardingStep.valueOf(it) }.getOrNull() }
            val vpnRunning = ConnectVpnService.isRunning() || AwgTunnelController.isRunning()
            val resolved = OnboardingStateMachine.restoreStep(raw, vpnRunning)
            // On Android 12+ cold start, the system splash already played ./C — jump straight into ./connect morph.
            if (resolved == OnboardingStep.STARTUP && android.os.Build.VERSION.SDK_INT >= android.os.Build.VERSION_CODES.S) {
                OnboardingStep.WELCOME
            } else {
                resolved
            }
        }
        if (restoredStep == OnboardingStep.COMPLETED || restoredStep == OnboardingStep.REVEALING_HOME) {
            OnboardingPreferences.markCompleted(host)
            return
        }

        val initialStyle = savedInstanceState?.getString(STATE_STYLE)?.let { InterfaceStyle.restore(it) } ?: defaultStyle
        val initialDark = savedInstanceState?.getBoolean(STATE_MATERIAL_DARK, defaultDark) ?: defaultDark

        state = OnboardingUiState(
            step = restoredStep,
            locationPreviewWithPoint = savedInstanceState?.getBoolean(STATE_PREVIEW_WITH_POINT)
                ?: when (restoredStep) {
                    OnboardingStep.STYLE_SELECTION, OnboardingStep.FIRST_CONNECTION,
                    OnboardingStep.WAITING_VPN_PERMISSION -> host.isNetworkLocationEnabled()
                    else -> true
                },
            selectedStyle = initialStyle,
            selectedMaterialDark = initialDark,
            isReplay = isReplay,
        )
        isActive = true
        ownsGlobe = true
        homeRevealScheduled = false
        locationGlobePrepared = false

        val container = OnboardingHostView(host)
        container.onInsetsChanged = { top, bottom -> applyInsetsToActiveScene(top, bottom) }
        hostView = container
        host.runCatching { daytiMascot }.getOrNull()?.hide()
        host.globeStage.addView(container, FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.MATCH_PARENT))

        // Take ownership of the real RouteGlobeView immediately so it warms up offline
        val globe = host.getGlobe()
        container.attachGlobe(globe)
        globe.setAvailableLocations(host.availableMapLocations().map { it.key }.toSet())
        globe.setConnected(ConnectVpnService.isRunning() || AwgTunnelController.isRunning())
        globe.applyPalette(initialStyle == InterfaceStyle.MATERIAL, initialDark)

        applySystemBarsFor(initialStyle, initialDark)
        val motion = OnboardingMotion.isMotionEnabled(host)
        val entry = when {
            !motion && restoredStep == OnboardingStep.STARTUP -> OnboardingStep.LOCATION_PREVIEW
            restoredStep == OnboardingStep.WAITING_VPN_PERMISSION -> OnboardingStep.FIRST_CONNECTION
            else -> restoredStep
        }
        enterStep(entry, handoff = null, animate = motion && entry == restoredStep)
        if (restoredStep == OnboardingStep.WAITING_VPN_PERMISSION) {
            state = state.copy(step = restoredStep)
            connectionView?.renderState(state)
        }
    }

    fun onStart() {
        companionGlobe?.resumeTimers()
        companionGlobe?.onResume()
        if (isActive && state.step == OnboardingStep.FIRST_CONNECTION &&
            (ConnectVpnService.isRunning() || AwgTunnelController.isRunning())
        ) {
            onVpnPhaseChanged(VpnPhase.CONNECTED, null)
        }
        if (isActive && state.step == OnboardingStep.CONNECTED) {
            triggerConnectedCelebration()
        }
    }

    fun onStop() {
        companionGlobe?.onPause()
        companionGlobe?.pauseTimers()
    }

    fun onSaveInstanceState(outState: Bundle) {
        if (!isActive) return
        outState.putString(STATE_STEP, state.step.name)
        outState.putBoolean(STATE_PREVIEW_WITH_POINT, state.locationPreviewWithPoint)
        outState.putString(STATE_STYLE, state.selectedStyle.name)
        outState.putBoolean(STATE_MATERIAL_DARK, state.selectedMaterialDark)
    }

    fun onBackPressed(): Boolean {
        if (!isActive) return false
        if (confirmingStyle) return true
        val target = OnboardingStateMachine.backTarget(state.step) ?: return true
        when (target) {
            OnboardingStep.LOCATION_PREVIEW -> {
                styleView?.cancelAnimations()
                styleView = null
                releaseCompanionGlobe()
                val container = hostView ?: return true
                container.attachGlobe(host.getGlobe())
                host.getGlobe().applyPalette(state.selectedStyle == InterfaceStyle.MATERIAL, state.selectedMaterialDark)
                enterStep(OnboardingStep.LOCATION_PREVIEW, null, animate = OnboardingMotion.isMotionEnabled(host))
            }
            OnboardingStep.STYLE_SELECTION -> {
                connectionView = null
                ownsGlobe = true
                enterStep(OnboardingStep.STYLE_SELECTION, null, animate = false)
            }
            else -> Unit
        }
        return true
    }

    fun onVpnPermissionResult(granted: Boolean) {
        if (!isActive) return
        if (state.step != OnboardingStep.WAITING_VPN_PERMISSION) return
        if (granted) {
            state = state.copy(step = OnboardingStep.CONNECTING, errorTitle = null, errorDetail = null)
            connectionView?.renderState(state)
            host.tunnelConnectionCoordinator.startSelectedTunnel()
        } else {
            host.tunnelConnectionCoordinator.pendingRoute = null
            val isEn = AppLanguage.current(host) == AppLanguage.EN
            state = state.copy(
                step = OnboardingStep.ERROR,
                errorTitle = if (isEn) "VPN permission denied" else "разрешение VPN не выдано",
                errorDetail = if (isEn) "tap connect to try again or open the app." else "нажми на кнопку подключения ещё раз или перейди в приложение.",
                canRetry = true,
                requiresSetup = false,
            )
            connectionView?.renderState(state)
        }
    }

    fun onVpnPhaseChanged(phase: VpnPhase, error: String?) {
        if (!isActive) return
        val next = OnboardingStateMachine.onVpnPhase(state.step, phase)
        if (next == OnboardingStep.CONNECTED) {
            state = state.copy(step = OnboardingStep.CONNECTED, errorTitle = null, errorDetail = null)
            connectionView?.renderState(state)
            if (!homeRevealScheduled) triggerConnectedCelebration()
            return
        }
        if (next == OnboardingStep.ERROR) {
            val isEn = AppLanguage.current(host) == AppLanguage.EN
            state = state.copy(
                step = OnboardingStep.ERROR,
                errorTitle = if (isEn) "connection failed" else "не удалось подключиться",
                errorDetail = error?.takeIf { it.isNotBlank() }
                    ?: if (isEn) "check your internet and try again." else "проверь интернет и попробуй снова.",
                canRetry = true,
                requiresSetup = host.getCachedSubscriptionContent().isNullOrBlank(),
            )
            connectionView?.renderState(state)
            return
        }
        if (next != state.step) {
            state = state.copy(step = next, errorTitle = null, errorDetail = null)
            connectionView?.renderState(state)
        }
    }

    fun reattachAfterRebuild(newStage: FrameLayout) {
        hostView?.let { hv ->
            (hv.parent as? ViewGroup)?.removeView(hv)
            newStage.addView(hv, FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.MATCH_PARENT))
        }
        confettiView?.let { cv ->
            (cv.parent as? ViewGroup)?.removeView(cv)
            newStage.addView(cv, FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.MATCH_PARENT))
        }
    }

    fun onDestroy() {
        isActive = false
        confirmingStyle = false
        welcomeView?.cancel()
        styleView?.cancelAnimations()
        connectionView?.stopAttentionPulse()
        confettiView?.stop()
        releaseCompanionGlobe()
        hostView = null
        confettiView = null
        ownsGlobe = false
    }

    private fun enterStep(
        step: OnboardingStep,
        handoff: StartupAnimationView.HandoffMetrics?,
        animate: Boolean,
    ) {
        state = state.copy(step = step, errorTitle = null, errorDetail = null)
        OnboardingPreferences.saveStep(host, step)
        val container = hostView ?: return

        when (step) {
            OnboardingStep.STARTUP -> {
                container.backgroundLayer.setBackgroundColor(Color.BLACK)
                container.globeClipLayer.visibility = View.INVISIBLE
                val startup = StartupAnimationView(
                    activity = host,
                    reducedMotion = !animate,
                    onReadyForHandoff = { metrics ->
                        if (isActive && state.step == OnboardingStep.STARTUP) {
                            enterStep(OnboardingStep.WELCOME, metrics, animate = OnboardingMotion.isMotionEnabled(host))
                        }
                    },
                )
                startup.setOnClickListener {
                    if (isActive && state.step == OnboardingStep.STARTUP) {
                        enterStep(OnboardingStep.LOCATION_PREVIEW, null, animate = true)
                        startupView = null
                    }
                }
                startupView = startup
                container.showScene(startup)
                startup.start()
                container.post {
                    if (!isActive || state.step != OnboardingStep.STARTUP) return@post
                    val w = container.width.takeIf { it > 0 } ?: host.resources.displayMetrics.widthPixels
                    positionGlobeForLocation(w)
                    host.getGlobe().setUserLocation(if (state.locationPreviewWithPoint) LocationSceneView.demoOrigin(host) else null)
                    host.getGlobe().focus(firstAvailableServerCode(), animate = false)
                    locationGlobePrepared = true
                }
            }

            OnboardingStep.WELCOME -> {
                // The wordmark sits on black until the globe opens in either theme.
                val accent = accentFor(state.selectedStyle, true)
                applySystemBarsFor(state.selectedStyle, true)
                container.backgroundLayer.setBackgroundColor(bgFor(state.selectedStyle, state.selectedMaterialDark))
                container.globeClipLayer.visibility = View.VISIBLE

                val w = container.width.takeIf { it > 0 } ?: host.resources.displayMetrics.widthPixels
                val h = container.height.takeIf { it > 0 } ?: host.resources.displayMetrics.heightPixels
                if (!locationGlobePrepared) {
                    positionGlobeForLocation(w)
                    host.getGlobe().setUserLocation(if (state.locationPreviewWithPoint) LocationSceneView.demoOrigin(host) else null)
                    host.getGlobe().focus(firstAvailableServerCode(), animate = false)
                    locationGlobePrepared = true
                }
                container.globeClipLayer.pivotX = w * 0.50f
                container.globeClipLayer.pivotY = w * 0.50f
                container.globeClipLayer.scaleX = 0.04f
                container.globeClipLayer.scaleY = 0.04f
                container.globeClipLayer.translationX = 0f
                container.globeClipLayer.translationY = h * 0.30f - w * 0.50f
                container.globeClipLayer.rotation = -12f
                container.globeClipLayer.alpha = 0f

                val welcome = WelcomeSceneView(
                    host = host,
                    handoff = handoff,
                    accentColor = accent,
                    globeTargetCx = { (container.width.takeIf { it > 0 } ?: w) * 0.50f },
                    globeTargetCy = { (container.height.takeIf { it > 0 } ?: h) * 0.14f },
                    onGlobeBloom = { dotX, dotY, unfoldT, globeAlpha, rotationDeg ->
                        val cw = container.width.takeIf { it > 0 } ?: w
                        val ch = container.height.takeIf { it > 0 } ?: h
                        val sc = OnboardingMotion.lerp(0.04f, LOCATION_GLOBE_REST_SCALE, unfoldT)
                        val glideT = unfoldT.coerceIn(0f, 1f)
                        val centerX = OnboardingMotion.lerp(dotX, cw * 0.50f, glideT)
                        val centerY = OnboardingMotion.lerp(dotY, ch * 0.14f, glideT)
                        container.globeClipLayer.pivotX = cw * 0.50f
                        container.globeClipLayer.pivotY = cw * 0.50f
                        container.globeClipLayer.scaleX = sc
                        container.globeClipLayer.scaleY = sc
                        container.globeClipLayer.translationX = centerX - cw * 0.50f
                        container.globeClipLayer.translationY = centerY - cw * 0.50f
                        container.globeClipLayer.rotation = rotationDeg
                        container.globeClipLayer.alpha = globeAlpha
                    },
                    onComplete = {
                        if (isActive && state.step == OnboardingStep.WELCOME) {
                            val cw = container.width.takeIf { it > 0 } ?: w
                            val ch = container.height.takeIf { it > 0 } ?: h
                            applyLocationGlobeRestTransform(container, cw, ch)
                            enterStep(OnboardingStep.LOCATION_PREVIEW, null, animate = OnboardingMotion.isMotionEnabled(host))
                        }
                    },
                )
                welcomeView = welcome
                container.sceneLayer.addView(welcome, FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.MATCH_PARENT))
                // Remove StartupAnimationView right after WelcomeScene takes over the exact same frame
                startupView?.let { sv ->
                    container.sceneLayer.post { container.sceneLayer.removeView(sv) }
                }
                startupView = null
                welcome.start(animate = animate)
            }

            OnboardingStep.LOCATION_PREVIEW -> {
                welcomeView = null
                applySystemBarsFor(state.selectedStyle, state.selectedMaterialDark)
                container.globeClipLayer.visibility = View.VISIBLE
                container.backgroundLayer.setBackgroundColor(bgFor(state.selectedStyle, state.selectedMaterialDark))
                val w = container.width.takeIf { it > 0 } ?: host.resources.displayMetrics.widthPixels
                val h = container.height.takeIf { it > 0 } ?: host.resources.displayMetrics.heightPixels
                positionGlobeForLocation(w)
                applyLocationGlobeRestTransform(container, w, h)
                // Strictly demo coordinates — NO IPinfo request here
                host.getGlobe().focus(firstAvailableServerCode(), animate = false)
                host.getGlobe().setUserLocation(if (state.locationPreviewWithPoint) LocationSceneView.demoOrigin(host) else null)

                val scene = LocationSceneView(
                    host = host,
                    style = state.selectedStyle,
                    materialDark = state.selectedMaterialDark,
                    initialWithPoint = state.locationPreviewWithPoint,
                    onPreviewToggle = { withPoint ->
                        state = state.copy(locationPreviewWithPoint = withPoint)
                        host.getGlobe().setUserLocation(if (withPoint) LocationSceneView.demoOrigin(host) else null)
                    },
                    onAccept = {
                        state = state.copy(locationPreviewWithPoint = true)
                        host.networkLocationCoordinator.setNetworkLocationEnabled(true)
                        proceedToStyleTransition(sceneView = locationView)
                    },
                    onDecline = {
                        state = state.copy(locationPreviewWithPoint = false)
                        host.networkLocationCoordinator.setNetworkLocationEnabled(false)
                        host.getGlobe().setUserLocation(null)
                        proceedToStyleTransition(sceneView = locationView)
                    },
                )
                locationView = scene
                container.showScene(scene)
                scene.applyBottomInset(container.bottomInsetPx, container.topInsetPx, h)
                scene.playEntrance(animate = animate)
            }

            OnboardingStep.STYLE_TRANSITION,
            OnboardingStep.STYLE_SELECTION,
            -> {
                locationView = null
                resetGlobeClipLayerTransform(container)
                container.globeClipLayer.visibility = View.VISIBLE
                val bg = bgFor(state.selectedStyle, state.selectedMaterialDark)
                container.backgroundLayer.setBackgroundColor(bg)
                applySystemBarsFor(state.selectedStyle, state.selectedMaterialDark)

                val comp = ensureCompanionGlobe()
                comp.setAvailableLocations(host.availableMapLocations().map { it.key }.toSet())
                comp.focus(firstAvailableServerCode(), animate = false)
                comp.setUserLocation(
                    if (host.isNetworkLocationEnabled()) host.networkLocationCoordinator.mapOrigin else null,
                )

                val primary = host.getGlobe()
                primary.setUserLocation(
                    if (host.isNetworkLocationEnabled()) host.networkLocationCoordinator.mapOrigin else null,
                )

                val snapshot = HomePreviewRenderer.buildSnapshot(host)
                val styleScene = StyleSelectionSceneView(
                    host = host,
                    previewSnapshot = snapshot,
                    initialStyle = state.selectedStyle,
                    initialMaterialDark = state.selectedMaterialDark,
                    primaryGlobe = primary,
                    companionGlobe = comp,
                    onBackTap = { onBackPressed() },
                    onSelectionChanged = { style, dark ->
                        state = state.copy(selectedStyle = style, selectedMaterialDark = dark)
                        container.backgroundLayer.setBackgroundColor(bgFor(style, dark))
                        applySystemBarsFor(style, dark)
                    },
                    onConfirm = { chosenStyle, chosenDark, bounds ->
                        confirmStyleSelection(chosenStyle, chosenDark, bounds)
                    },
                )
                styleView = styleScene
                container.showScene(styleScene)
                styleScene.applyInsets(container.topInsetPx, container.bottomInsetPx)
                val runSplit = step == OnboardingStep.STYLE_TRANSITION && animate
                styleScene.playSplitTransition(animate = runSplit) {
                    if (isActive && styleView === styleScene) {
                        state = state.copy(step = OnboardingStep.STYLE_SELECTION)
                        OnboardingPreferences.saveStep(host, OnboardingStep.STYLE_SELECTION)
                    }
                }
            }

            OnboardingStep.FIRST_CONNECTION -> {
                styleView = null
                releaseCompanionGlobe()
                val style = state.selectedStyle
                val dark = state.selectedMaterialDark

                // Return the live RouteGlobeView to MainActivity so the REAL Home screen renders live underneath
                ownsGlobe = false
                val globe = host.getGlobe()
                (globe.parent as? ViewGroup)?.removeView(globe)
                host.globeBackdrop.addView(globe, FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.MATCH_PARENT))
                globe.applyPalette(style == InterfaceStyle.MATERIAL, dark)
                globe.setAvailableLocations(host.availableMapLocations().map { it.key }.toSet())
                globe.setUserLocation(if (host.isNetworkLocationEnabled()) host.networkLocationCoordinator.mapOrigin else null)
                globe.setConnected(ConnectVpnService.isRunning() || AwgTunnelController.isRunning())
                host.syncGlobeHost(0)
                host.updateHomeMapAnchor()
                host.rebuildRouteRow()
                host.networkLocationCoordinator.refreshNetworkLocation(force = true)
                host.networkLocationCoordinator.updateNetworkLocationViews()

                // Make OnboardingHostView transparent so the real Home screen shows through the spotlight cutout
                container.backgroundLayer.setBackgroundColor(Color.TRANSPARENT)
                resetGlobeClipLayerTransform(container)
                container.globeClipLayer.visibility = View.GONE
                applySystemBarsFor(style, true)

                val scene = FirstConnectionSpotlightView(
                    host = host,
                    style = style,
                    materialDark = dark,
                    getTargetButton = { host.runCatching { action }.getOrNull() },
                    onBackTap = { onBackPressed() },
                    onConnectTap = { startRealFirstConnection() },
                    onOpenSetupTap = { host.openSetup() },
                    onSkipToHomeTap = { finishToHome(withConfetti = false) },
                )
                connectionView = scene
                container.showScene(scene)
                scene.applyInsets(container.topInsetPx, container.bottomInsetPx)
                scene.renderState(state)
                scene.playEntrance(animate = animate)
            }

            else -> Unit
        }
    }

    private fun proceedToStyleTransition(sceneView: LocationSceneView?) {
        val animate = OnboardingMotion.isMotionEnabled(host)
        if (sceneView == null || !animate) {
            enterStep(OnboardingStep.STYLE_TRANSITION, null, animate = animate)
            return
        }
        sceneView.playExit(animate = true) {
            if (isActive && state.step == OnboardingStep.LOCATION_PREVIEW) {
                enterStep(OnboardingStep.STYLE_TRANSITION, null, animate = true)
            }
        }
    }

    private fun confirmStyleSelection(style: InterfaceStyle, dark: Boolean, selectedBounds: RectF) {
        if (confirmingStyle || state.step != OnboardingStep.STYLE_SELECTION) return
        confirmingStyle = true
        val prefs = host.getSharedPreferences(OnboardingPreferences.PREFS_NAME, Context.MODE_PRIVATE)
        prefs.edit().apply {
            if (style.supportsLightScheme) {
                putBoolean(OnboardingPreferences.KEY_MATERIAL_DARK, dark)
            }
            apply()
        }
        DeyttUi.materialDark = if (style.supportsLightScheme) dark else false
        style.save(host)
        state = state.copy(selectedStyle = style, selectedMaterialDark = dark)

        val scene = styleView
        val animate = OnboardingMotion.isMotionEnabled(host)
        val finishConfirm = {
            if (isActive && styleView === scene) {
                // A replay can leave Home with the transform of an offscreen pager page.
                host.applyInterfaceChangeInPlace()
                confirmingStyle = false
                enterStep(OnboardingStep.FIRST_CONNECTION, null, animate = animate)
            }
        }
        if (scene != null && animate) scene.playConfirmExit(selectedBounds, finishConfirm)
        else finishConfirm()
    }

    private fun startRealFirstConnection() {
        if (!OnboardingStateMachine.canStartConnect(state.step)) return
        val isEn = AppLanguage.current(host) == AppLanguage.EN

        if (ConnectVpnService.isRunning() || AwgTunnelController.isRunning()) {
            onVpnPhaseChanged(VpnPhase.CONNECTED, null)
            return
        }

        val config = host.getCachedSubscriptionContent()
        if (config.isNullOrBlank()) {
            state = state.copy(
                step = OnboardingStep.ERROR,
                errorTitle = if (isEn) "no subscription yet" else "подписка не подключена",
                errorDetail = if (isEn) "add your subscription or open the app to set it up later." else "подключи подписку или перейди в приложение.",
                canRetry = true,
                requiresSetup = true,
            )
            connectionView?.renderState(state)
            return
        }

        val routes = host.getCachedRouteCatalog()
        if (routes.isEmpty()) {
            state = state.copy(
                step = OnboardingStep.ERROR,
                errorTitle = if (isEn) "no servers available" else "нет доступных серверов",
                errorDetail = if (isEn) "refresh your subscription or open the app." else "обнови подписку или перейди в приложение.",
                canRetry = true,
                requiresSetup = true,
            )
            connectionView?.renderState(state)
            return
        }

        // Prefer real auto-select route for first connection
        val autoRoute = routes.firstOrNull { it.protocol == RouteProtocol.AUTO || it.id == "auto" }
        val selected = if (autoRoute != null) {
            SubscriptionStore(host).saveValidated(ProfileRoutes.select(config, autoRoute.configTag))
            SelectedRouteStore(host).save(autoRoute)
            host.invalidateRouteCatalogCache()
            SelectedRouteStore(host).read()
        } else {
            SelectedRouteStore(host).read()
        }

        state = state.copy(
            step = OnboardingStep.WAITING_VPN_PERMISSION,
            errorTitle = null,
            errorDetail = null,
        )
        connectionView?.renderState(state)
        host.tunnelConnectionCoordinator.requestSelectedTunnel(selected)
    }

    private fun triggerConnectedCelebration() {
        if (homeRevealScheduled || !isActive) return
        homeRevealScheduled = true
        host.requestNotificationPermissionIfNeeded()

        val container = hostView ?: run {
            finishToHome(withConfetti = false)
            return
        }
        if (!OnboardingMotion.isMotionEnabled(host)) {
            finishToHome(withConfetti = false)
            return
        }
        val btnBounds = connectionView?.targetBoundsInRoot(container)
            ?: RectF(container.width * 0.15f, container.height * 0.68f, container.width * 0.85f, container.height * 0.76f)

        val cv = OnboardingConfettiView(host).apply {
            elevation = host.resources.displayMetrics.density * 32f
        }
        confettiView = cv
        host.globeStage.addView(cv, FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.MATCH_PARENT))
        cv.bringToFront()
        cv.launch(
            originLeftX = btnBounds.left + btnBounds.width() * 0.16f,
            originRightX = btnBounds.right - btnBounds.width() * 0.16f,
            originY = btnBounds.top + btnBounds.height() * 0.22f,
            style = state.selectedStyle,
            materialDark = state.selectedMaterialDark,
            onComplete = {
                (cv.parent as? ViewGroup)?.removeView(cv)
                if (confettiView === cv) confettiView = null
            },
        )

        container.postDelayed({
            if (isActive && hostView === container) finishToHome(withConfetti = true)
        }, 280L)
    }

    private fun finishToHome(withConfetti: Boolean) {
        if (!isActive || state.step == OnboardingStep.REVEALING_HOME) return
        state = state.copy(step = OnboardingStep.REVEALING_HOME)
        OnboardingPreferences.markCompleted(host)

        val hv = hostView
        val animate = OnboardingMotion.isMotionEnabled(host)

        // Ensure live globe shows user region, egress node, and active traffic flows immediately
        ownsGlobe = false
        val globe = host.getGlobe()
        if (globe.parent !== host.globeBackdrop) {
            (globe.parent as? ViewGroup)?.removeView(globe)
            host.globeBackdrop.addView(globe, FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.MATCH_PARENT))
        }
        val tunnelActive = ConnectVpnService.isRunning() || AwgTunnelController.isRunning()
        globe.applyPalette(DeyttUi.style == InterfaceStyle.MATERIAL, DeyttUi.materialDark)
        globe.setConnected(tunnelActive)
        globe.setAvailableLocations(host.availableMapLocations().map { it.key }.toSet())
        globe.setUserLocation(if (host.isNetworkLocationEnabled()) host.networkLocationCoordinator.mapOrigin else null)
        host.syncGlobeHost(0)
        host.updateHomeMapAnchor()
        host.rebuildRouteRow()
        host.networkLocationCoordinator.refreshNetworkLocation(force = true)
        host.networkLocationCoordinator.updateNetworkLocationViews()
        host.homeMetricsCoordinator.updateMapTraffic()

        // Ensure Dayti mascot appears gently at the end of reveal if enabled
        if (withConfetti && host.isDaytiEnabled() && host.runCatching { daytiMascot }.isSuccess) {
            host.daytiMascot.show()
            host.daytiMascot.playOnboardingEntrance()
        }

        val spotView = connectionView
        if (withConfetti && spotView != null && animate) {
            spotView.playVictoryIrisReveal(animate = true) {
                completeCleanup()
            }
        } else if (hv != null && animate) {
            hv.animate()
                .alpha(0f)
                .setDuration(520L)
                .setInterpolator(OnboardingMotion.EASE_APPEAR)
                .withEndAction {
                    completeCleanup()
                }
                .start()
        } else {
            completeCleanup()
        }
    }

    private fun completeCleanup() {
        releaseCompanionGlobe()
        hostView?.let { (it.parent as? ViewGroup)?.removeView(it) }
        hostView = null
        welcomeView = null
        locationView = null
        styleView = null
        connectionView = null
        state = state.copy(step = OnboardingStep.COMPLETED)
        isActive = false
        ownsGlobe = false
        homeRevealScheduled = false
        locationGlobePrepared = false
        applySystemBarsFor(state.selectedStyle, state.selectedMaterialDark)
        host.resumeHomeForegroundWork()
        // Make sure confetti stays on top while finishing its fall
        confettiView?.bringToFront()
    }

    private fun applyInsetsToActiveScene(topPx: Int, bottomPx: Int) {
        val h = hostView?.height?.takeIf { it > 0 } ?: host.resources.displayMetrics.heightPixels
        locationView?.applyBottomInset(bottomPx, topPx, h)
        styleView?.applyInsets(topPx, bottomPx)
        connectionView?.applyInsets(topPx, bottomPx)
    }

    private fun positionGlobeForLocation(width: Int) {
        // Keep the WebView sphere 100% inside the canvas bounds so scaling never causes flat side clipping.
        val baseDiameter = (width * LOCATION_GLOBE_BASE_RATIO).toInt()
        val left = (width - baseDiameter) / 2
        val top = (width - baseDiameter) / 2
        host.getGlobe().setViewportAnchor(left, top, baseDiameter, baseDiameter)
    }

    private fun applyLocationGlobeRestTransform(container: OnboardingHostView, width: Int, height: Int) {
        container.globeClipLayer.pivotX = width * 0.50f
        container.globeClipLayer.pivotY = width * 0.50f
        container.globeClipLayer.scaleX = LOCATION_GLOBE_REST_SCALE
        container.globeClipLayer.scaleY = LOCATION_GLOBE_REST_SCALE
        container.globeClipLayer.translationX = 0f
        container.globeClipLayer.translationY = height * 0.14f - width * 0.50f
        container.globeClipLayer.rotation = 0f
        container.globeClipLayer.alpha = 1f
    }

    private fun resetGlobeClipLayerTransform(container: OnboardingHostView) {
        container.globeClipLayer.scaleX = 1f
        container.globeClipLayer.scaleY = 1f
        container.globeClipLayer.translationX = 0f
        container.globeClipLayer.translationY = 0f
        container.globeClipLayer.rotation = 0f
        container.globeClipLayer.alpha = 1f
    }

    private fun ensureCompanionGlobe(): RouteGlobeView {
        companionGlobe?.let { return it }
        return RouteGlobeView(host).apply {
            setOverviewMode(true)
            setBackdropStage(false)
            setBackdropProgress(0f)
            applyPalette(false, true)
        }.also { companionGlobe = it }
    }

    private fun releaseCompanionGlobe() {
        companionGlobe?.let { cg ->
            (cg.parent as? ViewGroup)?.removeView(cg)
            cg.onPause()
            cg.destroy()
        }
        companionGlobe = null
    }

    private fun firstAvailableServerCode(): String =
        host.availableMapLocations().firstOrNull()?.key ?: "nl"

    private fun bgFor(style: InterfaceStyle, dark: Boolean): Int =
        HomePreviewRenderer.withPreviewTokens(style, dark) { DeyttUi.BG }

    private fun accentFor(style: InterfaceStyle, dark: Boolean): Int =
        HomePreviewRenderer.withPreviewTokens(style, dark) { DeyttUi.ACTIVE }

    private fun applySystemBarsFor(style: InterfaceStyle, dark: Boolean) {
        val isLight = style == InterfaceStyle.MATERIAL && !dark
        WindowCompat.getInsetsController(host.window, host.window.decorView).apply {
            isAppearanceLightStatusBars = isLight
            isAppearanceLightNavigationBars = isLight
        }
    }

    companion object {
        private const val LOCATION_GLOBE_BASE_RATIO = 0.94f
        private const val LOCATION_GLOBE_REST_SCALE = 1.45f
        private const val STATE_STEP = "onboarding_state_step"
        private const val STATE_PREVIEW_WITH_POINT = "onboarding_state_preview_point"
        private const val STATE_STYLE = "onboarding_state_style"
        private const val STATE_MATERIAL_DARK = "onboarding_state_material_dark"
    }
}
