package com.dexium.app

import android.content.Context
import android.content.SharedPreferences
import android.os.Build
import android.provider.Settings
import com.dexium.engine.EngineConfig
import com.dexium.protocol.Crypto

/** A PC this phone has paired with. The key authenticates later sessions. */
data class PairedPc(val id: String, val name: String, val key: String, val host: String, val port: Int)

/** App settings and paired PCs (SharedPreferences). Setting keys match EngineConfig. */
class AppSettings(context: Context) {
    private val prefs: SharedPreferences = context.getSharedPreferences("dexium", Context.MODE_PRIVATE)
    private val appContext = context.applicationContext

    val phoneId: String
        get() = prefs.getString("phoneId", null) ?: Crypto.hex(Crypto.random(16)).also { prefs.edit().putString("phoneId", it).apply() }

    val phoneName: String
        get() = Settings.Global.getString(appContext.contentResolver, "device_name")?.takeIf { it.isNotBlank() } ?: Build.MODEL

    fun get(key: String): String = prefs.getString("set.$key", null) ?: DEFAULTS[key] ?: ""
    fun set(key: String, value: String) = prefs.edit().putString("set.$key", value).apply()

    /** All engine settings as strings (for the Bundle and the settings provider). */
    fun engineSettings(): Map<String, String> = EngineConfig.SETTING_KEYS.associateWith { get(it) }

    fun pairedPcs(): List<PairedPc> = prefs.getStringSet("pcs", emptySet())!!.mapNotNull { id ->
        val name = prefs.getString("pc.$id.name", null) ?: return@mapNotNull null
        val key = prefs.getString("pc.$id.key", null) ?: return@mapNotNull null
        PairedPc(id, name, key, prefs.getString("pc.$id.host", "") ?: "", prefs.getInt("pc.$id.port", 27183))
    }.sortedBy { it.name.lowercase() }

    fun savePc(pc: PairedPc) {
        val ids = prefs.getStringSet("pcs", emptySet())!!.toMutableSet().apply { add(pc.id) }
        prefs.edit().putStringSet("pcs", ids)
            .putString("pc.${pc.id}.name", pc.name).putString("pc.${pc.id}.key", pc.key)
            .putString("pc.${pc.id}.host", pc.host).putInt("pc.${pc.id}.port", pc.port).apply()
    }

    fun updateAddress(id: String, host: String, port: Int) {
        prefs.edit().putString("pc.$id.host", host).putInt("pc.$id.port", port).apply()
    }

    fun forgetPc(id: String) {
        val ids = prefs.getStringSet("pcs", emptySet())!!.toMutableSet().apply { remove(id) }
        prefs.edit().putStringSet("pcs", ids).remove("pc.$id.name").remove("pc.$id.key").remove("pc.$id.host").remove("pc.$id.port").apply()
    }

    companion object {
        val DEFAULTS = mapOf(
            "resolution" to "pc", "dpi" to "0", "maxFps" to "60", "codec" to "auto", "bitrateMbps" to "0",
            "audio" to "true", "audioCodec" to "opus", "keyboard" to "uhid", "screenOff" to "true",
            "desktopSettings" to "true", "displayStrategy" to "virtual", "systemDecorations" to "true", "launcher" to "",
        )
    }
}
