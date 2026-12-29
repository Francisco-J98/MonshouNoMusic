package com.monshounomusic.android

import android.Manifest
import android.app.Activity
import android.content.Context
import android.content.Intent
import android.content.IntentSender
import android.content.pm.PackageManager
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.net.Uri
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.provider.Settings
import android.util.Log
import androidx.core.app.ActivityCompat
import androidx.core.content.ContextCompat
import org.godotengine.godot.Godot
import org.godotengine.godot.GodotLib
import org.godotengine.godot.plugin.GodotPlugin
import org.godotengine.godot.plugin.SignalInfo
import org.godotengine.godot.plugin.UsedByGodot
import java.util.Collections

/**
 * Plugin Android v2 de MonshouNoMusic (singleton "MonshouNoMusicAndroid" en Godot).
 *
 * Hilos: Godot puede invocar estos métodos desde cualquier hilo (el motor de audio C# los llama
 * desde su hilo propio cuando la app está en segundo plano). Todo lo que toca la UI se reenvía
 * al hilo principal de Android. Las señales se entregan en el hilo de Godot.
 *
 * Segundo plano: Godot pausa su driver de audio (OpenSL) en onPause mediante GodotLib.focusout().
 * Con [setKeepAudioAlive] activo, tras cada pausa/parada se vuelve a llamar a GodotLib.focusin()
 * en el hilo de render para que el audio siga sonando con la pantalla apagada. Si la reproducción
 * empieza o se detiene ya en segundo plano (botones de la notificación, auriculares), el driver se
 * reanuda o se vuelve a pausar en ese momento. La cola de eventos del hilo de render se atiende
 * aunque Godot haya pausado su bucle en onStop.
 */
class MonshouNoMusicPlugin(godot: Godot) : GodotPlugin(godot) {

    companion object {
        private const val TAG = "MonshouNoMusicPlugin"
        private const val REQUEST_PERMISSIONS = 0x4D51
        private const val PREFS = "monshounomusic_plugin"
        private const val PREF_ASKED_AUDIO = "asked_audio_permission"
        private const val MAX_ARTWORK_PX = 512
        private const val MAX_ARTWORK_PIXELS = 4L * 1024 * 1024

        private val SIGNAL_MEDIA_COMMAND = SignalInfo("media_command", Int::class.javaObjectType, Int::class.javaObjectType, Double::class.javaObjectType)
        private val SIGNAL_AUDIO_FOCUS = SignalInfo("audio_focus_changed", Int::class.javaObjectType)
        private val SIGNAL_PERMISSION = SignalInfo("permission_result", Int::class.javaObjectType)
        private val SIGNAL_CONSENT = SignalInfo("consent_result", Int::class.javaObjectType, Boolean::class.javaObjectType)
        private val SIGNAL_SERVICE = SignalInfo("service_state_changed", Boolean::class.javaObjectType)
        private val SIGNAL_BROWSE = SignalInfo("browse_request", Int::class.javaObjectType, String::class.java)
        private val SIGNAL_PLAY_REQUEST = SignalInfo("play_request", Int::class.javaObjectType, String::class.java)
    }

    private val mainHandler = Handler(Looper.getMainLooper())
    private val pendingConsents: MutableSet<Int> = Collections.synchronizedSet(HashSet())
    private val appContext: Context get() = context.applicationContext
    private val focus by lazy { AudioFocusController(appContext) }
    private val mediaStore by lazy { MediaStoreHelper(appContext, ::launchIntentSender) }
    @Volatile private var keepAudioAlive = false
    /** La actividad está en pausa (entre onPause y onResume): Godot ha pausado su driver de audio. */
    @Volatile private var activityPaused = false

    /** Resultado de precargar libe_sqlite3.so ("" = cargada; si no, el mensaje del error). */
    @Volatile private var sqliteLoadError: String = "not attempted"

    init {
        // SQLite nativo para Microsoft.Data.Sqlite (C#). Con extractNativeLibs=false (valor de Godot) las .so
        // no se copian a nativeLibraryDir: se cargan desde el APK. Cargarla aquí, desde Java, la deja en el
        // espacio de nombres del enlazador de la app, y el resolver de C# la obtiene luego por su soname.
        sqliteLoadError = try {
            System.loadLibrary("e_sqlite3")
            ""
        } catch (e: Throwable) {
            Log.e(TAG, "System.loadLibrary(e_sqlite3) failed", e)
            e.toString()
        }
    }

    override fun getPluginName(): String = BuildConfig.GODOT_PLUGIN_NAME

    override fun getPluginSignals(): Set<SignalInfo> =
        setOf(SIGNAL_MEDIA_COMMAND, SIGNAL_AUDIO_FOCUS, SIGNAL_PERMISSION, SIGNAL_CONSENT, SIGNAL_SERVICE, SIGNAL_BROWSE, SIGNAL_PLAY_REQUEST)

    override fun onGodotSetupCompleted() {
        super.onGodotSetupCompleted()
        PlaybackHub.commandSink = PlaybackHub.CommandSink { command, source, argument ->
            emitSignal(SIGNAL_MEDIA_COMMAND.name, command, source, argument)
        }
        PlaybackHub.focusSink = PlaybackHub.FocusSink { change ->
            emitSignal(SIGNAL_AUDIO_FOCUS.name, change)
        }
        PlaybackHub.browseSink = PlaybackHub.BrowseSink { requestId, parentId ->
            emitSignal(SIGNAL_BROWSE.name, requestId, parentId)
        }
        PlaybackHub.playRequestSink = PlaybackHub.PlayRequestSink { kind, value ->
            emitSignal(SIGNAL_PLAY_REQUEST.name, kind, value)
        }
        PlaybackHub.onAppReady()
    }

    // ---------------------------------------------------------------- Ciclo de vida

    override fun onMainResume() {
        super.onMainResume()
        activityPaused = false
    }

    override fun onMainPause() {
        super.onMainPause()
        activityPaused = true
        // Godot encola GodotLib.focusout() justo después de este callback; se encola focusin()
        // detrás (post al looper principal) para reanudar el driver de audio si hay reproducción.
        mainHandler.post { reviveAudioIfNeeded() }
    }

    override fun onMainStop() {
        super.onMainStop()
        reviveAudioIfNeeded()
    }

    override fun onMainDestroy() {
        PlaybackHub.commandSink = null
        PlaybackHub.focusSink = null
        PlaybackHub.browseSink = null
        PlaybackHub.playRequestSink = null
        focus.abandon()
        PlaybackHub.stopService()
        super.onMainDestroy()
    }

    override fun onMainActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        super.onMainActivityResult(requestCode, resultCode, data)
        if (pendingConsents.remove(requestCode)) {
            emitSignal(SIGNAL_CONSENT.name, requestCode, resultCode == Activity.RESULT_OK)
        }
    }

    override fun onMainRequestPermissionsResult(requestCode: Int, permissions: Array<String>?, grantResults: IntArray?) {
        super.onMainRequestPermissionsResult(requestCode, permissions, grantResults)
        if (requestCode == REQUEST_PERMISSIONS) {
            emitSignal(SIGNAL_PERMISSION.name, getAudioPermissionStatus())
        }
    }

    private fun reviveAudioIfNeeded() {
        if (keepAudioAlive) {
            runOnRenderThread { GodotLib.focusin() }
        }
    }

    // ---------------------------------------------------------------- Sistema

    @UsedByGodot
    fun getApiLevel(): Int = Build.VERSION.SDK_INT

    @UsedByGodot
    fun getDisplayDensity(): Float = appContext.resources.displayMetrics.density

    @UsedByGodot
    fun getNativeLibraryDir(): String = appContext.applicationInfo.nativeLibraryDir ?: ""

    /** Ruta del APK base (para cargar .so sin extraer: "<apk>!/lib/<abi>/lib.so"). */
    @UsedByGodot
    fun getApkPath(): String = appContext.applicationInfo.sourceDir ?: ""

    /** "" si libe_sqlite3.so se cargó al crear el plugin; si no, el error (para el diagnóstico). */
    @UsedByGodot
    fun getSqliteLoadError(): String = sqliteLoadError

    /** Estado de la salida de audio y sus últimas reconexiones (para el diagnóstico). */
    @UsedByGodot
    fun getAudioOutputInfo(): String = AudioOutput.describe()

    @UsedByGodot
    fun openAppSettings() {
        val activity = activity ?: return
        runOnHostThread {
            val intent = Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.fromParts("package", activity.packageName, null))
            intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            activity.startActivity(intent)
        }
    }

    /**
     * Envía la app a segundo plano sin destruir la actividad (como el botón de inicio). La app lo usa para
     * el botón Atrás mientras suena música: salir no debe cortar la reproducción.
     */
    @UsedByGodot
    fun moveTaskToBack(): Boolean {
        val activity = activity ?: return false
        runOnHostThread {
            try {
                activity.moveTaskToBack(true)
            } catch (e: RuntimeException) {
                Log.w(TAG, "moveTaskToBack failed: ${e.message}")
            }
        }
        return true
    }

    // ---------------------------------------------------------------- Reproducción en segundo plano

    @UsedByGodot
    fun startPlaybackService(): Boolean {
        // «Arrancado», no solo «enlazado»: con Android Auto conectado el servicio existe sin haber sido
        // arrancado, y entonces sí hay que llamar a startForegroundService para que sobreviva al desenlace.
        if (PlaybackHub.isServiceAttached && PlaybackHub.serviceStarted) {
            return true
        }
        return try {
            ContextCompat.startForegroundService(appContext, Intent(appContext, PlaybackService::class.java))
            emitSignal(SIGNAL_SERVICE.name, true)
            true
        } catch (e: RuntimeException) {
            // IllegalStateException / ForegroundServiceStartNotAllowedException en segundo plano (Android 12+).
            Log.w(TAG, "Cannot start playback service: ${e.message}")
            false
        }
    }

    @UsedByGodot
    fun stopPlaybackService() {
        keepAudioAlive = false
        focus.abandon()
        PlaybackHub.setPlayback(Codes.STATE_STOPPED, 0L, 0f)
        PlaybackHub.stopService()
        emitSignal(SIGNAL_SERVICE.name, false)
    }

    @UsedByGodot
    fun setKeepAudioAlive(enabled: Boolean) {
        val changed = keepAudioAlive != enabled
        keepAudioAlive = enabled
        if (changed && activityPaused) {
            // Ya en segundo plano: reanudar al empezar a sonar, pausar al parar (ahorra batería).
            runOnRenderThread { if (enabled) GodotLib.focusin() else GodotLib.focusout() }
        }
    }

    @UsedByGodot
    fun updateMetadata(title: String, artist: String, album: String, durationMs: Long, artwork: ByteArray) {
        var bitmap = decodeArtwork(artwork)
        if (bitmap == null && artwork.isEmpty()) {
            // Al cambiar de pista los textos llegan antes que la carátula (se extrae en segundo plano). Dentro del
            // mismo álbum se conserva la anterior hasta que llegue la nueva, para que la notificación no parpadee.
            val previous = PlaybackHub.nowPlaying
            if (album.isNotEmpty() && previous.album == album) {
                bitmap = previous.artwork
            }
        }
        PlaybackHub.setNowPlaying(PlaybackHub.NowPlaying(title, artist, album, durationMs, bitmap))
    }

    @UsedByGodot
    fun updatePlaybackState(state: Int, positionMs: Long, speed: Double) {
        PlaybackHub.setPlayback(state, positionMs, speed.toFloat())
    }

    /** Respuesta de la app a una señal `browse_request`: los elementos de una carpeta del catálogo. */
    @UsedByGodot
    fun provideChildren(requestId: Int, ids: Array<String>, titles: Array<String>, subtitles: Array<String>, flags: IntArray) {
        PlaybackHub.deliverChildren(requestId, ids, titles, subtitles, flags)
    }

    /** El contenido de una carpeta del catálogo ha cambiado (cola, playlists…): quien la esté mostrando la recarga. */
    @UsedByGodot
    fun notifyCatalogChanged(parentId: String) {
        PlaybackHub.notifyCatalogChanged(parentId)
    }

    @UsedByGodot
    fun requestAudioFocus(): Boolean = focus.request()

    @UsedByGodot
    fun abandonAudioFocus() = focus.abandon()

    // ---------------------------------------------------------------- Permisos

    @UsedByGodot
    fun getAudioPermissionStatus(): Int {
        val permission = audioPermission()
        if (ContextCompat.checkSelfPermission(appContext, permission) == PackageManager.PERMISSION_GRANTED) {
            return Codes.PERM_GRANTED
        }
        val asked = appContext.getSharedPreferences(PREFS, Context.MODE_PRIVATE).getBoolean(PREF_ASKED_AUDIO, false)
        if (!asked) {
            return Codes.PERM_UNKNOWN
        }
        val activity = activity ?: return Codes.PERM_DENIED
        return if (ActivityCompat.shouldShowRequestPermissionRationale(activity, permission)) Codes.PERM_DENIED else Codes.PERM_PERMANENTLY_DENIED
    }

    /** Pide lectura de audio (y notificaciones en Android 13+). Devuelve el estado actual; el definitivo llega por permission_result. */
    @UsedByGodot
    fun requestAudioPermission(): Int {
        val current = getAudioPermissionStatus()
        if (current == Codes.PERM_GRANTED && !needsNotificationPermission()) {
            return current
        }
        val activity = activity ?: return current
        val permissions = ArrayList<String>(2)
        if (current != Codes.PERM_GRANTED) permissions.add(audioPermission())
        if (needsNotificationPermission()) permissions.add(Manifest.permission.POST_NOTIFICATIONS)
        appContext.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit().putBoolean(PREF_ASKED_AUDIO, true).apply()
        runOnHostThread { ActivityCompat.requestPermissions(activity, permissions.toTypedArray(), REQUEST_PERMISSIONS) }
        return current
    }

    private fun audioPermission(): String =
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) Manifest.permission.READ_MEDIA_AUDIO else Manifest.permission.READ_EXTERNAL_STORAGE

    private fun needsNotificationPermission(): Boolean =
        Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU &&
            ContextCompat.checkSelfPermission(appContext, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED

    // ---------------------------------------------------------------- Almacenamiento / MediaStore

    @UsedByGodot
    fun getStorageVolumes(): String = StorageVolumesHelper.toJson(appContext)

    @UsedByGodot
    fun queryMediaStoreAudio(offset: Int, limit: Int): String = mediaStore.queryAudio(offset.coerceAtLeast(0), limit.coerceIn(1, 5000))

    @UsedByGodot
    fun findMediaStoreEntry(path: String): String = mediaStore.findEntry(path)

    @UsedByGodot
    fun getMediaPath(uri: String): String = mediaStore.getPath(uri)

    @UsedByGodot
    fun deleteMedia(uri: String, requestId: Int): Int = mediaStore.delete(uri, requestId)

    @UsedByGodot
    fun renameMedia(uri: String, newDisplayName: String, requestId: Int): Int = mediaStore.rename(uri, newDisplayName, requestId)

    @UsedByGodot
    fun moveMedia(uri: String, destinationDirectory: String, requestId: Int): Int = mediaStore.move(uri, destinationDirectory, requestId)

    @UsedByGodot
    fun requestWriteConsent(uris: Array<String>, requestId: Int): Boolean = mediaStore.requestConsent(uris, false, requestId)

    @UsedByGodot
    fun requestDeleteConsent(uris: Array<String>, requestId: Int): Boolean = mediaStore.requestConsent(uris, true, requestId)

    @UsedByGodot
    fun overwriteMedia(uri: String, sourcePath: String, requestId: Int): Int = mediaStore.overwrite(uri, sourcePath, requestId)

    @UsedByGodot
    fun scanFiles(paths: Array<String>) = mediaStore.scan(paths)

    // ---------------------------------------------------------------- Utilidades

    /** Lanza el diálogo del sistema en el hilo de UI; el resultado llega a onMainActivityResult. */
    private fun launchIntentSender(sender: IntentSender, requestId: Int): Boolean {
        val activity = activity ?: return false
        pendingConsents.add(requestId)
        runOnHostThread {
            try {
                activity.startIntentSenderForResult(sender, requestId, null, 0, 0, 0)
            } catch (e: IntentSender.SendIntentException) {
                Log.w(TAG, "Consent dialog failed: ${e.message}")
                if (pendingConsents.remove(requestId)) {
                    emitSignal(SIGNAL_CONSENT.name, requestId, false)
                }
            }
        }
        return true
    }

    /**
     * Decodifica la carátula a como mucho [MAX_ARTWORK_PX] por lado. Antes solo se submuestreaba por potencias
     * de 2, y una carátula de 1000 px llegaba entera (4 MB por bitmap) a la notificación y a la sesión.
     */
    private fun decodeArtwork(bytes: ByteArray): Bitmap? {
        if (bytes.isEmpty()) return null
        return try {
            val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
            BitmapFactory.decodeByteArray(bytes, 0, bytes.size, bounds)
            if (bounds.outWidth <= 0 || bounds.outHeight <= 0) return null
            var sample = 1
            while (bounds.outWidth / (sample * 2) >= MAX_ARTWORK_PX && bounds.outHeight / (sample * 2) >= MAX_ARTWORK_PX) {
                sample *= 2
            }
            // Imágenes muy alargadas: el bucle anterior no las reduce, así que se limita también el total de píxeles.
            while (bounds.outWidth.toLong() / sample * (bounds.outHeight / sample) > MAX_ARTWORK_PIXELS) {
                sample *= 2
            }
            val decoded = BitmapFactory.decodeByteArray(bytes, 0, bytes.size, BitmapFactory.Options().apply { inSampleSize = sample })
                ?: return null
            val longest = maxOf(decoded.width, decoded.height)
            if (longest <= MAX_ARTWORK_PX) return decoded
            val scale = MAX_ARTWORK_PX.toFloat() / longest
            val scaled = Bitmap.createScaledBitmap(decoded, (decoded.width * scale).toInt().coerceAtLeast(1), (decoded.height * scale).toInt().coerceAtLeast(1), true)
            if (scaled !== decoded) decoded.recycle()
            scaled
        } catch (e: OutOfMemoryError) {
            Log.w(TAG, "Artwork too large")
            null
        } catch (e: RuntimeException) {
            Log.w(TAG, "Artwork decode failed: ${e.message}")
            null
        }
    }
}
