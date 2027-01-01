package space.deytt.connect

import android.content.SharedPreferences
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class OnboardingStateTest {

    private class FakeSharedPreferences : SharedPreferences {
        val data = mutableMapOf<String, Any?>()

        override fun getAll(): MutableMap<String, *> = data.toMutableMap()
        override fun getString(key: String?, defValue: String?): String? =
            data[key] as? String ?: defValue
        override fun getStringSet(key: String?, defValues: MutableSet<String>?): MutableSet<String>? =
            @Suppress("UNCHECKED_CAST") (data[key] as? MutableSet<String> ?: defValues)
        override fun getInt(key: String?, defValue: Int): Int = data[key] as? Int ?: defValue
        override fun getLong(key: String?, defValue: Long): Long = data[key] as? Long ?: defValue
        override fun getFloat(key: String?, defValue: Float): Float = data[key] as? Float ?: defValue
        override fun getBoolean(key: String?, defValue: Boolean): Boolean = data[key] as? Boolean ?: defValue
        override fun contains(key: String?): Boolean = data.containsKey(key)

        override fun edit(): SharedPreferences.Editor = object : SharedPreferences.Editor {
            private val pending = mutableMapOf<String, Any?>()
            private val removals = mutableSetOf<String>()
            private var clearAll = false

            override fun putString(key: String?, value: String?) = apply { if (key != null) pending[key] = value }
            override fun putStringSet(key: String?, values: MutableSet<String>?) = apply { if (key != null) pending[key] = values }
            override fun putInt(key: String?, value: Int) = apply { if (key != null) pending[key] = value }
            override fun putLong(key: String?, value: Long) = apply { if (key != null) pending[key] = value }
            override fun putFloat(key: String?, value: Float) = apply { if (key != null) pending[key] = value }
            override fun putBoolean(key: String?, value: Boolean) = apply { if (key != null) pending[key] = value }
            override fun remove(key: String?) = apply { if (key != null) removals += key }
            override fun clear() = apply { clearAll = true }
            override fun commit(): Boolean {
                apply()
                return true
            }

            override fun apply() {
                if (clearAll) data.clear()
                removals.forEach { data.remove(it) }
                pending.forEach { (k, v) -> if (v == null) data.remove(k) else data[k] = v }
            }
        }

        override fun registerOnSharedPreferenceChangeListener(listener: SharedPreferences.OnSharedPreferenceChangeListener?) = Unit
        override fun unregisterOnSharedPreferenceChangeListener(listener: SharedPreferences.OnSharedPreferenceChangeListener?) = Unit
    }

    @Test
    fun freshInstallDoesNotMigrateAndRunsOnboarding() {
        val prefs = FakeSharedPreferences()
        assertFalse(OnboardingPreferences.ensureMigrated(prefs))
        assertFalse(prefs.getBoolean(OnboardingPreferences.KEY_COMPLETED, false))
    }

    @Test
    fun existingUserWithInterfaceStyleAutoMigratesWithoutResettingStyle() {
        val prefs = FakeSharedPreferences().apply {
            data[OnboardingPreferences.KEY_INTERFACE_STYLE] = "MATERIAL"
            data[OnboardingPreferences.KEY_MATERIAL_DARK] = false
        }
        assertTrue(OnboardingPreferences.ensureMigrated(prefs))
        assertTrue(prefs.getBoolean(OnboardingPreferences.KEY_COMPLETED, false))
        assertEquals(OnboardingPreferences.CURRENT_VERSION, prefs.getInt(OnboardingPreferences.KEY_VERSION, 0))
        assertEquals("MATERIAL", prefs.getString(OnboardingPreferences.KEY_INTERFACE_STYLE, null))
        assertFalse(prefs.getBoolean(OnboardingPreferences.KEY_MATERIAL_DARK, true))
    }

    @Test
    fun existingUserWithNetworkLocationConsentAutoMigrates() {
        val prefs = FakeSharedPreferences().apply {
            data[OnboardingPreferences.KEY_NETWORK_LOCATION_ENABLED] = true
        }
        assertTrue(OnboardingPreferences.ensureMigrated(prefs))
        assertTrue(prefs.getBoolean(OnboardingPreferences.KEY_COMPLETED, false))
        assertTrue(prefs.getBoolean(OnboardingPreferences.KEY_NETWORK_LOCATION_ENABLED, false))
    }

    @Test
    fun replayResetClearsOnlyOnboardingFlags() {
        val prefs = FakeSharedPreferences().apply {
            data[OnboardingPreferences.KEY_COMPLETED] = true
            data[OnboardingPreferences.KEY_STEP] = OnboardingStep.FIRST_CONNECTION.name
            data[OnboardingPreferences.KEY_INTERFACE_STYLE] = "CLASSIC"
            data[OnboardingPreferences.KEY_NETWORK_LOCATION_ENABLED] = true
        }
        OnboardingPreferences.resetForReplay(prefs)
        assertFalse(prefs.getBoolean(OnboardingPreferences.KEY_COMPLETED, true))
        assertNull(prefs.getString(OnboardingPreferences.KEY_STEP, null))
        assertEquals("CLASSIC", prefs.getString(OnboardingPreferences.KEY_INTERFACE_STYLE, null))
        assertTrue(prefs.getBoolean(OnboardingPreferences.KEY_NETWORK_LOCATION_ENABLED, false))
    }

    @Test
    fun backNavigationTargetsAreDeterministic() {
        assertEquals(OnboardingStep.LOCATION_PREVIEW, OnboardingStateMachine.backTarget(OnboardingStep.STYLE_SELECTION))
        assertEquals(OnboardingStep.LOCATION_PREVIEW, OnboardingStateMachine.backTarget(OnboardingStep.STYLE_TRANSITION))
        assertEquals(OnboardingStep.STYLE_SELECTION, OnboardingStateMachine.backTarget(OnboardingStep.FIRST_CONNECTION))
        assertEquals(OnboardingStep.STYLE_SELECTION, OnboardingStateMachine.backTarget(OnboardingStep.ERROR))
        assertNull(OnboardingStateMachine.backTarget(OnboardingStep.STARTUP))
        assertNull(OnboardingStateMachine.backTarget(OnboardingStep.WELCOME))
        assertNull(OnboardingStateMachine.backTarget(OnboardingStep.LOCATION_PREVIEW))
        assertNull(OnboardingStateMachine.backTarget(OnboardingStep.CONNECTING))
        assertNull(OnboardingStateMachine.backTarget(OnboardingStep.COMPLETED))
    }

    @Test
    fun restoreStepHandlesInterruptionAndActiveVpn() {
        assertEquals(OnboardingStep.WAITING_VPN_PERMISSION, OnboardingStateMachine.restoreStep(OnboardingStep.WAITING_VPN_PERMISSION, false))
        assertEquals(OnboardingStep.CONNECTED, OnboardingStateMachine.restoreStep(OnboardingStep.WAITING_VPN_PERMISSION, true))
        assertEquals(OnboardingStep.LOCATION_PREVIEW, OnboardingStateMachine.restoreStep(OnboardingStep.WELCOME, false))
        assertEquals(OnboardingStep.STYLE_SELECTION, OnboardingStateMachine.restoreStep(OnboardingStep.STYLE_TRANSITION, false))
        assertEquals(OnboardingStep.FIRST_CONNECTION, OnboardingStateMachine.restoreStep(OnboardingStep.CONNECTING, false))
        assertEquals(OnboardingStep.CONNECTED, OnboardingStateMachine.restoreStep(OnboardingStep.CONNECTING, true))
        assertEquals(OnboardingStep.REVEALING_HOME, OnboardingStateMachine.restoreStep(OnboardingStep.CONNECTED, true))
        assertEquals(OnboardingStep.COMPLETED, OnboardingStateMachine.restoreStep(OnboardingStep.COMPLETED, false))
    }

    @Test
    fun vpnPhaseTransitionsGuardDoubleStartAndErrorRecovery() {
        assertTrue(OnboardingStateMachine.canStartConnect(OnboardingStep.FIRST_CONNECTION))
        assertTrue(OnboardingStateMachine.canStartConnect(OnboardingStep.ERROR))
        assertFalse(OnboardingStateMachine.canStartConnect(OnboardingStep.WAITING_VPN_PERMISSION))
        assertFalse(OnboardingStateMachine.canStartConnect(OnboardingStep.CONNECTING))
        assertFalse(OnboardingStateMachine.canStartConnect(OnboardingStep.CONNECTED))

        assertEquals(OnboardingStep.CONNECTING, OnboardingStateMachine.onVpnPhase(OnboardingStep.WAITING_VPN_PERMISSION, VpnPhase.STARTING))
        assertEquals(OnboardingStep.CONNECTED, OnboardingStateMachine.onVpnPhase(OnboardingStep.CONNECTING, VpnPhase.CONNECTED))
        assertEquals(OnboardingStep.ERROR, OnboardingStateMachine.onVpnPhase(OnboardingStep.CONNECTING, VpnPhase.ERROR))
        assertEquals(OnboardingStep.FIRST_CONNECTION, OnboardingStateMachine.onVpnPhase(OnboardingStep.CONNECTING, VpnPhase.IDLE))
        assertEquals(OnboardingStep.CONNECTED, OnboardingStateMachine.onVpnPhase(OnboardingStep.FIRST_CONNECTION, VpnPhase.CONNECTED))
    }
}
