package space.deytt.connect

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit

class L3apTunnelLifecycleTest {
    @Test
    fun cancelPendingStartUnblocksWaitingLatchImmediately() {
        val waitingLatch = CountDownLatch(1)
        val startedWaiting = CountDownLatch(1)
        val unblocked = CountDownLatch(1)
        val executor = Executors.newSingleThreadExecutor()

        L3apTunnelController.registerPendingStart(waitingLatch)
        try {
            assertFalse(L3apTunnelController.isPendingStartCancelled())
            executor.execute {
                startedWaiting.countDown()
                if (waitingLatch.await(20, TimeUnit.SECONDS)) {
                    unblocked.countDown()
                }
            }
            assertTrue(startedWaiting.await(2, TimeUnit.SECONDS))

            val cancelAtNanos = System.nanoTime()
            L3apTunnelController.cancelPendingStart()

            assertTrue(unblocked.await(2, TimeUnit.SECONDS))
            val elapsedMillis = TimeUnit.NANOSECONDS.toMillis(System.nanoTime() - cancelAtNanos)
            assertTrue("Expected immediate unblock, took ${elapsedMillis}ms", elapsedMillis < 2_000L)
            assertTrue(L3apTunnelController.isPendingStartCancelled())
        } finally {
            L3apTunnelController.clearPendingStart(waitingLatch)
            executor.shutdownNow()
        }
    }
}
