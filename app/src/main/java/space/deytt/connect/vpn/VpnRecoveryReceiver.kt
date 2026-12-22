package space.deytt.connect

import android.app.AlarmManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.net.VpnService
import android.os.SystemClock
import android.util.Log
import androidx.core.content.ContextCompat

class VpnRecoveryReceiver : BroadcastReceiver() {
    companion object {
        private const val PREFS = "vpn_recovery"
        private const val KEY_ENABLED = "enabled"
        private const val KEY_WINDOW_START_MS = "window_start_ms"
        private const val KEY_ATTEMPTS = "attempts"
        private const val CHECK_INTERVAL_MS = 900_000L
        internal const val MAX_RECOVERY_ATTEMPTS = 3
        internal const val RECOVERY_WINDOW_MS = 1_800_000L

        internal fun nextRecoveryWindow(windowStartMs: Long, attempts: Int, nowMs: Long): Pair<Long, Int>? {
            if (windowStartMs <= 0L || nowMs < windowStartMs || nowMs - windowStartMs >= RECOVERY_WINDOW_MS) {
                return nowMs to 1
            }
            val nextAttempts = attempts + 1
            return if (nextAttempts > MAX_RECOVERY_ATTEMPTS) null else windowStartMs to nextAttempts
        }

        fun enabled(context: Context): Boolean =
            context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).getBoolean(KEY_ENABLED, false)

        fun enable(context: Context) {
            context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit()
                .putBoolean(KEY_ENABLED, true)
                .remove(KEY_WINDOW_START_MS)
                .remove(KEY_ATTEMPTS)
                .commit()
            schedule(context)
        }

        fun resetAttempts(context: Context) {
            context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit()
                .remove(KEY_WINDOW_START_MS)
                .remove(KEY_ATTEMPTS)
                .apply()
        }

        fun recordAttempt(context: Context): Boolean {
            val prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
            val now = System.currentTimeMillis()
            val next = nextRecoveryWindow(
                prefs.getLong(KEY_WINDOW_START_MS, 0L),
                prefs.getInt(KEY_ATTEMPTS, 0),
                now,
            )
            if (next == null) {
                Log.w("deytt-connect", "Disabling VPN auto-recovery after repeated crash/restart attempts")
                disable(context)
                return false
            }
            prefs.edit()
                .putLong(KEY_WINDOW_START_MS, next.first)
                .putInt(KEY_ATTEMPTS, next.second)
                .commit()
            return true
        }

        fun disable(context: Context) {
            context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit()
                .putBoolean(KEY_ENABLED, false)
                .remove(KEY_WINDOW_START_MS)
                .remove(KEY_ATTEMPTS)
                .commit()
            context.getSystemService(AlarmManager::class.java).cancel(pendingIntent(context))
        }

        private fun pendingIntent(context: Context): PendingIntent = PendingIntent.getBroadcast(
            context, 0, Intent(context, VpnRecoveryReceiver::class.java),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )

        private fun schedule(context: Context) {
            context.getSystemService(AlarmManager::class.java).setAndAllowWhileIdle(
                AlarmManager.ELAPSED_REALTIME,
                SystemClock.elapsedRealtime() + CHECK_INTERVAL_MS,
                pendingIntent(context),
            )
        }
    }

    override fun onReceive(context: Context, intent: Intent) {
        if (!enabled(context)) return
        if (VpnService.prepare(context) != null) {
            disable(context)
            SubscriptionRefreshWorker.cancel(context)
            return
        }
        schedule(context)
        if (!ConnectVpnService.isRunning() && !AwgTunnelController.isRunning()) {
            runCatching {
                ContextCompat.startForegroundService(
                    context, Intent(context, ConnectVpnService::class.java).setAction(ConnectVpnService.ACTION_RECOVER),
                )
            }.onFailure { Log.w("deytt-connect", "Unable to restart VPN service", it) }
        }
    }
}
