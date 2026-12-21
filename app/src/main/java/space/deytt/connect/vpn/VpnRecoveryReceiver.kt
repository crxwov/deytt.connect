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
        private const val CHECK_INTERVAL_MS = 900_000L

        fun enabled(context: Context): Boolean =
            context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).getBoolean(KEY_ENABLED, false)

        fun enable(context: Context) {
            context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit().putBoolean(KEY_ENABLED, true).commit()
            schedule(context)
        }

        fun disable(context: Context) {
            context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit().putBoolean(KEY_ENABLED, false).commit()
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
