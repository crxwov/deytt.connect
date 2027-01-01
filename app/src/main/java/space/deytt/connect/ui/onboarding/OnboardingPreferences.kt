package space.deytt.connect

import android.content.Context
import android.content.SharedPreferences
import android.content.res.Configuration
import androidx.core.content.edit

internal object OnboardingPreferences {
    internal const val PREFS_NAME = "profile_settings"
    internal const val KEY_COMPLETED = "onboarding_completed"
    internal const val KEY_VERSION = "onboarding_version"
    internal const val KEY_STEP = "onboarding_step"
    internal const val KEY_INTERFACE_STYLE = "interface_style"
    internal const val KEY_MATERIAL_DARK = "material_dark"
    internal const val KEY_NETWORK_LOCATION_ENABLED = "network_location_enabled"
    internal const val CURRENT_VERSION = 1

    private fun prefs(context: Context): SharedPreferences =
        context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)

    /** Pure migration check suitable for unit tests and runtime startup. */
    fun ensureMigrated(prefs: SharedPreferences): Boolean {
        if (prefs.contains(KEY_COMPLETED)) return false
        val hasExistingUserConfig = prefs.contains(KEY_INTERFACE_STYLE) ||
            prefs.contains(KEY_NETWORK_LOCATION_ENABLED)
        if (hasExistingUserConfig) {
            prefs.edit {
                putBoolean(KEY_COMPLETED, true)
                putInt(KEY_VERSION, CURRENT_VERSION)
                remove(KEY_STEP)
            }
            return true
        }
        return false
    }

    fun shouldRunOnLaunch(context: Context): Boolean {
        val store = prefs(context)
        ensureMigrated(store)
        return !store.getBoolean(KEY_COMPLETED, false)
    }

    fun isCompleted(context: Context): Boolean =
        prefs(context).getBoolean(KEY_COMPLETED, false)

    fun savedStep(context: Context): OnboardingStep? {
        val raw = prefs(context).getString(KEY_STEP, null) ?: return null
        return runCatching { OnboardingStep.valueOf(raw) }.getOrNull()
    }

    fun saveStep(context: Context, step: OnboardingStep) {
        if (!OnboardingStateMachine.isPersistedStep(step)) return
        prefs(context).edit {
            putString(KEY_STEP, step.name)
            putInt(KEY_VERSION, CURRENT_VERSION)
        }
    }

    fun markCompleted(context: Context) {
        prefs(context).edit {
            putBoolean(KEY_COMPLETED, true)
            putInt(KEY_VERSION, CURRENT_VERSION)
            remove(KEY_STEP)
        }
    }

    /** Clears only onboarding progress flags; never touches subscription, account, or routes. */
    fun resetForReplay(prefs: SharedPreferences) {
        prefs.edit {
            putBoolean(KEY_COMPLETED, false)
            putInt(KEY_VERSION, CURRENT_VERSION)
            remove(KEY_STEP)
        }
    }

    fun resetForReplay(context: Context) = resetForReplay(prefs(context))

    fun defaultStyle(context: Context): Pair<InterfaceStyle, Boolean> {
        val store = prefs(context)
        if (store.contains(KEY_INTERFACE_STYLE)) {
            val style = InterfaceStyle.restore(store.getString(KEY_INTERFACE_STYLE, null))
            val dark = if (style.supportsLightScheme) {
                store.getBoolean(KEY_MATERIAL_DARK, isSystemDark(context))
            } else true
            return style to dark
        }
        return InterfaceStyle.MATERIAL to isSystemDark(context)
    }

    fun isSystemDark(context: Context): Boolean {
        val mode = context.resources.configuration.uiMode and Configuration.UI_MODE_NIGHT_MASK
        return mode != Configuration.UI_MODE_NIGHT_NO
    }
}
