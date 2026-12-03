package space.deytt.connect

import org.junit.Assert.*
import org.junit.Test

class YouTubeMediaProbeTest {
    @Test fun extractsOnlyDirectGoogleVideoMediaUrls() {
        fun page(url: String) = """
            {"streamingData":{"formats":[{"mimeType":"video/mp4","url":"$url"}]}}
        """.trimIndent()
        val video = "https://rr1---sn-test.googlevideo.com/videoplayback?sig=example"
        assertEquals(video, YouTubeMediaProbe.mediaUrl(page(video))?.toString())
        assertNull(YouTubeMediaProbe.mediaUrl(page("https://redirector.googlevideo.com/")))
        assertNull(YouTubeMediaProbe.mediaUrl(page("https://rr1.googlevideo.com.invalid/videoplayback")))
        assertNull(YouTubeMediaProbe.mediaUrl(page("https://rr1.googlevideo.com:8443/videoplayback")))
        assertNull(YouTubeMediaProbe.mediaUrl(page("https://name@rr1.googlevideo.com/videoplayback")))
        assertNull(YouTubeMediaProbe.mediaUrl("{\"playabilityStatus\":{\"status\":\"LOGIN_REQUIRED\"}}"))
    }

    @Test fun requiresMediaHeaderAndEnoughBytes() {
        val video = ByteArray(YouTubeMediaProbe.MEDIA_BYTES)
        "ftyp".toByteArray().copyInto(video, destinationOffset = 4)
        assertTrue(YouTubeMediaProbe.isVideoChunk(video))
        assertFalse(YouTubeMediaProbe.isVideoChunk(video.copyOf(video.size - 1)))
        assertFalse(YouTubeMediaProbe.isVideoChunk(ByteArray(video.size)))
    }
}
