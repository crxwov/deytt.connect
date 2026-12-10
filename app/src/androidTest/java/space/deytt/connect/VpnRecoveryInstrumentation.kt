package space.deytt.connect

import android.app.Instrumentation
import android.content.Intent
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import android.net.VpnService
import android.os.Bundle
import android.os.SystemClock
import android.view.View
import android.view.ViewGroup
import android.webkit.WebView
import androidx.core.content.ContextCompat
import java.net.URL
import javax.net.ssl.HttpsURLConnection

/** Uses only an isolated QA package and a local test proxy. */
class VpnRecoveryInstrumentation : Instrumentation() {
    private var testRenderer = false
    override fun onCreate(arguments: Bundle?) {
        testRenderer = arguments?.getString("testRenderer") == "true"
        super.onCreate(arguments)
        start()
    }

    private fun findWebView(view: View): WebView? = when (view) {
        is WebView -> view
        is ViewGroup -> (0 until view.childCount).firstNotNullOfOrNull { findWebView(view.getChildAt(it)) }
        else -> null
    }

    override fun onStart() {
        val result = Bundle()
        try {
            check(targetContext.packageName == "space.deytt.connect.recovery.qa")
            check(VpnService.prepare(targetContext) == null)
            val config = """{
              "inbounds":[{"type":"tun","address":["172.19.0.1/30"],"auto_route":true}],
              "outbounds":[{"type":"selector","tag":"route:DE","outbounds":["route:DE:VLESS"]},{"type":"socks","tag":"route:DE:VLESS","server":"127.0.0.1","server_port":31999},{"type":"direct","tag":"direct"}],
              "dns":{"servers":[{"type":"local","tag":"local-dns"}],"final":"local-dns"},
              "route":{"final":"route:DE:VLESS","rules":[{"action":"sniff"},{"protocol":"dns","action":"hijack-dns"}]}
            }"""
            ProfileValidator.validate(config)
            val runtime = SplitTunnelProfile.apply(ProfileRoutes.select(config, "route:DE:VLESS"))
            ProfileValidator.validate(RouteProxyProbe.withHealthCheck(runtime, RouteProxyProbe.newSession()))
            SubscriptionStore(targetContext).saveValidated(config)
            SelectedRouteStore(targetContext).save(DeyttRoute("route:DE:VLESS", "DE", "test", "", RouteProtocol.VLESS, TunnelEngine.LIBBOX, "route:DE:VLESS"))
            VpnStateStore(targetContext).write(VpnPhase.STARTING, "testing")
            ContextCompat.startForegroundService(targetContext, Intent(targetContext, ConnectVpnService::class.java).setAction(ConnectVpnService.ACTION_START))
            val deadline = SystemClock.elapsedRealtime() + 50_000
            while (VpnStateStore(targetContext).read().phase !in setOf(VpnPhase.CONNECTED, VpnPhase.ERROR) && SystemClock.elapsedRealtime() < deadline) Thread.sleep(100)
            check(VpnStateStore(targetContext).read().phase == VpnPhase.CONNECTED) { "VPN did not connect" }
            val connectivity = targetContext.getSystemService(ConnectivityManager::class.java)
            val network = connectivity.allNetworks.first { connectivity.getNetworkCapabilities(it)?.let { caps ->
                caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN) && caps.ownerUid == targetContext.applicationInfo.uid
            } == true }
            if (testRenderer) {
                val activity = startActivitySync(Intent(targetContext, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
                val root = activity.window.decorView
                val rendererDeadline = SystemClock.elapsedRealtime() + 15_000
                var terminatedView: WebView? = null
                while (terminatedView == null && SystemClock.elapsedRealtime() < rendererDeadline) {
                    runOnMainSync {
                        val view = findWebView(root)
                        if (view?.webViewRenderProcess?.terminate() == true) terminatedView = view
                    }
                    if (terminatedView == null) Thread.sleep(100)
                }
                check(terminatedView != null) { "WebView renderer unavailable" }
                val removalDeadline = SystemClock.elapsedRealtime() + 10_000
                var removed = false
                while (!removed && SystemClock.elapsedRealtime() < removalDeadline) {
                    runOnMainSync { removed = terminatedView?.parent == null }
                    if (!removed) Thread.sleep(100)
                }
                check(removed) { "Terminated WebView was not removed" }
                check(ConnectVpnService.isRunning() && VpnStateStore(targetContext).read().phase == VpnPhase.CONNECTED)
                check(connectivity.getNetworkCapabilities(network)?.hasTransport(NetworkCapabilities.TRANSPORT_VPN) == true)
                result.putString("renderer", "terminated; same connected VPN network retained")
            }
            val connection = network.openConnection(URL("https://www.gstatic.com/generate_204")) as HttpsURLConnection
            try {
                connection.connectTimeout = 10_000; connection.readTimeout = 10_000
                check(connection.responseCode == 204) { "HTTPS through TUN failed" }
            } finally { connection.disconnect() }
            result.putString("result", "connected; HTTPS through test proxy verified")
            finish(-1, result)
        } catch (error: Throwable) {
            result.putString("error", error.stackTraceToString())
            finish(0, result)
        }
    }
}
