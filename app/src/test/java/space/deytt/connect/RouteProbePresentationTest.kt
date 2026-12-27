package space.deytt.connect

import java.net.SocketTimeoutException
import java.net.SocketException
import java.io.IOException
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class RouteProbePresentationTest {
    @Test
    fun aLongWaitIsNotPresentedAsAHealthyPing() {
        assertEquals(DeyttUi.MINT, HomeMetricPresentation.latencyColor(120))
        assertEquals(DeyttUi.AMBER, HomeMetricPresentation.latencyColor(500))
        assertEquals(DeyttUi.CORAL, HomeMetricPresentation.latencyColor(1580))
    }

    @Test
    fun confirmsAnIsolatedSlowPairOnlyOnceAfterTheTransferSettles() {
        assertFalse(HomeMetricPresentation.shouldConfirmSlowPair(1580L, 137_500L, 1_000L, false))
        assertTrue(HomeMetricPresentation.shouldConfirmSlowPair(1580L, 137_500L, 5_000L, false))
        assertTrue(HomeMetricPresentation.shouldConfirmSlowPair(474L, 48_375L, 5_000L, false))
        assertFalse(HomeMetricPresentation.shouldConfirmSlowPair(106L, 48_375L, 5_000L, false))
        assertFalse(HomeMetricPresentation.shouldConfirmSlowPair(1580L, 137_500L, 60_000L, true))
        assertFalse(HomeMetricPresentation.shouldConfirmSlowPair(120L, 7_287_500L, 60_000L, false))
        assertFalse(HomeMetricPresentation.shouldConfirmSlowPair(1580L, null, 60_000L, false))
    }

    @Test
    fun retriesStartupTransportFailuresButRespectsAuthenticationAndRateLimits() {
        assertTrue(RouteProbePresentation.shouldRetryHomeDownload(SocketException("reset")))
        assertTrue(RouteProbePresentation.shouldRetryHomeDownload(IOException("HTTP 503")))
        assertFalse(RouteProbePresentation.shouldRetryHomeDownload(IOException("HTTP 401")))
        assertFalse(RouteProbePresentation.shouldRetryHomeDownload(IOException("HTTP 429")))
    }

    @Test
    fun missingFirstLatencyOrSpeedRetriesWithoutWaitingAMinute() {
        assertEquals(5_000L, HomeMetricPresentation.retryDelayMillis(1))
    }

    @Test
    fun eachMetricStartsOnlyWhenMissingOrForcedAndRetriesAfterFailure() {
        assertEquals(true, HomeMetricPresentation.shouldRefresh(false, false, false, 0, 100, 5_000))
        assertEquals(false, HomeMetricPresentation.shouldRefresh(true, false, false, 0, 100, 5_000))
        assertEquals(false, HomeMetricPresentation.shouldRefresh(false, true, true, 0, 100, 5_000))
        assertEquals(false, HomeMetricPresentation.shouldRefresh(false, false, false, 100, 5_099, 5_000))
        assertEquals(true, HomeMetricPresentation.shouldRefresh(false, false, false, 100, 5_100, 5_000))
        assertEquals(true, HomeMetricPresentation.shouldRefresh(true, false, true, 100, 101, 5_000))
    }

    @Test
    fun repeatedFailuresBackOffAndSuccessfulSamplesStopAutomaticTraffic() {
        assertEquals(15_000L, HomeMetricPresentation.retryDelayMillis(2))
        assertEquals(60_000L, HomeMetricPresentation.retryDelayMillis(3))
        assertEquals(60_000L, HomeMetricPresentation.retryDelayMillis(100))
        assertFalse(HomeMetricPresentation.shouldRefresh(true, false, false, 1, 120_000, 5_000))
    }

    @Test
    fun refreshAndFailureKeepTheSuccessfulCurrentConnectionValues() {
        assertEquals("42\u00A0мс", HomeMetricPresentation.latencyLabel(42L, false, false, false))
        assertEquals("42\u00A0мс", HomeMetricPresentation.latencyLabel(42L, false, true, false))
        assertEquals("20.0\u00A0Mbps", HomeMetricPresentation.speedLabel(2_500_000L, false, false, false, true))
        assertEquals("20.0\u00A0Mbps", HomeMetricPresentation.speedLabel(2_500_000L, false, false, true, true))
        assertEquals("—", HomeMetricPresentation.latencyLabel(null, false, false, true))
        assertEquals("нет ответа", HomeMetricPresentation.latencyLabel(null, false, true, false))
        assertEquals("недоступна", HomeMetricPresentation.speedLabel(null, false, false, true, false))
        assertEquals("vpn bypassed", HomeMetricPresentation.speedLabel(2_500_000L, true, false, false, true))
        assertEquals("sign in", HomeMetricPresentation.speedLabel(2_500_000L, false, true, false, true))
    }

    @Test
    fun speedStateKeepsTheHttpsResponseTimeThatWasAlreadyMeasured() {
        assertEquals(
            "Отклик: 500 мс · Скорость: —",
            RouteProbePresentation.speedProgress("500 мс", english = false),
        )
        assertEquals(
            "Response: 500 ms · Speed: —",
            RouteProbePresentation.speedProgress("500 ms", english = true),
        )
    }

    @Test
    fun speedStateCanStartBeforeResponseTimeHasArrived() {
        assertEquals("Отклик: — · Скорость: —", RouteProbePresentation.speedProgress(null, english = false))
    }

    @Test
    fun timeoutIsReportedAsAUsefulCauseInsteadOfUnavailable() {
        assertEquals("сервер не ответил вовремя", RouteProbePresentation.failure(SocketTimeoutException(), english = false))
    }

    @Test
    fun expiredTelegramSessionIsExplainedForSpeedFailures() {
        assertEquals(
            "Обновите вход через Telegram для замера скорости",
            RouteProbePresentation.failure(IOException("Сервер скорости ответил HTTP 401"), english = false),
        )
    }

    @Test
    fun speedProgressShowsLiveThroughputWithoutDroppingLatency() {
        assertEquals(
            "Response: 500 ms · Speed: ↓ 8.0\u00A0Mbps",
            RouteProbePresentation.speedProgress("500 ms", english = true, bytesPerSecond = 1_000_000L),
        )
    }

    @Test
    fun reportsExplicitRouteFailureMessages() {
        assertEquals("маршрут не ответил", RouteProbePresentation.failureMessage("маршрут не ответил", english = false))
        assertEquals("route did not respond", RouteProbePresentation.failureMessage("маршрут не ответил", english = true))
        assertEquals("сбой запуска проверки", RouteProbePresentation.failureMessage("Не удалось запустить диагностику", english = false))
        assertEquals("failed to start probe", RouteProbePresentation.failureMessage("Не удалось запустить диагностику", english = true))
    }

    @Test
    fun homeMetricKeyChangesWhenRouteSessionConfigAutoPathOrConnectionChanges() {
        val base = HomeRouteMetricKey("auto", "session-a", "tag-a", "de", "outbound-de-1", 1L)
        assertEquals(base, base.copy())
        assertEquals(false, base == base.copy(routeId = "nl"))
        assertEquals(false, base == base.copy(sessionToken = "session-b"))
        assertEquals(false, base == base.copy(configTag = "tag-b"))
        assertEquals(false, base == base.copy(activeAutoRouteKey = "nl"))
        assertEquals(false, base == base.copy(activeAutoOutboundTag = "outbound-de-2"))
        assertEquals(false, base == base.copy(connectionGeneration = 2L))
    }

    @Test
    fun importedProfilesExplainMissingSpeedAuthorizationOnlyWhenConnected() {
        val imported = HomeRouteMetricKey("auto", null, "tag-a", "de", "outbound-de-1", 1L)
        assertEquals(true, HomeMetricPresentation.speedNeedsLogin(true, imported))
        assertEquals(false, HomeMetricPresentation.speedNeedsLogin(false, imported))
        assertEquals(false, HomeMetricPresentation.speedNeedsLogin(true, imported.copy(sessionToken = "session-a")))
        assertEquals(false, HomeMetricPresentation.speedNeedsLogin(true, null))
    }

    @Test
    fun homeMetricValueIsVisibleOnlyForTheFreshConnectedRouteContext() {
        val current = HomeRouteMetricKey("auto", "session-a", "tag-a", "de", "outbound-de-1", 3L)
        assertEquals(42L, HomeMetricPresentation.value(true, current, current, 42L))
        assertNull(HomeMetricPresentation.value(false, current, current, 42L))
        assertNull(HomeMetricPresentation.value(true, current, current.copy(activeAutoOutboundTag = "outbound-de-2"), 42L))
        assertNull(HomeMetricPresentation.value(true, current, current.copy(connectionGeneration = 2L), 42L))
    }

    @Test
    fun splitTunnelBypassLabelIsClearInBothLanguages() {
        assertEquals("в обход vpn", HomeMetricPresentation.bypassLabel(english = false))
        assertEquals("vpn bypassed", HomeMetricPresentation.bypassLabel(english = true))
    }

    @Test
    fun staleHomeMeasurementsAreMarkedWithoutChangingFreshValues() {
        assertEquals("42 мс · устар.", HomeMetricPresentation.markStale("42 мс", true, false))
        assertEquals("42 ms · stale", HomeMetricPresentation.markStale("42 ms", true, true))
        assertEquals("42 ms", HomeMetricPresentation.markStale("42 ms", false, true))
    }

    @Test
    fun onlyTheCurrentLatencyRequestCanReleaseItsInFlightState() {
        assertEquals(true, HomeMetricPresentation.ownsRequest(requestGeneration = 7, currentGeneration = 7))
        assertEquals(false, HomeMetricPresentation.ownsRequest(requestGeneration = 6, currentGeneration = 7))
    }
}
