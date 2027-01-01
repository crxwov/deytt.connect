package space.deytt.connect

import android.app.Application
import android.content.Context

internal enum class InterfaceStyle {
    CLASSIC, MATERIAL;

    val supportsLightScheme: Boolean get() = this == MATERIAL

    fun save(context: Context) {
        context.getSharedPreferences("profile_settings", Context.MODE_PRIVATE)
            .edit().putString("interface_style", name).apply()
        DeyttUi.style = this
    }

    companion object {
        fun restore(name: String?) = when (name) {
            "SIGNAL" -> MATERIAL
            else -> entries.firstOrNull { it.name == name } ?: CLASSIC
        }
    }
}

class ConnectApplication : Application() {
    override fun onCreate() {
        super.onCreate()
        val prefs = getSharedPreferences("profile_settings", MODE_PRIVATE)
        DeyttUi.style = InterfaceStyle.restore(prefs.getString("interface_style", null))
        DeyttUi.materialDark = prefs.getBoolean("material_dark", false)
    }
}
