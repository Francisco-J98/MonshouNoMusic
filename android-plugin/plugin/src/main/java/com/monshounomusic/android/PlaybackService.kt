package com.monshounomusic.android

import android.annotation.SuppressLint
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.ServiceInfo
import android.media.AudioManager
import android.os.Build
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.os.PowerManager
import android.os.SystemClock
import android.support.v4.media.MediaMetadataCompat
import android.support.v4.media.session.MediaSessionCompat
import android.support.v4.media.session.PlaybackStateCompat
import android.util.Log
import android.view.KeyEvent
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.app.ServiceCompat
import androidx.core.content.ContextCompat
import androidx.core.content.IntentCompat
import androidx.media.session.MediaButtonReceiver
import androidx.media.app.NotificationCompat as MediaNotificationCompat

/**
 * ForegroundService de tipo `mediaPlayback`:
 * - [MediaSessionCompat] activa: pantalla de bloqueo, Bluetooth AVRCP, auriculares, Android Auto/relojes.
 * - Notificación MediaStyle con carátula, Anterior / Play-Pausa / Siguiente y barra de progreso
 *   (derivada de la duración en metadatos + posición en PlaybackState con ACTION_SEEK_TO).
 * - WakeLock parcial mientras suena y receptor de ACTION_AUDIO_BECOMING_NOISY.
 * El audio lo produce Godot; este servicio mantiene vivo el proceso y expone los controles del sistema.
 */
class PlaybackService : Service() {

    companion object {
        private const val TAG = "MonshouNoMusicService"
        const val CHANNEL_ID = "monshounomusic_playback"
        const val NOTIFICATION_ID = 0x4D50
        private const val MAX_WAKELOCK_MS = 6L * 60L * 60L * 1000L

        /**
         * Separación mínima entre dos publicaciones de la notificación. Android descarta en silencio las
         * actualizaciones de una app que pasan de ~5 por segundo: al pulsar «Siguiente» varias veces seguidas
         * se perdía la última y la notificación se quedaba con otra canción. Siempre se publica la última.
         */
        private const val MIN_REFRESH_INTERVAL_MS = 300L

        private const val ACTIONS = PlaybackStateCompat.ACTION_PLAY or
            PlaybackStateCompat.ACTION_PAUSE or
            PlaybackStateCompat.ACTION_PLAY_PAUSE or
            PlaybackStateCompat.ACTION_STOP or
            PlaybackStateCompat.ACTION_SKIP_TO_NEXT or
            PlaybackStateCompat.ACTION_SKIP_TO_PREVIOUS or
            PlaybackStateCompat.ACTION_SEEK_TO or
            PlaybackStateCompat.ACTION_FAST_FORWARD or
            PlaybackStateCompat.ACTION_REWIND
    }

    private val mainHandler = Handler(Looper.getMainLooper())
    private val refreshRunnable = Runnable { refresh() }
    private lateinit var session: MediaSessionCompat
    private var wakeLock: PowerManager.WakeLock? = null
    private var isForeground = false
    private var noisyRegistered = false
    @Volatile private var destroyed = false
    private var lastRefreshAt = 0L
    @Volatile private var lastCommandFromButton = false

    private val noisyReceiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context, intent: Intent) {
            if (intent.action == AudioManager.ACTION_AUDIO_BECOMING_NOISY) {
                PlaybackHub.sendFocus(Codes.FOCUS_BECOMING_NOISY)
            }
        }
    }

    private val sessionCallback = object : MediaSessionCompat.Callback() {
        override fun onMediaButtonEvent(mediaButtonEvent: Intent): Boolean {
            lastCommandFromButton = true
            val handled = super.onMediaButtonEvent(mediaButtonEvent)
            lastCommandFromButton = false
            return handled
        }

        override fun onPlay() = send(Codes.CMD_PLAY)
        override fun onPause() = send(Codes.CMD_PAUSE)
        override fun onStop() = send(Codes.CMD_STOP)
        override fun onSkipToNext() = send(Codes.CMD_NEXT)
        override fun onSkipToPrevious() = send(Codes.CMD_PREVIOUS)
        override fun onSeekTo(pos: Long) = send(Codes.CMD_SEEK_TO, pos / 1000.0)
        override fun onFastForward() = send(Codes.CMD_SEEK_RELATIVE, Codes.SEEK_STEP_SECONDS)
        override fun onRewind() = send(Codes.CMD_SEEK_RELATIVE, -Codes.SEEK_STEP_SECONDS)

        private fun send(command: Int, argument: Double = 0.0) {
            val source = if (lastCommandFromButton) Codes.SRC_HEADSET else Codes.SRC_MEDIA_SESSION
            PlaybackHub.sendCommand(command, source, argument)
        }
    }

    override fun onCreate() {
        super.onCreate()
        createChannel()
        session = MediaSessionCompat(this, "MonshouNoMusic").apply {
            setCallback(sessionCallback, mainHandler)
            setSessionActivity(contentIntent())
            isActive = true
        }
        PlaybackHub.attach(this)
        Log.v(TAG, "Service created")
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        // Obligatorio tras startForegroundService(): entrar en primer plano en < 5 s.
        try {
            enterForeground(buildNotification())
        } catch (e: RuntimeException) {
            Log.w(TAG, "initial notification failed", e)
        }
        if (intent != null && Intent.ACTION_MEDIA_BUTTON == intent.action) {
            val event: KeyEvent? = IntentCompat.getParcelableExtra(intent, Intent.EXTRA_KEY_EVENT, KeyEvent::class.java)
            if (event != null) {
                lastCommandFromButton = true
                MediaButtonReceiver.handleIntent(session, intent)
                lastCommandFromButton = false
            }
        }
        requestRefresh()
        return START_NOT_STICKY
    }

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onTaskRemoved(rootIntent: Intent?) {
        // La app se cerró desde recientes: si no está sonando, se libera todo.
        if (PlaybackHub.playback.state != Codes.STATE_PLAYING) {
            stopFromHub()
        }
        super.onTaskRemoved(rootIntent)
    }

    override fun onDestroy() {
        destroyed = true
        mainHandler.removeCallbacks(refreshRunnable)
        PlaybackHub.detach(this)
        unregisterNoisy()
        releaseWakeLock()
        session.isActive = false
        session.release()
        Log.v(TAG, "Service destroyed")
        super.onDestroy()
    }

    /** Llamado desde cualquier hilo: agrupa las actualizaciones en el hilo principal (como mucho una cada 300 ms). */
    fun requestRefresh() {
        if (destroyed) return
        mainHandler.removeCallbacks(refreshRunnable)
        val wait = lastRefreshAt + MIN_REFRESH_INTERVAL_MS - SystemClock.uptimeMillis()
        if (wait > 0) {
            mainHandler.postDelayed(refreshRunnable, wait)
        } else {
            mainHandler.post(refreshRunnable)
        }
    }

    fun stopFromHub() {
        mainHandler.post {
            if (destroyed) return@post
            mainHandler.removeCallbacks(refreshRunnable)
            try {
                exitForeground(removeNotification = true)
            } catch (e: RuntimeException) {
                Log.w(TAG, "stopForeground failed", e)
            }
            stopSelf()
        }
    }

    private fun refresh() {
        if (destroyed) return
        lastRefreshAt = SystemClock.uptimeMillis()
        try {
            refreshUnsafe()
        } catch (e: RuntimeException) {
            // Nunca tumbar la app por la notificación (sesión liberada, límites del sistema, bitmaps…).
            Log.w(TAG, "refresh failed", e)
        }
    }

    private fun refreshUnsafe() {
        val now = PlaybackHub.nowPlaying
        val playback = PlaybackHub.playback

        val metadata = MediaMetadataCompat.Builder()
            .putString(MediaMetadataCompat.METADATA_KEY_TITLE, now.title.ifEmpty { getString(R.string.mp_unknown_title) })
            .putString(MediaMetadataCompat.METADATA_KEY_ARTIST, now.artist)
            .putString(MediaMetadataCompat.METADATA_KEY_ALBUM, now.album)
            .putLong(MediaMetadataCompat.METADATA_KEY_DURATION, if (now.durationMs > 0) now.durationMs else -1L)
        if (now.artwork != null) {
            metadata.putBitmap(MediaMetadataCompat.METADATA_KEY_ALBUM_ART, now.artwork)
        }
        session.setMetadata(metadata.build())

        val compatState = when (playback.state) {
            Codes.STATE_PLAYING -> PlaybackStateCompat.STATE_PLAYING
            Codes.STATE_PAUSED -> PlaybackStateCompat.STATE_PAUSED
            Codes.STATE_LOADING, Codes.STATE_BUFFERING -> PlaybackStateCompat.STATE_BUFFERING
            Codes.STATE_ERROR -> PlaybackStateCompat.STATE_ERROR
            else -> PlaybackStateCompat.STATE_STOPPED
        }
        session.setPlaybackState(
            PlaybackStateCompat.Builder()
                .setActions(ACTIONS)
                .setState(compatState, playback.positionMs, playback.speed, playback.updatedAtElapsed)
                .build()
        )

        val notification = buildNotification()
        when (playback.state) {
            Codes.STATE_PLAYING, Codes.STATE_LOADING, Codes.STATE_BUFFERING -> {
                acquireWakeLock()
                registerNoisy()
                enterForeground(notification)
            }
            Codes.STATE_PAUSED -> {
                releaseWakeLock()
                unregisterNoisy()
                // En pausa la notificación queda descartable y el sistema puede reclamar el servicio.
                exitForeground(removeNotification = false)
                notify(notification)
            }
            else -> {
                releaseWakeLock()
                unregisterNoisy()
                exitForeground(removeNotification = true)
            }
        }
    }

    private fun buildNotification(): Notification {
        val now = PlaybackHub.nowPlaying
        val playing = PlaybackHub.playback.state == Codes.STATE_PLAYING
        val playPause = if (playing) {
            NotificationCompat.Action(R.drawable.ic_mp_pause, getString(R.string.mp_action_pause),
                MediaButtonReceiver.buildMediaButtonPendingIntent(this, PlaybackStateCompat.ACTION_PAUSE))
        } else {
            NotificationCompat.Action(R.drawable.ic_mp_play, getString(R.string.mp_action_play),
                MediaButtonReceiver.buildMediaButtonPendingIntent(this, PlaybackStateCompat.ACTION_PLAY))
        }
        val stopIntent = MediaButtonReceiver.buildMediaButtonPendingIntent(this, PlaybackStateCompat.ACTION_STOP)

        val builder = NotificationCompat.Builder(this, CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_mp_notification)
            .setContentTitle(now.title.ifEmpty { getString(R.string.mp_unknown_title) })
            .setContentText(now.artist)
            .setSubText(now.album)
            .setLargeIcon(now.artwork)
            .setContentIntent(contentIntent())
            .setDeleteIntent(stopIntent)
            .setVisibility(NotificationCompat.VISIBILITY_PUBLIC)
            .setCategory(NotificationCompat.CATEGORY_TRANSPORT)
            .setOnlyAlertOnce(true)
            .setShowWhen(false)
            .setOngoing(playing)
            .addAction(NotificationCompat.Action(R.drawable.ic_mp_previous, getString(R.string.mp_action_previous),
                MediaButtonReceiver.buildMediaButtonPendingIntent(this, PlaybackStateCompat.ACTION_SKIP_TO_PREVIOUS)))
            .addAction(playPause)
            .addAction(NotificationCompat.Action(R.drawable.ic_mp_next, getString(R.string.mp_action_next),
                MediaButtonReceiver.buildMediaButtonPendingIntent(this, PlaybackStateCompat.ACTION_SKIP_TO_NEXT)))
            .addAction(NotificationCompat.Action(R.drawable.ic_mp_close, getString(R.string.mp_action_stop), stopIntent))
            .setStyle(
                MediaNotificationCompat.MediaStyle()
                    .setMediaSession(session.sessionToken)
                    .setShowActionsInCompactView(0, 1, 2)
                    .setShowCancelButton(true)
                    .setCancelButtonIntent(stopIntent)
            )
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            builder.setForegroundServiceBehavior(NotificationCompat.FOREGROUND_SERVICE_IMMEDIATE)
        }
        return builder.build()
    }

    private fun contentIntent(): PendingIntent? {
        val launch = packageManager.getLaunchIntentForPackage(packageName) ?: return null
        launch.flags = Intent.FLAG_ACTIVITY_SINGLE_TOP or Intent.FLAG_ACTIVITY_REORDER_TO_FRONT
        return PendingIntent.getActivity(this, 0, launch, PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
    }

    private fun enterForeground(notification: Notification) {
        try {
            val type = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PLAYBACK else 0
            ServiceCompat.startForeground(this, NOTIFICATION_ID, notification, type)
            isForeground = true
        } catch (e: RuntimeException) {
            // Android 12+: ForegroundServiceStartNotAllowedException si la app está en segundo plano sin exención.
            Log.w(TAG, "startForeground rejected: ${e.message}")
            notify(notification)
        }
    }

    private fun exitForeground(removeNotification: Boolean) {
        if (isForeground) {
            ServiceCompat.stopForeground(this, if (removeNotification) ServiceCompat.STOP_FOREGROUND_REMOVE else ServiceCompat.STOP_FOREGROUND_DETACH)
            isForeground = false
        }
        if (removeNotification) {
            NotificationManagerCompat.from(this).cancel(NOTIFICATION_ID)
        }
    }

    @SuppressLint("MissingPermission")
    private fun notify(notification: Notification) {
        val manager = NotificationManagerCompat.from(this)
        if (!manager.areNotificationsEnabled()) return
        try {
            manager.notify(NOTIFICATION_ID, notification)
        } catch (e: SecurityException) {
            Log.w(TAG, "POST_NOTIFICATIONS not granted")
        }
    }

    private fun createChannel() {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.O) return
        val manager = getSystemService(NotificationManager::class.java) ?: return
        if (manager.getNotificationChannel(CHANNEL_ID) != null) return
        val channel = NotificationChannel(CHANNEL_ID, getString(R.string.mp_channel_name), NotificationManager.IMPORTANCE_LOW).apply {
            description = getString(R.string.mp_channel_description)
            setShowBadge(false)
            lockscreenVisibility = Notification.VISIBILITY_PUBLIC
        }
        manager.createNotificationChannel(channel)
    }

    private fun acquireWakeLock() {
        val lock = wakeLock ?: (getSystemService(Context.POWER_SERVICE) as PowerManager)
            .newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "MonshouNoMusic:playback")
            .also { it.setReferenceCounted(false); wakeLock = it }
        if (!lock.isHeld) {
            lock.acquire(MAX_WAKELOCK_MS)
        }
    }

    private fun releaseWakeLock() {
        wakeLock?.let { if (it.isHeld) it.release() }
    }

    private fun registerNoisy() {
        if (noisyRegistered) return
        ContextCompat.registerReceiver(this, noisyReceiver, IntentFilter(AudioManager.ACTION_AUDIO_BECOMING_NOISY), ContextCompat.RECEIVER_NOT_EXPORTED)
        noisyRegistered = true
    }

    private fun unregisterNoisy() {
        if (!noisyRegistered) return
        try {
            unregisterReceiver(noisyReceiver)
        } catch (e: IllegalArgumentException) {
            Log.w(TAG, "Noisy receiver already unregistered")
        }
        noisyRegistered = false
    }
}
