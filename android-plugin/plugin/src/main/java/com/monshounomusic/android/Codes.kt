package com.monshounomusic.android

/**
 * Códigos numéricos compartidos con C# (MonshouNoMusic.Core.Domain y AndroidPluginContract).
 * Cualquier cambio aquí debe reflejarse en el lado C#.
 */
object Codes {
    // MediaCommand (C#)
    const val CMD_PLAY = 1
    const val CMD_PAUSE = 2
    const val CMD_TOGGLE = 3
    const val CMD_STOP = 4
    const val CMD_NEXT = 5
    const val CMD_PREVIOUS = 6
    const val CMD_SEEK_TO = 7
    const val CMD_SEEK_RELATIVE = 8

    // MediaCommandSource (C#)
    const val SRC_MEDIA_SESSION = 1
    const val SRC_HEADSET = 2

    // AudioFocusChange (C#)
    const val FOCUS_GAINED = 0
    const val FOCUS_LOST = 1
    const val FOCUS_LOST_TRANSIENT = 2
    const val FOCUS_LOST_TRANSIENT_CAN_DUCK = 3
    const val FOCUS_BECOMING_NOISY = 4

    // PlaybackState (C#)
    const val STATE_STOPPED = 0
    const val STATE_LOADING = 1
    const val STATE_PLAYING = 2
    const val STATE_PAUSED = 3
    const val STATE_BUFFERING = 4
    const val STATE_ERROR = 5

    // PermissionStatus (C#)
    const val PERM_UNKNOWN = 0
    const val PERM_GRANTED = 1
    const val PERM_DENIED = 2
    const val PERM_PERMANENTLY_DENIED = 3

    // AndroidPluginContract.MediaOpStatus (C#)
    const val OP_OK = 0
    const val OP_CONSENT_LAUNCHED = 1
    const val OP_FAILED = 2
    const val OP_INVALID_DESTINATION = 3
    const val OP_NOT_FOUND = 4
    const val OP_DESTINATION_EXISTS = 5

    // Peticiones de reproducción desde el navegador multimedia (Android Auto, asistente)
    const val PLAY_REQUEST_MEDIA_ID = 0
    const val PLAY_REQUEST_SEARCH = 1

    // Elementos del navegador multimedia (bits)
    const val ITEM_BROWSABLE = 1
    const val ITEM_PLAYABLE = 2

    /** Salto de avance/retroceso rápido (auriculares, relojes) en segundos. */
    const val SEEK_STEP_SECONDS = 10.0
}
