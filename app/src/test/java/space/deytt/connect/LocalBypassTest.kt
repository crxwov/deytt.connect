package space.deytt.connect

import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class LocalBypassTest {
    @Test fun redirectorResponseCannotConfirmVideoPlayback() {
        val noVideo = LocalStrategyResult("split", "complete", listOf(
            LocalResourceResult("youtube", true, 20, null, 200, "ok"),
            LocalResourceResult("youtube video redirect", true, 20, null, 404, "ok"),
        ))
        assertFalse(noVideo.youtubeReachable)
        assertNull(LocalStrategyProbe.recommend(listOf(noVideo), noVideo.strategy))
    }

    @Test fun everyStrategyHasYouTubeRulesBeforeSelectingItsRegularRules() {
        for ((name, args) in LocalBypassProfile.strategies) {
            val fallback = args.indexOf("--auto=none")
            assertTrue(name, fallback > 0)
            assertEquals("--hosts", args.first())
            assertTrue(name, args[1].startsWith(":youtube.com googlevideo.com "))
            assertTrue(name, args.size > fallback + 1)
        }
        assertTrue(LocalBypassProfile.strategies.getValue("youtube-oob-record").contains("-r-5+se"))
        assertTrue(LocalBypassProfile.strategies.getValue(LocalBypassProfile.DEFAULT_STRATEGY).contains("-r-5+se"))
        assertTrue(LocalBypassProfile.strategies.getValue("youtube-disoob").contains("-q1+s"))
    }
    @Test fun quickProbeChecksOnlyTheRequiredHosts() {
        assertEquals(listOf("www.youtube.com", "discord.com", "www.cloudflare.com"),
            LocalStrategyProbe.targets.map { it.second })
        assertTrue(LocalStrategyProbe.YOUTUBE_VIDEO in LocalStrategyProbe.detailNames)
    }

    @Test fun youtubeWebsiteAndVideoAccessOutrankDiscordAndFastControls() {
        fun result(strategy: String, vararg names: String) = LocalStrategyResult(strategy, "complete",
            names.map { LocalResourceResult(it, true, 10, null) })
        val websiteAndDiscord = result("split", "youtube", "discord", "cloudflare")
        val video = result("yt-record", "youtube", LocalStrategyProbe.YOUTUBE_VIDEO)
        assertEquals("yt-record", LocalStrategyProbe.recommend(listOf(websiteAndDiscord, video), "split"))
    }

    @Test fun httpErrorCountsAsResponseButNotAsAvailabilityOrAverage() {
        val result = LocalStrategyResult("split", "complete", listOf(
            LocalResourceResult("youtube", true, 40, null, 200),
            LocalResourceResult("discord", true, 80, null, 204),
            LocalResourceResult("gstatic", false, 500, "http 403", 403),
            LocalResourceResult("cloudflare", false, null, "timeout"),
        ))
        assertEquals(3, result.httpResponses)
        assertEquals(2, result.successes)
        assertEquals(60L, result.responseTime)
    }
    @Test fun activeSubscriptionRequiredAtStartAndMeasure() {
        assertTrue(LocalBypassProfile.hasActiveSubscription(true, 101, 100))
        assertFalse(LocalBypassProfile.hasActiveSubscription(false, 101, 100))
        assertFalse(LocalBypassProfile.hasActiveSubscription(true, null, 100))
        assertFalse(LocalBypassProfile.hasActiveSubscription(true, 100, 100))
        assertFalse(LocalBypassProfile.hasActiveSubscription(true, 99, 100))
    }
    @Test fun authenticatedAccountResolvesMissingExpiryWithoutGrantingInactiveAccess() {
        assertTrue(LocalBypassProfile.hasActiveSubscription(true, null, 100, accountActive = true))
        assertFalse(LocalBypassProfile.hasActiveSubscription(true, null, 100, accountActive = false))
        assertFalse(LocalBypassProfile.hasActiveSubscription(false, null, 100, accountActive = true))
        assertFalse(LocalBypassProfile.hasActiveSubscription(true, 101, 100, accountActive = false))
    }
    @Test fun blockedServicesTakePriorityOverControlSites() {
        val controls = LocalStrategyResult("split", "complete", listOf("google", "gstatic", "cloudflare").map {
            LocalResourceResult(it, true, 10, null)
        })
        val service = LocalStrategyResult("disorder", "complete", listOf(LocalResourceResult("discord", true, 100, null)))
        assertEquals("disorder", LocalStrategyProbe.recommend(listOf(controls, service), "split"))
        assertNull(LocalStrategyProbe.recommend(listOf(controls), "split"))
        val assets = LocalStrategyResult("fake", "complete", listOf("youtube image", "youtube short", "discord cdn").map {
            LocalResourceResult(it, true, 10, null)
        })
        assertEquals("disorder", LocalStrategyProbe.recommend(listOf(assets, service), "fake"))
        assertNull(LocalStrategyProbe.recommend(listOf(assets), "fake"))
    }
    @Test fun resourceUpdatesAreVisibleBeforeStrategyCompletes() {
        LocalStrategyProbe.prepare()
        LocalStrategyProbe.row(LocalStrategyResult("split", "running", emptyList()))
        LocalStrategyProbe.resource("split", LocalResourceResult("youtube", true, 50, null))
        assertEquals(1, LocalStrategyProbe.results.single().successes)
        assertEquals("running", LocalStrategyProbe.results.single().state)
        assertNull(LocalStrategyProbe.recommend(LocalStrategyProbe.results, "split"))
        LocalStrategyProbe.finish(false)
    }
    @Test fun profileContainsOnlyLoopbackSocksAndPhysicalDns() {
        val profile = JSONObject(LocalBypassProfile.build(1080))
        val outbounds = profile.getJSONArray("outbounds")
        assertEquals(1, outbounds.length())
        assertEquals("socks", outbounds.getJSONObject(0).getString("type"))
        assertEquals("127.0.0.1", outbounds.getJSONObject(0).getString("server"))
        assertEquals("local-byedpi", profile.getJSONObject("route").getString("final"))
        assertFalse(profile.toString().contains("deytt.space"))
        assertFalse(profile.toString().contains("urltest"))
        assertEquals("local", profile.getJSONObject("dns").getJSONArray("servers").getJSONObject(0).getString("type"))
        val quic = profile.getJSONObject("route").getJSONArray("rules").getJSONObject(2)
        assertEquals("reject", quic.getString("action"))
        assertEquals("udp", quic.getString("network"))
        assertEquals(443, quic.getInt("port"))
        assertTrue(quic.getJSONArray("domain_suffix").toString().contains("\"googlevideo.com\""))
    }
    @Test fun recommendationRequiresSuccessAndPrefersCurrentOnTie() {
        fun result(strategy: String, success: Boolean, time: Long) = LocalStrategyResult(strategy, "complete",
            listOf(LocalResourceResult("discord", success, time, null)))
        assertNull(LocalStrategyProbe.recommend(listOf(result("split", false, 1)), "split"))
        assertEquals("split", LocalStrategyProbe.recommend(listOf(result("oob", true, 10), result("split", true, 10)), "split"))
        assertEquals("oob", LocalStrategyProbe.recommend(listOf(result("oob", true, 5), result("split", true, 10)), "split"))
        assertNull(LocalStrategyProbe.recommend(listOf(result("split", true, 1).copy(state = "running")), "split"))
    }
    @Test fun cancelDoesNotApplyPartialResults() {
        LocalStrategyProbe.prepare()
        LocalStrategyProbe.row(LocalStrategyResult("split", "running", emptyList()))
        LocalStrategyProbe.cancel()
        LocalStrategyProbe.finish(true)
        assertFalse(LocalStrategyProbe.completed)
        assertFalse(LocalStrategyProbe.running)
        assertNull(LocalStrategyProbe.recommend(LocalStrategyProbe.results, "split"))
    }
    @Test(expected = IllegalArgumentException::class) fun invalidPortRejected() {
        LocalBypassProfile.build(0)
    }
    @Test fun noServerDnsOrDirectFallback() {
        val profile = LocalBypassProfile.build(1080)
        assertFalse(profile.contains("direct"))
        assertFalse(profile.contains("server_port\":53"))
    }
}
