package space.deytt.connect

import android.app.Instrumentation
import android.os.Bundle
import java.net.InetSocketAddress
import java.net.Proxy
import java.net.ServerSocket
import java.net.Socket
import java.util.concurrent.atomic.AtomicInteger

/** Native lifecycle and descriptor-passing checks; does not claim live DPI/VPN acceptance. */
class LocalBypassInstrumentation : Instrumentation() {
    private var liveConnection = false
    private var seedUi = false
    override fun onCreate(arguments: Bundle?) {
        super.onCreate(arguments)
        liveConnection = arguments?.getString("liveConnection") == "true"
        seedUi = arguments?.getString("seedUi") == "true"
        start()
    }
    override fun onStart() {
        val result = Bundle()
        try {
            check(targetContext.packageName.endsWith(".qa"))
            io.nekohasekai.libbox.Libbox.setup(io.nekohasekai.libbox.SetupOptions().apply {
                basePath = targetContext.filesDir.absolutePath
                workingPath = targetContext.filesDir.absolutePath
                tempPath = targetContext.cacheDir.absolutePath
                appVersion = BuildConfig.VERSION_NAME
                appMarketingVersion = BuildConfig.VERSION_NAME
            })
            io.nekohasekai.libbox.Libbox.checkConfig(LocalBypassProfile.build(1080))
            val before = targetContext.cacheDir.listFiles().orEmpty().filter { it.name.startsWith("byedpi-protect-") }.map { it.name }.toSet()
            val protected = AtomicInteger()
            for (strategy in LocalBypassProfile.strategies.keys) {
                val backend = ByeDpiBackend.start(targetContext, strategy, { protected.incrementAndGet(); true }) {}
                val port = backend.port
                ServerSocket(0).use { server ->
                    server.soTimeout = 3000
                    Socket(Proxy(Proxy.Type.SOCKS, InetSocketAddress("127.0.0.1", port))).use { socket ->
                        socket.connect(InetSocketAddress("127.0.0.1", server.localPort), 3000)
                        socket.outputStream.write(42)
                        server.accept().use { peer -> peer.soTimeout = 3000; check(peer.inputStream.read() == 42) }
                    }
                }
                backend.close()
                backend.close()
                check(!backend.isAlive())
                check(runCatching { Socket().use { it.connect(InetSocketAddress("127.0.0.1", port), 200) } }.isFailure)
            }
            check(protected.get() >= LocalBypassProfile.strategies.size)
            var checks = 0
            check(runCatching {
                ByeDpiBackend.start(targetContext, "split", { true }) { if (++checks > 1) error("cancelled") }
            }.isFailure)
            val after = targetContext.cacheDir.listFiles().orEmpty().filter { it.name.startsWith("byedpi-protect-") }.map { it.name }.toSet()
            check(after == before) { "protection socket leaked" }
            if (liveConnection || seedUi) {
                check(!ConnectVpnService.isRunning())
                SubscriptionStore(targetContext).saveValidated("""{"inbounds":[{"type":"tun","address":["192.0.2.1/30"]}],"outbounds":[{"type":"selector","tag":"Автоподбор","outbounds":["route:DE:VLESS"]},{"type":"vless","tag":"route:DE:VLESS","server":"192.0.2.2","server_port":443,"uuid":"00000000-0000-0000-0000-000000000001"}],"route":{"final":"Автоподбор"}}""")
                SubscriptionMetadataStore(targetContext).save(SubscriptionMetadata(expiresAtSeconds = System.currentTimeMillis() / 1000 + 3600))
                check(targetContext.getSharedPreferences("subscription_metadata", android.content.Context.MODE_PRIVATE).edit().commit())
                SelectedRouteStore(targetContext).save(DeyttRoute(LocalBypassProfile.ROUTE_ID, "LOCAL", "byedpi", "", RouteProtocol.LOCAL, TunnelEngine.LOCAL, LocalBypassProfile.ROUTE_ID))
                check(targetContext.getSharedPreferences("selected_route", android.content.Context.MODE_PRIVATE).edit().commit())
                check(targetContext.getSharedPreferences("profile_settings", android.content.Context.MODE_PRIVATE).edit()
                    .putLong("last_official_update_check_ms", System.currentTimeMillis()).putString("app_language", "ru").commit())
            }
            if (liveConnection) {
                check(android.net.VpnService.prepare(targetContext) == null) { "Grant VPN permission to the isolated QA app first" }
                try {
                    val start = android.content.Intent(targetContext, ConnectVpnService::class.java).setAction(ConnectVpnService.ACTION_START)
                    if (android.os.Build.VERSION.SDK_INT >= 26) targetContext.startForegroundService(start) else targetContext.startService(start)
                    val deadline = android.os.SystemClock.elapsedRealtime() + 15000
                    while (VpnStateStore(targetContext).read().phase !in setOf(VpnPhase.CONNECTED, VpnPhase.ERROR) && android.os.SystemClock.elapsedRealtime() < deadline) Thread.sleep(100)
                    val state = VpnStateStore(targetContext).read()
                    check(state.phase == VpnPhase.CONNECTED) { "Live local start failed: $state" }
                    val connection = java.net.URL("https://www.google.com/generate_204").openConnection() as javax.net.ssl.HttpsURLConnection
                    try {
                        connection.connectTimeout = 8000; connection.readTimeout = 8000
                        check(connection.responseCode == 204) { "HTTPS did not pass through the local TUN" }
                    } finally { connection.disconnect() }
                    result.putString("live_connection", "real Android TUN; protected native sockets; HTTPS 204")
                } finally {
                    targetContext.startService(android.content.Intent(targetContext, ConnectVpnService::class.java).setAction(ConnectVpnService.ACTION_STOP))
                    val deadline = android.os.SystemClock.elapsedRealtime() + 10000
                    while (ConnectVpnService.isRunning() && android.os.SystemClock.elapsedRealtime() < deadline) Thread.sleep(100)
                    check(!ConnectVpnService.isRunning()) { "local TUN did not stop" }
                }
            }
            result.putString("checks", "libbox local profile; ${LocalBypassProfile.strategies.size} native strategies; fd protection IPC; repeated stop; startup cancellation; listener/socket cleanup")
            finish(-1, result)
        } catch (error: Throwable) {
            result.putString("error", error.stackTraceToString())
            finish(0, result)
        }
    }
}
