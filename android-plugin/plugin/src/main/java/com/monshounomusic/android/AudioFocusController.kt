package com.monshounomusic.android

import android.content.Context
import android.media.AudioManager
import androidx.media.AudioAttributesCompat
import androidx.media.AudioFocusRequestCompat
import androidx.media.AudioManagerCompat

/**
 * Foco de audio (llamadas, navegación, notificaciones). En Android 8+ el sistema atenúa
 * automáticamente (ducking) a las apps de música; en versiones anteriores llega
 * AUDIOFOCUS_LOSS_TRANSIENT_CAN_DUCK y el motor C# baja el volumen.
 */
class AudioFocusController(context: Context) {

    private val audioManager = context.getSystemService(Context.AUDIO_SERVICE) as AudioManager

    private val listener = AudioManager.OnAudioFocusChangeListener { change ->
        val mapped = when (change) {
            AudioManager.AUDIOFOCUS_GAIN -> Codes.FOCUS_GAINED
            AudioManager.AUDIOFOCUS_LOSS -> Codes.FOCUS_LOST
            AudioManager.AUDIOFOCUS_LOSS_TRANSIENT -> Codes.FOCUS_LOST_TRANSIENT
            AudioManager.AUDIOFOCUS_LOSS_TRANSIENT_CAN_DUCK -> Codes.FOCUS_LOST_TRANSIENT_CAN_DUCK
            else -> -1
        }
        if (mapped >= 0) {
            if (mapped == Codes.FOCUS_LOST) {
                hasFocus = false
            }
            PlaybackHub.sendFocus(mapped)
        }
    }

    private val request: AudioFocusRequestCompat = AudioFocusRequestCompat.Builder(AudioManagerCompat.AUDIOFOCUS_GAIN)
        .setAudioAttributes(
            AudioAttributesCompat.Builder()
                .setUsage(AudioAttributesCompat.USAGE_MEDIA)
                .setContentType(AudioAttributesCompat.CONTENT_TYPE_MUSIC)
                .build()
        )
        .setWillPauseWhenDucked(false)
        .setOnAudioFocusChangeListener(listener)
        .build()

    @Volatile var hasFocus: Boolean = false
        private set

    @Synchronized
    fun request(): Boolean {
        if (hasFocus) return true
        hasFocus = AudioManagerCompat.requestAudioFocus(audioManager, request) == AudioManager.AUDIOFOCUS_REQUEST_GRANTED
        return hasFocus
    }

    @Synchronized
    fun abandon() {
        if (!hasFocus) return
        AudioManagerCompat.abandonAudioFocusRequest(audioManager, request)
        hasFocus = false
    }
}
