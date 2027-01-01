package space.deytt.connect

import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.ServiceConnection
import android.os.Binder
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.os.Parcel
import android.os.ParcelFileDescriptor
import android.os.ResultReceiver
import android.util.Log
import space.deytt.l3ap.L3apProxyBackend
import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean

/** Runs embedded libl3ap_jni.so in its own process so its Go runtime never collides with libbox. */
internal object L3apTunnelController {
    private const val ACTION_START = "space.deytt.connect.action.L3AP_START"
    private const val ACTION_STOP = "space.deytt.connect.action.L3AP_STOP"
    private const val ACTION_REPROBE = "space.deytt.connect.action.L3AP_REPROBE"
    private const val ACTION_PROBE_START = "space.deytt.connect.action.L3AP_PROBE_START"
    private const val ACTION_PROBE_STOP = "space.deytt.connect.action.L3AP_PROBE_STOP"
    private const val EXTRA_PROFILE = "l3ap_profile"
    private const val EXTRA_USER = "l3ap_user"
    private const val EXTRA_PASS = "l3ap_pass"
    private const val EXTRA_SESSION_ID = "l3ap_session_id"
    private const val EXTRA_BINDER_BUNDLE = "l3ap_binder_bundle"
    private const val EXTRA_RESULT = "result"
    const val TRANSACT_PROTECT_FD = IBinder.FIRST_CALL_TRANSACTION + 1

    private val startLock = Any()
    private var pendingStartLatch: CountDownLatch? = null
    private val pendingStartCancelled = AtomicBoolean(false)

    fun cancelPendingStart() {
        val latch = synchronized(startLock) {
            pendingStartCancelled.set(true)
            pendingStartLatch
        }
        latch?.countDown()
    }

    internal fun registerPendingStart(latch: CountDownLatch) {
        synchronized(startLock) {
            pendingStartCancelled.set(false)
            pendingStartLatch = latch
        }
    }

    internal fun clearPendingStart(latch: CountDownLatch) {
        synchronized(startLock) {
            if (pendingStartLatch === latch) pendingStartLatch = null
        }
    }

    internal fun isPendingStartCancelled(): Boolean =
        synchronized(startLock) { pendingStartCancelled.get() }

    fun start(context: Context, profileJson: String, username: String, password: String, protector: IBinder): Int =
        startInternal(context, ACTION_START, null, profileJson, username, password, protector)

    fun startProbe(
        context: Context,
        sessionId: String,
        profileJson: String,
        username: String,
        password: String,
        protector: IBinder,
    ): Int = startInternal(context, ACTION_PROBE_START, sessionId, profileJson, username, password, protector)

    private fun startInternal(
        context: Context,
        action: String,
        sessionId: String?,
        profileJson: String,
        username: String,
        password: String,
        protector: IBinder,
    ): Int {
        val latch = CountDownLatch(1)
        var failure: String? = null
        var boundPort = 0
        val receiver = object : ResultReceiver(Handler(Looper.getMainLooper())) {
            override fun onReceiveResult(resultCode: Int, resultData: Bundle?) {
                if (resultCode == 1) {
                    boundPort = resultData?.getInt("port") ?: 0
                    if (boundPort <= 0) failure = "l3ap SOCKS5 listener unavailable"
                } else {
                    failure = resultData?.getString("error") ?: "Не удалось запустить l3ap/2"
                }
                latch.countDown()
            }
        }
        val req = intent(context)
            .setAction(action)
            .putExtra(EXTRA_PROFILE, profileJson)
            .putExtra(EXTRA_USER, username)
            .putExtra(EXTRA_PASS, password)
            .putExtra(EXTRA_BINDER_BUNDLE, Bundle().apply { putBinder("protector", protector) })
            .putExtra(EXTRA_RESULT, receiver)
        if (!sessionId.isNullOrBlank()) req.putExtra(EXTRA_SESSION_ID, sessionId)
        registerPendingStart(latch)
        try {
            context.startService(req) ?: throw IllegalStateException("Не удалось запустить процесс l3ap/2")
            if (isPendingStartCancelled()) {
                if (!sessionId.isNullOrBlank()) stopProbe(context, sessionId) else stop(context)
                throw IllegalStateException("Запуск l3ap/2 отменён")
            }
            val completed = latch.await(20, TimeUnit.SECONDS)
            if (isPendingStartCancelled()) {
                if (!sessionId.isNullOrBlank()) stopProbe(context, sessionId) else stop(context)
                throw IllegalStateException("Запуск l3ap/2 отменён")
            }
            if (!completed) {
                if (!sessionId.isNullOrBlank()) stopProbe(context, sessionId) else stop(context)
                throw IllegalStateException("Запуск l3ap/2 не завершился вовремя")
            }
            failure?.let { throw IllegalStateException(it) }
            return boundPort
        } finally {
            clearPendingStart(latch)
        }
    }

    fun bindForTunnel(context: Context, connection: ServiceConnection): Boolean =
        context.bindService(intent(context), connection, Context.BIND_AUTO_CREATE or Context.BIND_IMPORTANT)

    fun stop(context: Context) {
        runCatching {
            context.startService(intent(context).setAction(ACTION_STOP))
        }
    }

    fun triggerReprobe(context: Context) {
        runCatching {
            context.startService(intent(context).setAction(ACTION_REPROBE))
        }
    }

    fun stopProbe(context: Context, sessionId: String) {
        runCatching {
            context.startService(
                intent(context)
                    .setAction(ACTION_PROBE_STOP)
                    .putExtra(EXTRA_SESSION_ID, sessionId),
            )
        }
    }

    private fun intent(context: Context) = Intent(context, L3apTunnelService::class.java)

    internal fun actions() = ACTION_START to ACTION_STOP
    internal fun reprobeAction() = ACTION_REPROBE
    internal fun probeActions() = ACTION_PROBE_START to ACTION_PROBE_STOP
    internal fun extras() = Triple(EXTRA_PROFILE, EXTRA_USER, EXTRA_PASS) to (EXTRA_BINDER_BUNDLE to EXTRA_RESULT)
    internal fun sessionExtra() = EXTRA_SESSION_ID
}

internal class L3apTunnelService : Service() {
    private val worker = Executors.newCachedThreadPool()
    private val stateLock = Any()
    private var mainGeneration = 0L
    private var activeStarts = 0
    @Volatile private var proxy: L3apProxyBackend? = null
    private val probeProxies = java.util.concurrent.ConcurrentHashMap<String, L3apProxyBackend>()
    private val cancelledProbeSessions = java.util.Collections.newSetFromMap(java.util.concurrent.ConcurrentHashMap<String, Boolean>())

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        val (startAction, stopAction) = L3apTunnelController.actions()
        val (probeStartAction, probeStopAction) = L3apTunnelController.probeActions()
        val (creds, tail) = L3apTunnelController.extras()
        val (binderExtra, resultExtra) = tail
        val (profileExtra, userExtra, passExtra) = creds
        val sessionExtra = L3apTunnelController.sessionExtra()
        when (intent?.action) {
            startAction -> {
                val profile = intent.getStringExtra(profileExtra)
                val username = intent.getStringExtra(userExtra)
                val password = intent.getStringExtra(passExtra)
                val protectorBinder = intent.getBundleExtra(binderExtra)?.getBinder("protector")
                val receiver = readReceiver(intent, resultExtra)
                val myGen = synchronized(stateLock) {
                    activeStarts++
                    ++mainGeneration
                }
                worker.execute {
                    var started: L3apProxyBackend? = null
                    val result = runCatching {
                        stopCore()
                        val backend = startBackend(profile, username, password, protectorBinder)
                        started = backend
                        val accepted = synchronized(stateLock) {
                            if (mainGeneration == myGen) {
                                proxy = backend
                                true
                            } else false
                        }
                        if (!accepted) {
                            runCatching { backend.close() }
                            error("Запуск l3ap/2 отменён")
                        }
                        Log.i("deytt-l3ap", "started port=${backend.port()} stats=${backend.statsJson()}")
                        backend.port()
                    }
                    synchronized(stateLock) { activeStarts-- }
                    sendResult(receiver, result, cleanup = {
                        started?.let { b ->
                            synchronized(stateLock) {
                                if (proxy === b) proxy = null
                            }
                            runCatching { b.close() }
                        }
                        stopIfIdle(startId)
                    })
                }
            }
            probeStartAction -> {
                val sessionId = intent.getStringExtra(sessionExtra).orEmpty()
                val profile = intent.getStringExtra(profileExtra)
                val username = intent.getStringExtra(userExtra)
                val password = intent.getStringExtra(passExtra)
                val protectorBinder = intent.getBundleExtra(binderExtra)?.getBinder("protector")
                val receiver = readReceiver(intent, resultExtra)
                synchronized(stateLock) {
                    activeStarts++
                    if (sessionId.isNotBlank()) cancelledProbeSessions.remove(sessionId)
                }
                worker.execute {
                    var started: L3apProxyBackend? = null
                    val result = runCatching {
                        require(sessionId.isNotBlank()) { "Пустой sessionId пробы l3ap/2" }
                        probeProxies.remove(sessionId)?.let { old -> runCatching { old.close() } }
                        val backend = startBackend(profile, username, password, protectorBinder)
                        started = backend
                        val accepted = synchronized(stateLock) {
                            if (cancelledProbeSessions.remove(sessionId)) {
                                false
                            } else {
                                probeProxies[sessionId] = backend
                                true
                            }
                        }
                        if (!accepted) {
                            runCatching { backend.close() }
                            error("Проба l3ap/2 отменена")
                        }
                        backend.port()
                    }
                    synchronized(stateLock) { activeStarts-- }
                    sendResult(receiver, result, cleanup = {
                        if (sessionId.isNotBlank()) {
                            synchronized(stateLock) {
                                val current = probeProxies[sessionId]
                                if (current === started) probeProxies.remove(sessionId)
                            }
                        }
                        started?.let { b -> runCatching { b.close() } }
                        stopIfIdle(startId)
                    })
                }
            }
            probeStopAction -> {
                val sessionId = intent.getStringExtra(sessionExtra).orEmpty()
                val toClose = synchronized(stateLock) {
                    if (sessionId.isNotBlank()) {
                        cancelledProbeSessions.add(sessionId)
                        probeProxies.remove(sessionId)
                    } else null
                }
                worker.execute {
                    toClose?.let { runCatching { it.close() } }
                    stopIfIdle(startId)
                }
            }
            stopAction -> {
                synchronized(stateLock) { mainGeneration++ }
                worker.execute {
                    stopCore()
                    stopIfIdle(startId)
                }
            }
            L3apTunnelController.reprobeAction() -> {
                worker.execute {
                    proxy?.let { backend ->
                        runCatching { backend.triggerReprobe() }
                        Log.i("deytt-l3ap", "reprobe triggered on network change")
                    }
                    stopIfIdle(startId)
                }
            }
            else -> stopIfIdle(startId)
        }
        return START_NOT_STICKY
    }

    private fun startBackend(
        profile: String?,
        username: String?,
        password: String?,
        protectorBinder: IBinder?,
    ): L3apProxyBackend {
        val binder = checkNotNull(protectorBinder) { "Нет protector binder для l3ap/2" }
        return L3apProxyBackend.start(
            profile ?: error("Пустой профиль l3ap/2"),
            username ?: error("Пустой логин SOCKS5"),
            password ?: error("Пустой пароль SOCKS5"),
        ) { fd ->
            runCatching {
                ParcelFileDescriptor.fromFd(fd).use { dup ->
                    val data = Parcel.obtain()
                    val reply = Parcel.obtain()
                    try {
                        data.writeFileDescriptor(dup.fileDescriptor)
                        binder.transact(L3apTunnelController.TRANSACT_PROTECT_FD, data, reply, 0) &&
                            reply.readInt() == 1
                    } finally {
                        data.recycle()
                        reply.recycle()
                    }
                }
            }.getOrDefault(false)
        }
    }

    private fun sendResult(receiver: ResultReceiver?, result: Result<Int>, cleanup: () -> Unit) {
        if (result.isSuccess) {
            receiver?.send(1, Bundle().apply { putInt("port", result.getOrThrow()) })
        } else {
            cleanup()
            receiver?.send(0, Bundle().apply { putString("error", result.exceptionOrNull()?.message) })
        }
    }

    private fun stopIfIdle(startId: Int) {
        synchronized(stateLock) {
            if (proxy == null && probeProxies.isEmpty() && activeStarts == 0) stopSelf(startId)
        }
    }

    private fun readReceiver(intent: Intent, key: String): ResultReceiver? {
        @Suppress("DEPRECATION")
        return if (Build.VERSION.SDK_INT >= 33) intent.getParcelableExtra(key, ResultReceiver::class.java)
        else intent.getParcelableExtra(key)
    }

    @Synchronized
    private fun stopCore() {
        proxy?.let { p ->
            runCatching { Log.i("deytt-l3ap", "stopping stats=${p.statsJson()}") }
            runCatching { p.close() }
        }
        proxy = null
    }

    override fun onDestroy() {
        runCatching { stopCore() }
        probeProxies.values.forEach { old -> runCatching { old.close() } }
        probeProxies.clear()
        worker.shutdownNow()
        super.onDestroy()
    }

    override fun onBind(intent: Intent?): IBinder = Binder()
}
