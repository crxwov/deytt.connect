package space.deytt.connect

import org.junit.Assert.assertEquals
import org.junit.Test
import space.deytt.connect.AndroidNetworkBridge.RankedNetwork

class AndroidNetworkBridgeTest {
    private val wifi = RankedNetwork("wifi", true, true, 2, false, true)
    private val cellular = RankedNetwork("cell", false, true, 1, true, false)

    @Test
    fun usesTheSystemUplinkDuringHandoffEvenWhenValidationIsBlocked() {
        assertEquals(cellular, listOf(wifi, cellular).maxWithOrNull(AndroidNetworkBridge.networkOrder))
        assertEquals(wifi, listOf(wifi, cellular.copy(notSuspended = false)).maxWithOrNull(AndroidNetworkBridge.networkOrder))
    }

    @Test
    fun prefersWorkingWifiWhenTheSystemDefaultIsTheVpn() {
        val cell = cellular.copy(isSystemDefault = false, validated = true)
        assertEquals(wifi, listOf(wifi, cell).maxWithOrNull(AndroidNetworkBridge.networkOrder))
        assertEquals(cell, listOf(wifi.copy(validated = false), cell).maxWithOrNull(AndroidNetworkBridge.networkOrder))
    }
}
