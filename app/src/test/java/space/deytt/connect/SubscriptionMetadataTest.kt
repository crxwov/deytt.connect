package space.deytt.connect

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class SubscriptionMetadataTest {
    @Test
    fun parsesStandardSubscriptionUserinfo() {
        val metadata = SubscriptionMetadata.parse(
            "deytt · @user",
            "upload=1024; download=2048; total=0; expire=1893456000",
        )

        assertEquals("deytt · @user", metadata.title)
        assertEquals(3072L, metadata.usedBytes)
        assertEquals(0L, metadata.totalBytes)
        assertEquals(1893456000L, metadata.expiresAtSeconds)
    }

    @Test
    fun ignoresMalformedOptionalFields() {
        val metadata = SubscriptionMetadata.parse(null, "upload=nope; download=-2")

        assertEquals("deytt", metadata.title)
        assertEquals(0L, metadata.usedBytes)
        assertNull(metadata.expiresAtSeconds)
        assertNull(metadata.lteUsedBytes)
        assertNull(metadata.lteLimitBytes)
    }

    @Test
    fun parsesLteQuotaFromBase64AnnounceHeader() {
        val announce50 = "base64:" + java.util.Base64.getEncoder().encodeToString(
            "deytt./ultra • устройства 1/∞\nбелые списки LTE: 2.41/50 ГБ в месяц".toByteArray(Charsets.UTF_8),
        )
        val paid = SubscriptionMetadata.parse("deytt · @user", "upload=0; download=0", announce50)
        assertEquals(2_410_000_000L, paid.lteUsedBytes)
        assertEquals(50_000_000_000L, paid.lteLimitBytes)

        val announceTrial = "base64:" + java.util.Base64.getEncoder().encodeToString(
            "deytt./trial • устройства 1/1\nбелые списки LTE: 0.25/1 ГБ в месяц".toByteArray(Charsets.UTF_8),
        )
        val trial = SubscriptionMetadata.parse("deytt · @user", "upload=0; download=0", announceTrial)
        assertEquals(250_000_000L, trial.lteUsedBytes)
        assertEquals(1_000_000_000L, trial.lteLimitBytes)
    }
}
