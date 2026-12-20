package com.monshounomusic.android

import android.graphics.Bitmap
import android.os.SystemClock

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
}
