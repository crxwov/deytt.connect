package space.deytt.connect

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class LocalStrategyPresentationTest {
    @Test
    fun serviceCellsExposeOkFailedUnsupportedCheckingAndPendingStates() {
        assertEquals(LocalStrategyCellState.OK, LocalStrategyPresentation.serviceState(
            result("complete", sample("youtube", "ok"), sample(LocalStrategyProbe.YOUTUBE_VIDEO, "ok")), "youtube"))
        assertEquals(LocalStrategyCellState.FAILED, LocalStrategyPresentation.serviceState(
            result("complete", sample("youtube", "ok"), sample(LocalStrategyProbe.YOUTUBE_VIDEO, "timeout")), "youtube"))
        assertEquals(LocalStrategyCellState.UNVERIFIED, LocalStrategyPresentation.serviceState(
            result("complete", sample("youtube", "ok"), sample(LocalStrategyProbe.YOUTUBE_VIDEO, "unverified")), "youtube"))
        assertEquals(LocalStrategyCellState.FAILED, LocalStrategyPresentation.serviceState(
            result("complete", sample("youtube", "ok"), sample("youtube video redirect", "ok")), "youtube"))
        assertEquals(LocalStrategyCellState.CHECKING, LocalStrategyPresentation.serviceState(
            result("running", sample("youtube", "ok")), "youtube"))
        assertEquals(LocalStrategyCellState.FAILED, LocalStrategyPresentation.serviceState(
            result("complete", sample("youtube", "ssl")), "youtube"))
        assertEquals(LocalStrategyCellState.UNSUPPORTED, LocalStrategyPresentation.serviceState(
            result("complete", sample("youtube", "unsupported")), "youtube"))
        assertEquals(LocalStrategyCellState.CHECKING, LocalStrategyPresentation.serviceState(
            result("running"), "youtube"))
        assertEquals(LocalStrategyCellState.PENDING, LocalStrategyPresentation.serviceState(
            result("pending"), "youtube"))
    }

    @Test
    fun pingUsesAnObservedSampleAndNeverInventsOne() {
        assertNull(LocalStrategyPresentation.pingMillis(result("complete")))
        assertEquals(24L, LocalStrategyPresentation.pingMillis(result("running",
            sample("youtube", "ok", 13L), sample("discord", "ok", 24L))))
        assertEquals(LocalStrategyCellState.CHECKING, LocalStrategyPresentation.pingState(result("running")))
    }

    @Test
    fun checkedCountIncludesCompletedFailuresAndCapsAtTheStrategyTotal() {
        val results = listOf(result("complete"), result("failed"), result("running"))
        assertEquals(2, LocalStrategyPresentation.checkedCount(results, 3))
        assertEquals(1, LocalStrategyPresentation.checkedCount(results, 1))
    }

    private fun sample(name: String, http: String, ping: Long? = null) =
        LocalResourceResult(name, http == "ok", ping, null, http = http)

    private fun result(state: String, vararg resources: LocalResourceResult) =
        LocalStrategyResult("oob", state, resources.toList())
}
