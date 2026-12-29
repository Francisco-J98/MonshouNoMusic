package com.monshounomusic.android

import android.content.ContentProvider
import android.content.ContentValues
import android.database.Cursor
import android.net.Uri
import android.util.Log

/**
 * Salida de audio que se reconecta sola al cambiar de altavoz, auriculares o Bluetooth (`src/main/cpp`).
 *
 * Es una `libOpenSLES.so` propia que ocupa el lugar de la del sistema solo dentro de la app. Debe cargarse antes
 * que `libgodot_android.so`: el enlazador busca primero entre las bibliotecas que la app ya tiene cargadas. De eso
 * se encarga [AudioOutputLoader].
 */
object AudioOutput {
    private const val TAG = "MonshouNoMusicAudio"

    /** "" = cargada; si no, el error. En ese caso Godot usa la salida del sistema, como hasta la 1.1.1. */
    @Volatile private var loadError: String = "not attempted"

    @Synchronized
    fun load() {
        if (loadError.isEmpty()) return
        loadError = try {
            System.loadLibrary("OpenSLES")
            nativeDescribe() // comprueba que es la nuestra y no la del sistema
            ""
        } catch (e: Throwable) {
            Log.e(TAG, "Self-healing audio output not loaded", e)
            e.toString()
        }
    }

    /** Estado y últimos sucesos de la salida, para «Copiar diagnóstico». */
    fun describe(): String = if (loadError.isEmpty()) nativeDescribe() else "salida del sistema ($loadError)"

    @JvmStatic
    private external fun nativeDescribe(): String
}

/** Android crea los proveedores antes que la actividad: carga [AudioOutput] antes que Godot. No ofrece datos. */
class AudioOutputLoader : ContentProvider() {
    override fun onCreate(): Boolean {
        AudioOutput.load()
        return true
    }

    override fun query(uri: Uri, projection: Array<String>?, selection: String?, selectionArgs: Array<String>?, sortOrder: String?): Cursor? = null
    override fun getType(uri: Uri): String? = null
    override fun insert(uri: Uri, values: ContentValues?): Uri? = null
    override fun delete(uri: Uri, selection: String?, selectionArgs: Array<String>?): Int = 0
    override fun update(uri: Uri, values: ContentValues?, selection: String?, selectionArgs: Array<String>?): Int = 0
}
