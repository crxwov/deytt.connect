package space.deytt.connect

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class VpnRecoveryReceiverTest {
    @Test fun stopsAutoRecoveryAfterMaxAttemptsInsideWindow() {
        val start = 1_000_000L
        assertEquals(start to 1, VpnRecoveryReceiver.nextRecoveryWindow(0L, 0, start))
        assertEquals(start to 2, VpnRecoveryReceiver.nextRecoveryWindow(start, 1, start + 60_000L))
        assertEquals(start to 3, VpnRecoveryReceiver.nextRecoveryWindow(start, 2, start + 120_000L))
        assertNull(VpnRecoveryReceiver.nextRecoveryWindow(start, 3, start + 180_000L))
    }

    @Test fun resetsRecoveryWindowAfterExpiry() {
        val start = 1_000_000L
        val later = start + VpnRecoveryReceiver.RECOVERY_WINDOW_MS
        assertEquals(later to 1, VpnRecoveryReceiver.nextRecoveryWindow(start, 3, later))
    }
}
