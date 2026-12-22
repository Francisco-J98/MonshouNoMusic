package com.monshounomusic.android

import android.graphics.Bitmap
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.support.v4.media.MediaBrowserCompat
import android.support.v4.media.MediaDescriptionCompat
import androidx.media.MediaBrowserServiceCompat
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicInteger

/**
 * Estado compartido entre el plugin (llamado por Godot desde cualquier hilo) y el
 * [PlaybackService]. Es el único punto de acoplamiento entre ambos componentes.
 */
object PlaybackHub {

    /** Receptor de comandos (implementado por el plugin para emitir señales a Godot). */
    fun interface CommandSink {
        fun onCommand(command: Int, source: Int, argumentSeconds: Double)
    }

    /** Receptor de cambios de foco/ruido generados por el servicio. */
    fun interface FocusSink {
        fun onFocusChange(change: Int)
    }

    /** Android Auto pide los elementos de una carpeta del catálogo; la app responde con [deliverChildren]. */
    fun interface BrowseSink {
        fun onBrowse(requestId: Int, parentId: String)
    }

    /** Android Auto o el asistente piden reproducir un elemento ([Codes.PLAY_REQUEST_MEDIA_ID]) o una búsqueda. */
    fun interface PlayRequestSink {
        fun onPlayRequest(kind: Int, value: String)
    }

    data class NowPlaying(
        val title: String,
        val artist: String,
        val album: String,
        val durationMs: Long,
        val artwork: Bitmap?,
    )

    data class Playback(
        val state: Int,
        val positionMs: Long,
        val speed: Float,
        val updatedAtElapsed: Long,
    )

    @Volatile var commandSink: CommandSink? = null
    @Volatile var focusSink: FocusSink? = null
    @Volatile var browseSink: BrowseSink? = null
    @Volatile var playRequestSink: PlayRequestSink? = null

    /** El servicio se arrancó con startForegroundService (no solo enlazado por Android Auto). */
    @Volatile var serviceStarted: Boolean = false

    const val BROWSE_ROOT = "root"
    private const val BROWSE_TIMEOUT_MS = 6000L
    private const val MAX_BROWSE_ITEMS = 1000

    private val mainHandler = Handler(Looper.getMainLooper())
    private val nextBrowseId = AtomicInteger(1)
    private val pendingBrowse = ConcurrentHashMap<Int, MediaBrowserServiceCompat.Result<MutableList<MediaBrowserCompat.MediaItem>>>()
    @Volatile var nowPlaying: NowPlaying = NowPlaying("", "", "", 0L, null)
        private set
    @Volatile var playback: Playback = Playback(Codes.STATE_STOPPED, 0L, 0f, SystemClock.elapsedRealtime())
        private set

    @Volatile private var service: PlaybackService? = null

    fun attach(service: PlaybackService) {
        this.service = service
    }

    fun detach(service: PlaybackService) {
        if (this.service === service) {
            this.service = null
        }
    }

    val isServiceAttached: Boolean get() = service != null

    fun setNowPlaying(value: NowPlaying) {
        nowPlaying = value
        service?.requestRefresh()
    }

    fun setPlayback(state: Int, positionMs: Long, speed: Float) {
        playback = Playback(state, positionMs, speed, SystemClock.elapsedRealtime())
        service?.requestRefresh()
    }

    fun sendCommand(command: Int, source: Int, argumentSeconds: Double = 0.0) {
        commandSink?.onCommand(command, source, argumentSeconds)
    }

    fun sendFocus(change: Int) {
        focusSink?.onFocusChange(change)
    }

    fun stopService() {
        service?.stopFromHub()
    }

    val isAppReady: Boolean get() = commandSink != null

    /** La app (Godot) ya puede atender peticiones: se refresca el catálogo de quien esté conectado. */
    fun onAppReady() {
        service?.onAppReady()
    }

    fun notifyCatalogChanged(parentId: String) {
        service?.notifyChildrenChanged(parentId)
    }

    fun sendPlayRequest(kind: Int, value: String) {
        playRequestSink?.onPlayRequest(kind, value)
    }

    /**
     * Pide a la app los hijos de [parentId]. El resultado queda pendiente hasta [deliverChildren]; si la app
     * no está abierta o no responde a tiempo, se devuelve una lista vacía para no dejar colgado al coche.
     */
    fun requestChildren(parentId: String, result: MediaBrowserServiceCompat.Result<MutableList<MediaBrowserCompat.MediaItem>>) {
        val sink = browseSink
        if (sink == null) {
            result.sendResult(mutableListOf())
            return
        }
        result.detach()
        val id = nextBrowseId.getAndIncrement()
        pendingBrowse[id] = result
        mainHandler.postDelayed({ pendingBrowse.remove(id)?.sendResult(mutableListOf()) }, BROWSE_TIMEOUT_MS)
        try {
            sink.onBrowse(id, parentId)
        } catch (e: RuntimeException) {
            pendingBrowse.remove(id)?.sendResult(mutableListOf())
        }
    }

    fun deliverChildren(requestId: Int, ids: Array<String>, titles: Array<String>, subtitles: Array<String>, flags: IntArray) {
        val result = pendingBrowse.remove(requestId) ?: return
        val count = minOf(minOf(ids.size, titles.size), minOf(subtitles.size, flags.size), MAX_BROWSE_ITEMS)
        val items = ArrayList<MediaBrowserCompat.MediaItem>(count)
        for (i in 0 until count) {
            if (ids[i].isEmpty()) continue
            val description = MediaDescriptionCompat.Builder()
                .setMediaId(ids[i])
                .setTitle(titles[i])
                .setSubtitle(subtitles[i].ifEmpty { null })
                .build()
            var itemFlags = 0
            if (flags[i] and Codes.ITEM_BROWSABLE != 0) itemFlags = itemFlags or MediaBrowserCompat.MediaItem.FLAG_BROWSABLE
            if (flags[i] and Codes.ITEM_PLAYABLE != 0) itemFlags = itemFlags or MediaBrowserCompat.MediaItem.FLAG_PLAYABLE
            if (itemFlags == 0) continue
            items.add(MediaBrowserCompat.MediaItem(description, itemFlags))
        }
        result.sendResult(items)
    }

    /** El servicio se destruye: nadie debe quedarse esperando. */
    fun failPendingBrowse() {
        val ids = pendingBrowse.keys.toList()
        for (id in ids) {
            pendingBrowse.remove(id)?.sendResult(mutableListOf())
        }
    }
}
