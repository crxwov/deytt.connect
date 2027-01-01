package space.deytt.connect

import android.content.Context
import android.graphics.Color
import android.graphics.Rect
import android.net.Uri
import android.view.MotionEvent
import android.view.View
import android.view.ViewConfiguration
import android.webkit.RenderProcessGoneDetail
import android.webkit.WebResourceRequest
import android.webkit.WebResourceResponse
import android.webkit.WebSettings
import android.webkit.WebView
import android.webkit.WebViewClient
import android.webkit.JavascriptInterface
import android.widget.FrameLayout
import java.io.ByteArrayInputStream
import org.json.JSONObject
import org.json.JSONArray

/** Offline Android host for the same interactive network atlas used on deytt.space. */
class RouteGlobeView(context: Context) : FrameLayout(context) {
    private var selectedRoute = "auto"
    private var networkLocation: IpNetworkLocation? = null
    private var egressCountryCode: String? = null
    private var activeAutoRouteKey: String? = null
    private var pageLoaded = false
    private var backdropStageActive = false
    private var backdropProgress = 0f
    private var overviewModeActive = false
    private var connected = false
    @Volatile private var radiusFraction = 0f

    internal fun containsTouch(x: Float, y: Float, slot: View): Boolean =
        !backdropStageActive && isTouchInsideGlobe(x, y, slot.width, slot.height, radiusFraction * slot.width)
    private var reducedMotionActive = false
    private var availableLocations = setOf("nl", "de", "fi", "ru")
    private var routeHops: List<String> = emptyList()
    private var trafficActive = false
    private var atlas: WebView? = null
    private var destroyed = false
    private var viewportAnchor: Rect? = null
    var onMapNodeTapped: ((String) -> Unit)? = null
    var onTrafficTapped: ((String) -> Unit)? = null

    private val nodeTapBridge = object {
        @JavascriptInterface
        fun onGlobeRadius(fraction: Double) {
            if (fraction.isFinite() && fraction > 0) radiusFraction = fraction.toFloat()
        }

        @JavascriptInterface
        fun onNodeTap(code: String) {
            val node = code.lowercase()
            if (node != "user" && !RouteCatalog.isCountryCode(node.uppercase())) return
            post { onMapNodeTapped?.invoke(node) }
        }

        @JavascriptInterface
        fun onTrafficTap(flow: String) {
            if (flow !in setOf("upload", "download", "control")) return
            post { onTrafficTapped?.invoke(flow) }
        }

    }

    init {
        if (BuildConfig.DEBUG && context.packageName.endsWith(".qa")) WebView.setWebContentsDebuggingEnabled(true)
        clipChildren = false
        clipToPadding = false
        setBackgroundColor(Color.TRANSPARENT)
        importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO

        createAtlas()
    }

    private fun createAtlas() {
        val view = WebView(context).apply {
            setBackgroundColor(Color.TRANSPARENT)
            isVerticalScrollBarEnabled = false
            isHorizontalScrollBarEnabled = false
            overScrollMode = View.OVER_SCROLL_NEVER
            importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_YES
            contentDescription = mapDescription(selectedRoute)
            settings.apply {
                javaScriptEnabled = true
                javaScriptCanOpenWindowsAutomatically = false
                setSupportMultipleWindows(false)
                setSupportZoom(false)
                builtInZoomControls = false
                displayZoomControls = false
                textZoom = 100
                domStorageEnabled = false
                allowFileAccess = false
                allowContentAccess = false
                mixedContentMode = WebSettings.MIXED_CONTENT_NEVER_ALLOW
            }
            addJavascriptInterface(nodeTapBridge, "DeyttAtlasBridge")
            webViewClient = object : WebViewClient() {
                override fun onRenderProcessGone(view: WebView, detail: RenderProcessGoneDetail): Boolean {
                    releaseAtlas(view)
                    return true
                }

                override fun shouldOverrideUrlLoading(view: WebView?, request: WebResourceRequest): Boolean =
                    request.url.scheme != "https" || request.url.host != ASSET_HOST

                override fun shouldInterceptRequest(view: WebView?, request: WebResourceRequest): WebResourceResponse =
                    localResponse(request.url)

                override fun onPageFinished(view: WebView?, url: String?) {
                    if (view == null || view !== atlas) return
                    pageLoaded = true
                    applyPendingPalette()
                    applyViewportAnchor()
                    applyReducedMotion()
                    applyOverviewMode()
                    applyMapLanguage()
                    applyAvailableLocations()
                    applySelectedRoute()
                    applyRouteHops()
                    applyUserLocation()
                    applyEgressCountry()
                    applyActiveAutoRoute()
                    applyConnected()
                    applyTrafficActive()
                    applyConnectionPhase()
                    applyBackdropStage()
                }
            }
        }
        atlas = view
        view.alpha = 1f - backdropProgress
        view.visibility = if (backdropProgress < 1f) View.VISIBLE else View.INVISIBLE
        addView(view, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT))
        val paletteQuery = if (DeyttUi.style == InterfaceStyle.MATERIAL) {
            val theme = if (DeyttUi.materialDark) "dark" else "light"
            "?palette=material&theme=$theme"
        } else ""
        view.loadUrl("https://appassets.androidplatform.net/map/index.html$paletteQuery")
    }

    @Suppress("UNUSED_PARAMETER")
    fun focus(code: String, animate: Boolean = true) {
        selectedRoute = routeKeyFor(code)
        applySelectedRoute()
    }

    internal fun setViewportAnchor(left: Int, top: Int, width: Int, height: Int) {
        if (width <= 0 || height <= 0) return
        val next = Rect(left, top, left + width, top + height)
        if (viewportAnchor == next) return
        viewportAnchor = next
        applyViewportAnchor()
    }

    private fun applyViewportAnchor() {
        val anchor = viewportAnchor ?: return
        if (!pageLoaded) return
        val density = resources.displayMetrics.density
        atlas?.evaluateJavascript(
            "window.deyttSetMapViewportAnchor && window.deyttSetMapViewportAnchor(" +
                "${anchor.left / density},${anchor.top / density},${anchor.width() / density},${anchor.height() / density})",
            null,
        )
    }

    internal fun setAvailableLocations(locations: Set<String>) {
        availableLocations = locations.map(String::lowercase).filter { RouteCatalog.isCountryCode(it.uppercase()) }.toSet()
        if (pageLoaded) applyAvailableLocations()
    }

    internal fun setRouteHops(hops: List<String>) {
        val normalized = hops.map { it.trim().lowercase() }.filter { it.isNotEmpty() }
        if (routeHops == normalized) return
        routeHops = normalized
        if (pageLoaded) applyRouteHops()
    }

    internal fun setUserLocation(location: IpNetworkLocation?) {
        networkLocation = location
        atlas?.contentDescription = mapDescription(selectedRoute)
        applyUserLocation()
    }

    internal fun setEgressCountry(countryCode: String?) {
        val normalized = countryCode?.uppercase()?.takeIf { connected && RouteCatalog.isCountryCode(it) }
        if (egressCountryCode == normalized) return
        egressCountryCode = normalized
        atlas?.contentDescription = mapDescription(selectedRoute)
        applyEgressCountry()
    }

    internal fun setActiveAutoRoute(routeKey: String?) {
        val normalized = autoRouteKey(routeKey).takeIf { connected }
        if (activeAutoRouteKey == normalized) return
        activeAutoRouteKey = normalized
        applyActiveAutoRoute()
    }

    internal fun setConnected(active: Boolean) {
        if (connected == active) return
        connected = active
        if (!active) {
            egressCountryCode = null
            activeAutoRouteKey = null
            atlas?.contentDescription = mapDescription(selectedRoute)
            applyEgressCountry()
            applyActiveAutoRoute()
        }
        applyConnected()
    }

    private var connectionPhase = "IDLE"
    private var connectionIsAuto = false
    private var connectionTargetRoute: String? = null

    internal fun setConnectionPhase(phase: String, isAuto: Boolean, targetRoute: String?) {
        val targetKey = targetRoute?.let(::routeKeyFor)
        if (connectionPhase == phase && connectionIsAuto == isAuto && connectionTargetRoute == targetKey) return
        connectionPhase = phase
        connectionIsAuto = isAuto
        connectionTargetRoute = targetKey
        if (pageLoaded) applyConnectionPhase()
    }

    private fun applyConnectionPhase() {
        if (!pageLoaded) return
        val phaseQuoted = JSONObject.quote(connectionPhase)
        val targetQuoted = connectionTargetRoute?.let(JSONObject::quote) ?: "null"
        atlas?.evaluateJavascript(
            "window.deyttSetMapConnectionPhase && window.deyttSetMapConnectionPhase($phaseQuoted, $connectionIsAuto, $targetQuoted)",
            null,
        )
    }

    internal fun setTrafficActive(active: Boolean) {
        if (trafficActive == active) return
        trafficActive = active
        applyTrafficActive()
    }

    internal fun setBackdropStage(active: Boolean) {
        if (backdropStageActive == active) return
        backdropStageActive = active
        applyBackdropStage()
    }

    internal fun setBackdropProgress(progress: Float) {
        val next = progress.coerceIn(0f, 1f)
        if (next == backdropProgress || (kotlin.math.abs(next - backdropProgress) < .008f && next != 0f && next != 1f)) return
        backdropProgress = next
        val atlas = atlas ?: return
        atlas.alpha = 1f - next
        val visible = next < 1f
        val visibility = if (visible) View.VISIBLE else View.INVISIBLE
        if (atlas.visibility != visibility) {
            atlas.visibility = visibility
            if (visible && windowVisibility == View.VISIBLE) atlas.onResume() else atlas.onPause()
        }
    }

    internal fun setOverviewMode(active: Boolean) {
        if (overviewModeActive == active) return
        overviewModeActive = active
        applyOverviewMode()
    }

    fun selectTrafficFlow(flow: String?) {
        if (!pageLoaded || (flow != null && flow !in setOf("upload", "download", "control"))) return
        val value = flow?.let(org.json.JSONObject::quote) ?: "null"
        atlas?.evaluateJavascript("window.deyttSelectTrafficFlow && window.deyttSelectTrafficFlow($value)", null)
    }

    internal fun setReducedMotion(enabled: Boolean) {
        if (reducedMotionActive == enabled) return
        reducedMotionActive = enabled
        applyReducedMotion()
    }

    override fun onAttachedToWindow() {
        super.onAttachedToWindow()
        onResume()
    }

    private var paletteRevision = 0L
    private var pendingMaterialPalette: Boolean? = null
    private var pendingDarkTheme: Boolean = false

    fun applyPalette(material: Boolean, dark: Boolean) {
        if (material == pendingMaterialPalette && dark == pendingDarkTheme) return
        pendingMaterialPalette = material
        pendingDarkTheme = dark
        if (!pageLoaded) return
        val view = atlas ?: return
        val revision = ++paletteRevision
        if (material && backdropStageActive) view.onResume()
        view.evaluateJavascript("window.deyttSetMapTheme && window.deyttSetMapTheme($material, $dark)") {
            if (!material || revision != paletteRevision || atlas !== view || !view.isAttachedToWindow) return@evaluateJavascript
            view.postVisualStateCallback(revision, object : WebView.VisualStateCallback() {
                override fun onComplete(requestId: Long) {
                    if (requestId == paletteRevision && atlas === view && view.visibility != View.VISIBLE) view.onPause()
                }
            })
        }
    }

    private fun applyPendingPalette() {
        val material = pendingMaterialPalette ?: return
        atlas?.evaluateJavascript("window.deyttSetMapTheme && window.deyttSetMapTheme($material, $pendingDarkTheme)", null)
    }

    override fun onDetachedFromWindow() {
        atlas?.onPause()
        super.onDetachedFromWindow()
    }

    fun onPause() {
        atlas?.onPause()
    }

    fun pauseTimers() {
        atlas?.pauseTimers()
    }

    fun resumeTimers() {
        atlas?.resumeTimers()
    }

    fun onResume() {
        if (destroyed) return
        if (atlas == null) createAtlas()
        atlas?.takeIf { it.visibility == View.VISIBLE }?.onResume()
    }

    fun destroy() {
        destroyed = true
        atlas?.let(::releaseAtlas)
    }

    private fun releaseAtlas(view: WebView) {
        if (view !== atlas) return
        atlas = null
        pageLoaded = false
        radiusFraction = 0f
        removeView(view)
        view.destroy()
    }

    override fun onWindowVisibilityChanged(visibility: Int) {
        super.onWindowVisibilityChanged(visibility)
        if (visibility == View.VISIBLE) onResume() else onPause()
    }

    private fun applySelectedRoute() {
        val route = selectedRoute
        atlas?.contentDescription = mapDescription(route)
        if (!pageLoaded) return
        atlas?.evaluateJavascript(
            "window.deyttSetMapRoute && window.deyttSetMapRoute('$route')",
            null,
        )
    }

    internal fun refreshLanguage() {
        applyMapLanguage()
        if (networkLocation != null) applyUserLocation()
    }

    private fun applyMapLanguage() {
        if (!pageLoaded) return
        val language = AppLanguage.current(context)
        atlas?.evaluateJavascript("window.deyttSetMapLanguage && window.deyttSetMapLanguage('$language')", null)
    }

    private fun applyAvailableLocations() {
        if (!pageLoaded) return
        val payload = JSONArray(availableLocations.toList()).toString()
        atlas?.evaluateJavascript("window.deyttSetMapLocations && window.deyttSetMapLocations($payload)", null)
    }

    private fun applyRouteHops() {
        if (!pageLoaded) return
        val payload = JSONArray(routeHops).toString()
        atlas?.evaluateJavascript("window.deyttSetMapRouteHops && window.deyttSetMapRouteHops($payload)", null)
    }

    private fun applyUserLocation() {
        if (!pageLoaded) return
        val location = networkLocation
        if (location == null) {
            atlas?.evaluateJavascript("window.deyttClearMapUserLocation && window.deyttClearMapUserLocation()", null)
            return
        }
        val details = JSONObject()
            .put("city", AppLanguage.locationLabel(context, location.city.take(80)))
            .put("country", location.countryCode.take(3))
            .put("custom", location.custom)
            .toString()
        atlas?.evaluateJavascript(
            "window.deyttSetMapUserLocation && window.deyttSetMapUserLocation(${location.latitude},${location.longitude},$details)",
            null,
        )
    }

    private fun applyEgressCountry() {
        if (!pageLoaded) return
        val country = egressCountryCode?.let(JSONObject::quote) ?: "null"
        atlas?.evaluateJavascript(
            "window.deyttSetMapEgressCountry && window.deyttSetMapEgressCountry($country)",
            null,
        )
    }

    private fun applyActiveAutoRoute() {
        if (!pageLoaded) return
        val route = activeAutoRouteKey?.let(JSONObject::quote) ?: "null"
        atlas?.evaluateJavascript(
            "window.deyttSetMapActiveAutoRoute && window.deyttSetMapActiveAutoRoute($route)",
            null,
        )
    }

    private fun applyConnected() {
        if (!pageLoaded) return
        atlas?.evaluateJavascript(
            "window.deyttSetMapConnected && window.deyttSetMapConnected($connected)",
            null,
        )
    }

    private fun applyTrafficActive() {
        if (!pageLoaded) return
        atlas?.evaluateJavascript(
            "window.deyttSetMapTrafficActive && window.deyttSetMapTrafficActive($trafficActive)",
            null,
        )
    }

    private fun applyBackdropStage() {
        if (!pageLoaded) return
        atlas?.evaluateJavascript(
            "window.deyttSetMapBackdropStage && window.deyttSetMapBackdropStage($backdropStageActive)",
            null,
        )
    }

    private fun applyReducedMotion() {
        if (!pageLoaded) return
        atlas?.evaluateJavascript(
            "window.deyttSetMapReducedMotion && window.deyttSetMapReducedMotion($reducedMotionActive)",
            null,
        )
    }

    private fun applyOverviewMode() {
        if (!pageLoaded) return
        atlas?.evaluateJavascript(
            "window.deyttSetMapOverviewMode && window.deyttSetMapOverviewMode($overviewModeActive)",
            null,
        )
    }

    private fun mapDescription(route: String): String {
        if (AppLanguage.current(context) == AppLanguage.EN) {
            val destination = when (route) {
                "nl" -> "The selected exit is Amsterdam, Netherlands"
                "de" -> "The selected exit is Frankfurt, Germany"
                "fi" -> "The selected exit is Helsinki, Finland"
                "ru" -> "The selected exit is Saint Petersburg, Russia"
                "ru-de" -> "The LTE route goes through Moscow and exits in Frankfurt"
                else -> "Available exits are Amsterdam, Frankfurt, Helsinki, and Saint Petersburg"
            }
        val origin = networkLocation?.let {
            if (it.custom) " Custom map point: ${it.placeLabel}."
            else " Entry point: ${it.placeLabel}, approximate by IP; the IP address is not stored."
        }.orEmpty()
            val egress = if (route == "auto" && egressCountryCode != null) " Approximate active exit: $egressCountryCode." else ""
            return "DEYTT network map. $destination.$origin$egress Tap a point to choose an exit and protocol. Drag to rotate; pinch to zoom. Swipe horizontally to switch tabs."
        }
        val destination = when (route) {
            "nl" -> "выбрана точка Амстердам, Нидерланды"
            "de" -> "выбрана точка Франкфурт, Германия"
            "fi" -> "выбрана точка Хельсинки, Финляндия"
            "ru" -> "выбрана точка Санкт-Петербург, Россия"
            "ru-de" -> "маршрут lte проходит через москву с выходом во франкфурте"
            else -> "показаны точки Амстердам, Франкфурт, Хельсинки и Санкт-Петербург"
        }
        val origin = networkLocation?.let {
            if (it.custom) " Своя точка на карте — ${it.placeLabel}."
            else " Точка входа — ${it.placeLabel}, приблизительно по IP; адрес IP не сохраняется."
        }.orEmpty()
        val egress = if (route == "auto" && egressCountryCode != null) {
            if (AppLanguage.current(context) == AppLanguage.EN) {
                " Selected exit in ${countryName(egressCountryCode!!)} approximately by IP."
            } else {
                " Примерно по IP выбран выход в ${countryName(egressCountryCode!!)}."
            }
        } else ""
        return if (AppLanguage.current(context) == AppLanguage.EN) {
            "DEYTT network map; $destination.$origin$egress Tap a node to select an exit and protocol. Two-finger drag to rotate and zoom."
        } else {
            "Карта сети DEYTT; $destination.$origin$egress Нажмите точку, чтобы выбрать выход и протокол. Поворот и масштаб — жестами двумя пальцами. Горизонтальный свайп переключает вкладку."
        }
    }

    private fun countryName(code: String): String = when (code.uppercase()) {
        "PL" -> if (AppLanguage.current(context) == AppLanguage.EN) "Poland" else "Польше"
        "NL" -> if (AppLanguage.current(context) == AppLanguage.EN) "Netherlands" else "Нидерландах"
        "DE" -> if (AppLanguage.current(context) == AppLanguage.EN) "Germany" else "Германии"
        "FI" -> if (AppLanguage.current(context) == AppLanguage.EN) "Finland" else "Финляндии"
        "RU" -> if (AppLanguage.current(context) == AppLanguage.EN) "Russia" else "России"
        "IT" -> if (AppLanguage.current(context) == AppLanguage.EN) "Italy" else "Италии"
        "US" -> if (AppLanguage.current(context) == AppLanguage.EN) "USA" else "США"
        "CA" -> if (AppLanguage.current(context) == AppLanguage.EN) "Canada" else "Канаде"
        else -> code
    }

    private fun localResponse(uri: Uri): WebResourceResponse {
        if (uri.scheme != "https" || uri.host != ASSET_HOST) return blockedResponse()
        val assetPath = when (uri.path) {
            "/map/index.html" -> "route-map/index.html"
            "/map/atlas-init.js" -> "route-map/atlas-init.js"
            "/map/network-atlas.js" -> "route-map/network-atlas.js"
            "/map/network-atlas.css" -> "route-map/network-atlas.css"
            "/map/world-land.json" -> "world-land.json"
            "/map/fonts/InterTight-Regular.ttf" -> "route-map/fonts/InterTight-Regular.ttf"
            "/map/fonts/InterTight-SemiBold.ttf" -> "route-map/fonts/InterTight-SemiBold.ttf"
            "/map/fonts/InterTight-Bold.ttf" -> "route-map/fonts/InterTight-Bold.ttf"
            else -> return blockedResponse()
        }
        val assetName = assetPath.substringAfterLast('/')
        val mimeType = when {
            assetName.endsWith(".html") -> "text/html"
            assetName.endsWith(".js") -> "application/javascript"
            assetName.endsWith(".css") -> "text/css"
            assetName.endsWith(".ttf") -> "font/ttf"
            else -> "application/json"
        }
        return runCatching {
            WebResourceResponse(
                mimeType,
                "UTF-8",
                200,
                "OK",
                mapOf(
                    "Cache-Control" to if (assetName == "world-land.json") "public, max-age=31536000" else "no-store",
                ),
                context.assets.open(assetPath),
            )
        }.getOrElse { blockedResponse() }
    }

    private fun blockedResponse() = WebResourceResponse(
        "text/plain",
        "UTF-8",
        403,
        "Blocked",
        emptyMap(),
        ByteArrayInputStream(ByteArray(0)),
    )

    companion object {
        internal fun autoRouteKey(key: String?): String? =
            key?.lowercase()?.takeIf { it == "ru-de" || RouteCatalog.isCountryCode(it.uppercase()) }

        private const val ASSET_HOST = "appassets.androidplatform.net"

        internal fun parentInterceptPolicy(actionMasked: Int, gestureStartedInsideGlobe: Boolean): Boolean? = when {
            actionMasked == MotionEvent.ACTION_DOWN ||
                actionMasked == MotionEvent.ACTION_MOVE ||
                actionMasked == MotionEvent.ACTION_POINTER_DOWN ||
                actionMasked == MotionEvent.ACTION_POINTER_UP -> gestureStartedInsideGlobe
            actionMasked == MotionEvent.ACTION_UP || actionMasked == MotionEvent.ACTION_CANCEL -> false
            else -> null
        }

        internal fun isTouchInsideGlobe(x: Float, y: Float, width: Int, height: Int, radius: Float): Boolean {
            val dx = x - width * .5f
            val dy = y - height * .5f
            return radius > 0 && x >= 0 && x < width && y >= 0 && y < height &&
                dx * dx + dy * dy <= radius * radius
        }

        internal fun routeHopsFor(profileJson: String?, routeId: String): List<String> {
            if (profileJson.isNullOrBlank() || routeId.isBlank()) return emptyList()
            return runCatching {
                val root = JSONObject(profileJson)
                val hopsMap = root.optJSONObject("deytt")?.optJSONObject("route_hops") ?: return emptyList()
                val arr = hopsMap.optJSONArray(routeId) ?: return emptyList()
                (0 until arr.length()).mapNotNull { idx ->
                    arr.optString(idx).trim().lowercase().takeIf { it.isNotEmpty() }
                }
            }.getOrDefault(emptyList())
        }

        internal fun routeKeyFor(selectedRouteId: String): String {
            val routeTokens = selectedRouteId.uppercase().split(Regex("[^A-Z]+"))
                .filter(String::isNotBlank)
                .toSet()
            if (selectedRouteId.startsWith("route:") && "LTE" !in routeTokens && !routeTokens.containsAll(setOf("RU", "DE")))
                selectedRouteId.split(':').getOrNull(1)?.uppercase()?.takeIf(RouteCatalog::isCountryCode)?.let { return it.lowercase() }
            if (RouteCatalog.isCountryCode(selectedRouteId.uppercase())) return selectedRouteId.lowercase()
            return when {
                ("LTE" in routeTokens && "DE" in routeTokens) || routeTokens.containsAll(setOf("RU", "DE")) -> "ru-de"
                "PL" in routeTokens -> "pl"
                "NL" in routeTokens -> "nl"
                "DE" in routeTokens -> "de"
                "FI" in routeTokens -> "fi"
                "RU" in routeTokens -> "ru"
                "IT" in routeTokens -> "it"
                "US" in routeTokens -> "us"
                "CA" in routeTokens -> "ca"
                else -> "auto"
            }
        }
    }
}
