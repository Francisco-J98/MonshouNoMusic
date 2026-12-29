package com.monshounomusic.android

import android.annotation.SuppressLint
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.ApplicationInfo
import android.content.pm.PackageManager
import android.content.pm.ServiceInfo
import android.media.AudioManager
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.os.PowerManager
import android.os.Process
import android.os.SystemClock
import android.support.v4.media.MediaBrowserCompat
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
import androidx.media.MediaBrowserServiceCompat
import androidx.media.session.MediaButtonReceiver
import androidx.media.app.NotificationCompat as MediaNotificationCompat

/**
 * ForegroundService de tipo `mediaPlayback`:
 * - [MediaSessionCompat] activa: pantalla de bloqueo, Bluetooth AVRCP, auriculares, Android Auto/relojes.
 * - Notificación MediaStyle con carátula, Anterior / Play-Pausa / Siguiente y barra de progreso
 *   (derivada de la duración en metadatos + posición en PlaybackState con ACTION_SEEK_TO).
 * - WakeLock parcial mientras suena y receptor de ACTION_AUDIO_BECOMING_NOISY.
 * - Navegador multimedia ([MediaBrowserServiceCompat]) para Android Auto y asistentes: el catálogo (cola,
 *   playlists, álbumes, artistas…) lo sirve la app a través de [PlaybackHub]; aquí solo se traduce.
 * El audio lo produce Godot; este servicio mantiene vivo el proceso y expone los controles del sistema.
 * Si Android Auto se conecta con la app cerrada no hay motor que reproduzca: se muestra un aviso para
 * abrirla en el teléfono.
 */
class PlaybackService : MediaBrowserServiceCompat() {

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

        /**
         * Tiempo que el servicio sigue en primer plano tras una pausa (el mismo que usa Media3). Antes salía en el
         * acto: Android podía congelar o cerrar la app a los pocos segundos y los botones del Bluetooth o de la
         * notificación dejaban de responder, y tras una llamada la música no podía volver, porque Android 12+ no deja
         * entrar de nuevo en primer plano desde segundo plano y Android 17 silencia a quien no lo está.
         */
        private const val PAUSED_FOREGROUND_MS = 10L * 60L * 1000L

        /**
         * Al acabar una canción el motor pasa un momento por «parado» si la siguiente aún no está lista. Se espera
         * antes de soltar el primer plano para no perderlo entre dos canciones.
         */
        private const val STOPPED_FOREGROUND_MS = 5_000L

        private const val ACTIONS = PlaybackStateCompat.ACTION_PLAY or
            PlaybackStateCompat.ACTION_PAUSE or
            PlaybackStateCompat.ACTION_PLAY_PAUSE or
            PlaybackStateCompat.ACTION_STOP or
            PlaybackStateCompat.ACTION_SKIP_TO_NEXT or
            PlaybackStateCompat.ACTION_SKIP_TO_PREVIOUS or
            PlaybackStateCompat.ACTION_SEEK_TO or
            PlaybackStateCompat.ACTION_FAST_FORWARD or
            PlaybackStateCompat.ACTION_REWIND or
            PlaybackStateCompat.ACTION_PLAY_FROM_MEDIA_ID or
            PlaybackStateCompat.ACTION_PLAY_FROM_SEARCH

        /**
         * Apps que pueden conectarse como navegador multimedia además de las del sistema: Android Auto, el
         * asistente de Google y la app de relojes Wear OS.
         */
        private val TRUSTED_BROWSERS = setOf(
            "com.google.android.projection.gearhead",
            "com.google.android.googlequicksearchbox",
            "com.google.android.carassistant",
            "com.google.android.wearable.app",
            "com.google.android.autosimulator",
        )
    }

    private val mainHandler = Handler(Looper.getMainLooper())
    private val refreshRunnable = Runnable { refresh() }
    private val leaveForegroundRunnable = Runnable { leaveForeground() }
    private var leavingForState = -1
    private lateinit var session: MediaSessionCompat
    private var wakeLock: PowerManager.WakeLock? = null
    private var isForeground = false
    private var noisyRegistered = false
    @Volatile private var destroyed = false
    private var lastRefreshAt = 0L
    @Volatile private var lastCommandFromButton = false

    /** El usuario pulsó «Detener»: la notificación se quita sin esperar. */
    @Volatile private var stopRequested = false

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
        override fun onPlayFromMediaId(mediaId: String?, extras: Bundle?) {
            if (!mediaId.isNullOrEmpty()) {
                PlaybackHub.sendPlayRequest(Codes.PLAY_REQUEST_MEDIA_ID, mediaId)
            }
        }
        override fun onPlayFromSearch(query: String?, extras: Bundle?) {
            PlaybackHub.sendPlayRequest(Codes.PLAY_REQUEST_SEARCH, query ?: "")
        }

        private fun send(command: Int, argument: Double = 0.0) {
            stopRequested = command == Codes.CMD_STOP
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
        sessionToken = session.sessionToken
        if (!PlaybackHub.isAppReady) {
            showAppClosedState()
        }
        PlaybackHub.attach(this)
        Log.v(TAG, "Service created")
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        PlaybackHub.serviceStarted = true
        // Obligatorio tras startForegroundService(): entrar en primer plano en < 5 s.
        try {
            enterForeground(buildNotification())
        } catch (e: RuntimeException) {
            Log.w(TAG, "initial notification failed", e)
        }
        if (PlaybackHub.commandSink == null) {
            // El proceso se recreó solo para este servicio (botón de auriculares con la app cerrada): no hay
            // motor al que enviar la orden. Antes quedaba una notificación vacía fija que no hacía nada.
            Log.i(TAG, "Started without the app: stopping")
            stopFromHub()
            return START_NOT_STICKY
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

    // ---------------------------------------------------------------- Navegador multimedia (Android Auto)

    override fun onGetRoot(clientPackageName: String, clientUid: Int, rootHints: Bundle?): BrowserRoot? {
        if (!isTrustedBrowser(clientPackageName, clientUid)) {
            Log.w(TAG, "Media browser rejected: $clientPackageName")
            return null
        }
        return BrowserRoot(PlaybackHub.BROWSE_ROOT, null)
    }

    override fun onLoadChildren(parentId: String, result: Result<MutableList<MediaBrowserCompat.MediaItem>>) {
        PlaybackHub.requestChildren(parentId, result)
    }

    /** La propia app, el sistema, las apps preinstaladas y las de [TRUSTED_BROWSERS]. */
    private fun isTrustedBrowser(packageName: String, uid: Int): Boolean {
        if (uid == Process.myUid() || uid == Process.SYSTEM_UID) {
            return true
        }
        return try {
            val info = packageManager.getApplicationInfo(packageName, 0)
            info.flags and (ApplicationInfo.FLAG_SYSTEM or ApplicationInfo.FLAG_UPDATED_SYSTEM_APP) != 0 ||
                (packageName in TRUSTED_BROWSERS && installedFromPlay(packageName))
        } catch (e: PackageManager.NameNotFoundException) {
            false
        }
    }

    /** El nombre de paquete se puede suplantar instalando un APK suelto: además tiene que venir de Google Play. */
    @Suppress("DEPRECATION")
    private fun installedFromPlay(packageName: String): Boolean {
        val installer = try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                packageManager.getInstallSourceInfo(packageName).installingPackageName
            } else {
                packageManager.getInstallerPackageName(packageName)
            }
        } catch (e: PackageManager.NameNotFoundException) {
            null
        } catch (e: IllegalArgumentException) {
            null
        }
        return installer == "com.android.vending"
    }

    /** La app se ha abierto después de que alguien se conectara: se publica el estado real y el catálogo. */
    fun onAppReady() {
        mainHandler.post {
            if (destroyed) return@post
            notifyChildrenChanged(PlaybackHub.BROWSE_ROOT)
            requestRefresh()
        }
    }

    private fun showAppClosedState() {
        session.setPlaybackState(
            PlaybackStateCompat.Builder()
                .setActions(0L)
                .setState(PlaybackStateCompat.STATE_ERROR, 0L, 0f)
                .setErrorMessage(PlaybackStateCompat.ERROR_CODE_APP_ERROR, getString(R.string.mp_open_app_first))
                .build()
        )
    }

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
        mainHandler.removeCallbacks(leaveForegroundRunnable)
        PlaybackHub.serviceStarted = false
        PlaybackHub.failPendingBrowse()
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
            mainHandler.removeCallbacks(leaveForegroundRunnable)
            PlaybackHub.serviceStarted = false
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
                stopRequested = false
                cancelLeaveForeground()
                acquireWakeLock()
                registerNoisy()
                enterForeground(notification)
            }
            Codes.STATE_PAUSED -> {
                releaseWakeLock()
                unregisterNoisy()
                // Sigue en primer plano un rato (ver PAUSED_FOREGROUND_MS); después el sistema puede reclamarlo.
                scheduleLeaveForeground(Codes.STATE_PAUSED, PAUSED_FOREGROUND_MS)
                notify(notification)
            }
            else -> {
                unregisterNoisy()
                if (isForeground && !stopRequested) {
                    // El WakeLock se conserva durante la espera: con la pantalla apagada, sin él la CPU se
                    // duerme y la siguiente canción no llega a cargarse.
                    scheduleLeaveForeground(Codes.STATE_STOPPED, STOPPED_FOREGROUND_MS)
                } else {
                    cancelLeaveForeground()
                    leaveForeground()
                }
            }
        }
    }

    /** Programa la salida del primer plano. Repetir el mismo estado no reinicia la cuenta. */
    private fun scheduleLeaveForeground(state: Int, delayMs: Long) {
        if (!isForeground || leavingForState == state) return
        cancelLeaveForeground()
        leavingForState = state
        mainHandler.postDelayed(leaveForegroundRunnable, delayMs)
    }

    private fun cancelLeaveForeground() {
        mainHandler.removeCallbacks(leaveForegroundRunnable)
        leavingForState = -1
    }

    private fun leaveForeground() {
        leavingForState = -1
        if (destroyed) return
        val state = PlaybackHub.playback.state
        if (state == Codes.STATE_PLAYING || state == Codes.STATE_LOADING || state == Codes.STATE_BUFFERING) return
        releaseWakeLock()
        try {
            exitForeground(removeNotification = state != Codes.STATE_PAUSED)
            if (state == Codes.STATE_PAUSED) {
                notify(buildNotification())
            }
        } catch (e: RuntimeException) {
            Log.w(TAG, "leaving foreground failed", e)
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
