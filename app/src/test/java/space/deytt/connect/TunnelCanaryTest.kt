package space.deytt.connect

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Assert.assertEquals
import org.junit.Assert.assertSame
import org.junit.Assert.assertNull
import org.junit.Test
import org.json.JSONObject
import java.io.IOException
import java.util.concurrent.CancellationException

class TunnelCanaryTest {
    @Test
    fun startupCannotSucceedThroughAKnownBypassOrAnotherCountry() {
        val policy = SplitTunnelProfile.ClientPolicy()
        val hosts = TunnelCanary.endpoints.map { java.net.URL(it.url).host }
        assertTrue(hosts.distinct().size >= 2)
        assertTrue(hosts.none { host ->
            host in policy.directDomains ||
                (policy.directSuffixes + policy.googleDomains).any { host == it || host.endsWith(".$it") }
        })
    }

    @Test
    fun acceptsReplacementInterfaceOnReusedNetwork() {
        val old = "vpn" to "tun0"
        val replacement = "vpn" to "tun1"
        assertNull(TunnelCanary.currentNetwork(listOf(old), setOf(old)))
        assertEquals(replacement, TunnelCanary.currentNetwork(listOf(old, replacement), setOf(old)))
    }

    @Test
    fun healthProbeUsesSelectedOutboundWithoutChangingTunOrUserRules() {
        val config = """{"inbounds":[{"type":"tun","tag":"tun"}],"outbounds":[{"tag":"selected"}],
            "route":{"final":"selected","rules":[{"domain":["deytt.space"],"outbound":"direct"}]}}"""
        val runtime = JSONObject(RouteProxyProbe.withHealthCheck(config, RouteProbeSession(12345, "user", "secret")))
        val inbounds = runtime.getJSONArray("inbounds")
        val health = inbounds.getJSONObject(1)
        val rules = runtime.getJSONObject("route").getJSONArray("rules")
        assertEquals("tun", inbounds.getJSONObject(0).getString("type"))
        assertEquals("127.0.0.1", health.getString("listen"))
        assertEquals("secret", health.getJSONArray("users").getJSONObject(0).getString("password"))
        assertEquals(health.getString("tag"), rules.getJSONObject(0).getJSONArray("inbound").getString(0))
        assertEquals("selected", rules.getJSONObject(0).getString("outbound"))
        assertEquals("direct", rules.getJSONObject(1).getString("outbound"))
    }

    @Test
    fun replacedVpnIsNeverUsedToVerifyNewConnection() {
        assertEquals("new-vpn", TunnelCanary.currentNetwork(listOf("old-vpn", "new-vpn"), setOf("old-vpn")))
        assertNull(TunnelCanary.currentNetwork(listOf("old-vpn"), setOf("old-vpn")))
        assertNull(TunnelCanary.currentNetwork(emptyList<String>(), setOf("old-vpn")))
    }

    @Test
    fun transportProbeRequiresSuccessfulHttpResponse() {
        assertTrue(TunnelCanary.acceptsHttpResponse(200, null))
        assertTrue(TunnelCanary.acceptsHttpResponse(204, null))
        assertFalse(TunnelCanary.acceptsHttpResponse(301, null))
        assertFalse(TunnelCanary.acceptsHttpResponse(403, null))
        assertFalse(TunnelCanary.acceptsHttpResponse(429, null))
        assertFalse(TunnelCanary.acceptsHttpResponse(-1, null))
    }

    @Test
    fun connectivityProbeCanRequireExactStatus() {
        assertTrue(TunnelCanary.acceptsHttpResponse(204, 204))
        assertFalse(TunnelCanary.acceptsHttpResponse(200, 204))
        assertFalse(TunnelCanary.acceptsHttpResponse(503, 204))
    }

    @Test
    fun oneUnavailableProviderDoesNotRejectWorkingVpn() {
        val attempted = mutableListOf<String>()
        TunnelCanary.verifyAny(checkpoint = {}) { endpoint ->
            attempted += endpoint.url
            if (attempted.size == 1) throw TunnelCanary.HttpFailure(403)
        }
        assertEquals(TunnelCanary.endpoints.take(2).map { it.url }, attempted)
    }

    @Test
    fun allEndpointsMustFailBeforeRejectingTunnel() {
        var attempts = 0
        val failure = IOException("offline")
        try {
            TunnelCanary.verifyAny(checkpoint = {}) {
                attempts++
                throw failure
            }
            throw AssertionError("An offline tunnel was accepted")
        } catch (error: IOException) {
            assertSame(failure, error)
        }
        assertEquals(TunnelCanary.endpoints.size, attempts)
    }

    @Test
    fun cancellationDoesNotTryAnotherEndpoint() {
        var attempts = 0
        val cancelled = CancellationException("cancelled")
        try {
            TunnelCanary.verifyAny(checkpoint = {}) {
                attempts++
                throw cancelled
            }
            throw AssertionError("Cancellation was ignored")
        } catch (error: CancellationException) {
            assertSame(cancelled, error)
        }
        assertEquals(1, attempts)
    }

    @Test
    fun stoppedGenerationCannotAcceptLateSuccess() {
        var checkpoints = 0
        try {
            TunnelCanary.verifyAny(checkpoint = {
                if (++checkpoints == 2) throw CancellationException("stopped")
            }) { }
            throw AssertionError("A stopped generation was accepted")
        } catch (_: CancellationException) { }
        assertEquals(2, checkpoints)
    }
}
