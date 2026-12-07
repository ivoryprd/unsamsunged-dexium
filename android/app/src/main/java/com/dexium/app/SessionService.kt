package com.dexium.app

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.ServiceConnection
import android.content.pm.ServiceInfo
import android.os.Bundle
import android.os.IBinder
import com.dexium.engine.Engine
import com.dexium.engine.EngineService
import com.dexium.engine.IEngine
import com.dexium.engine.IEngineCallback
import com.dexium.protocol.Crypto
import com.dexium.protocol.Protocol
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import rikka.shizuku.Shizuku

/** What the UI shows about the current session. */
data class SessionState(val state: Int = Engine.STATE_STOPPED, val message: String = "", val pcName: String = "")

/**
 * Keeps a wireless DeX session alive: a foreground service that runs the engine through Shizuku
 * (as the shell user) and shows a notification with a Stop button.
 */
class SessionService : Service() {
    companion object {
        private const val CHANNEL = "session"
        private const val ACTION_START = "start"
        private const val ACTION_STOP = "stop"
        private val _state = MutableStateFlow(SessionState())
        val state: StateFlow<SessionState> = _state

        fun start(context: Context, pc: PairedPc) {
            context.startForegroundService(Intent(context, SessionService::class.java).setAction(ACTION_START).putExtra("pc", pc.id))
        }

        fun stop(context: Context) {
            context.startService(Intent(context, SessionService::class.java).setAction(ACTION_STOP))
        }
    }

    private var engine: IEngine? = null
    private var pending: Bundle? = null
    private var pcName = ""

    private val serviceArgs by lazy {
        Shizuku.UserServiceArgs(ComponentName(packageName, EngineService::class.java.name))
            .daemon(false).processNameSuffix("engine").debuggable(BuildConfig.DEBUG).version(BuildConfig.VERSION_CODE)
    }

    private val callback = object : IEngineCallback.Stub() {
        override fun onState(state: Int, message: String?) {
            // Keep a failure's message when the final "stopped" follows it.
            if (state == Engine.STATE_STOPPED && _state.value.state == Engine.STATE_FAILED) {
                stopSelf()
                return
            }
            _state.value = SessionState(state, message ?: "", pcName)
            updateNotification()
            if (state == Engine.STATE_STOPPED) stopSelf()
        }
    }

    private val connection = object : ServiceConnection {
        override fun onServiceConnected(name: ComponentName?, binder: IBinder?) {
            val e = IEngine.Stub.asInterface(binder)
            engine = e
            pending?.let { runCatching { e.start(it, callback) }.onFailure { fail(it.message ?: "engine error") } }
            pending = null
        }

        override fun onServiceDisconnected(name: ComponentName?) {
            engine = null
            if (_state.value.state != Engine.STATE_STOPPED) {
                _state.value = SessionState(Engine.STATE_STOPPED, "the engine stopped", pcName)
                stopSelf()
            }
        }
    }

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        when (intent?.action) {
            ACTION_STOP -> {
                runCatching { engine?.stop() }
                _state.value = SessionState(Engine.STATE_STOPPED, "stopped", pcName)
                stopSelf()
            }
            ACTION_START -> {
                val settings = AppSettings(this)
                val pc = settings.pairedPcs().firstOrNull { it.id == intent.getStringExtra("pc") }
                if (pc == null) {
                    stopSelf()
                    return START_NOT_STICKY
                }
                pcName = pc.name
                _state.value = SessionState(Engine.STATE_CONNECTING, "Connecting to ${pc.name}", pc.name)
                startForeground(1, notification(), ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE)
                startEngine(settings, pc)
            }
        }
        return START_NOT_STICKY
    }

    private fun startEngine(settings: AppSettings, pc: PairedPc) {
        if (!Shizuku.pingBinder() || Shizuku.checkSelfPermission() != android.content.pm.PackageManager.PERMISSION_GRANTED) {
            fail("Shizuku isn't running or Dexium isn't allowed to use it")
            return
        }
        val bundle = Bundle().apply {
            putString("host", pc.host)
            putInt("port", pc.port)
            putInt("authMode", Protocol.AUTH_PAIRED)
            putByteArray("psk", Crypto.unhex(pc.key))
            putByteArray("phoneId", Crypto.unhex(settings.phoneId))
            putString("phoneName", settings.phoneName)
            putBoolean("encrypt", true)
            putBoolean("wired", false)
            settings.engineSettings().forEach { (k, v) -> putString(k, v) }
        }
        val e = engine
        if (e != null) {
            runCatching { e.start(bundle, callback) }.onFailure { fail(it.message ?: "engine error") }
        } else {
            pending = bundle
            runCatching { Shizuku.bindUserService(serviceArgs, connection) }.onFailure { fail("cannot start the engine: ${it.message}") }
        }
    }

    private fun fail(message: String) {
        _state.value = SessionState(Engine.STATE_FAILED, message, pcName)
        stopSelf()
    }

    override fun onDestroy() {
        runCatching { engine?.stop() }
        runCatching { Shizuku.unbindUserService(serviceArgs, connection, true) }
        engine = null
        super.onDestroy()
    }

    private fun notification(): Notification {
        val nm = getSystemService(NotificationManager::class.java)
        nm.createNotificationChannel(NotificationChannel(CHANNEL, getString(R.string.channel_session), NotificationManager.IMPORTANCE_LOW))
        val open = PendingIntent.getActivity(this, 0, Intent(this, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE)
        val stop = PendingIntent.getService(this, 1, Intent(this, SessionService::class.java).setAction(ACTION_STOP), PendingIntent.FLAG_IMMUTABLE)
        val s = _state.value
        return Notification.Builder(this, CHANNEL)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle(if (s.state == Engine.STATE_RUNNING) getString(R.string.notif_running, pcName) else getString(R.string.notif_connecting, pcName))
            .setContentText(s.message)
            .setContentIntent(open)
            .setOngoing(true)
            .addAction(Notification.Action.Builder(null, getString(R.string.stop), stop).build())
            .build()
    }

    private fun updateNotification() {
        if (_state.value.state == Engine.STATE_STOPPED) return
        getSystemService(NotificationManager::class.java).notify(1, notification())
    }
}
