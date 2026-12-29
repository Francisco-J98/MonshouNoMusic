package com.monshounomusic.android

import android.app.RecoverableSecurityException
import android.content.ContentUris
import android.content.ContentValues
import android.content.Context
import android.content.IntentSender
import android.media.MediaScannerConnection
import android.net.Uri
import android.os.Build
import android.provider.MediaStore
import android.util.Log
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.io.FileInputStream
import java.io.FileNotFoundException
import java.io.FileOutputStream
import java.io.IOException

/**
 * Operaciones sobre MediaStore para Scoped Storage (Android 10+):
 * búsqueda por ruta, borrado, renombrado y movimiento con consentimiento del usuario.
 * Las operaciones devuelven códigos de [Codes] (OP_*). Si se lanza un diálogo del sistema,
 * el resultado llega por onMainActivityResult con el mismo requestCode.
 */
class MediaStoreHelper(private val context: Context, private val launcher: (IntentSender, Int) -> Boolean) {

    companion object {
        private const val TAG = "MonshouNoMusicMediaStore"

        /** Carpetas raíz en las que MediaStore admite ficheros de audio. */
        private val AUDIO_ROOTS = setOf(
            "Music", "Podcasts", "Ringtones", "Alarms", "Notifications", "Audiobooks", "Recordings", "Download",
        )
    }

    private val resolver get() = context.contentResolver

    private fun audioCollection(): Uri =
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            MediaStore.Audio.Media.getContentUri(MediaStore.VOLUME_EXTERNAL)
        } else {
            MediaStore.Audio.Media.EXTERNAL_CONTENT_URI
        }

    /** JSON {"id":..,"uri":".."} de la pista con esa ruta, o "" si MediaStore no la conoce. */
    @Suppress("DEPRECATION")
    fun findEntry(path: String): String {
        val collection = audioCollection()
        try {
            resolver.query(collection, arrayOf(MediaStore.Audio.Media._ID), "${MediaStore.Audio.Media.DATA} = ?", arrayOf(path), null)?.use { cursor ->
                if (cursor.moveToFirst()) {
                    val id = cursor.getLong(0)
                    return JSONObject()
                        .put("id", id)
                        .put("uri", ContentUris.withAppendedId(collection, id).toString())
                        .toString()
                }
            }
        } catch (e: RuntimeException) {
            Log.w(TAG, "findEntry failed: ${e.message}")
        }
        return ""
    }

    @Suppress("DEPRECATION")
    fun getPath(uri: String): String {
        try {
            resolver.query(Uri.parse(uri), arrayOf(MediaStore.Audio.Media.DATA), null, null, null)?.use { cursor ->
                if (cursor.moveToFirst()) {
                    return cursor.getString(0) ?: ""
                }
            }
        } catch (e: RuntimeException) {
            Log.w(TAG, "getPath failed: ${e.message}")
        }
        return ""
    }

    /** Página de la colección de audio: [{"id","path","size","modified","duration"}]. */
    @Suppress("DEPRECATION")
    fun queryAudio(offset: Int, limit: Int): String {
        val result = JSONArray()
        val projection = arrayOf(
            MediaStore.Audio.Media._ID,
            MediaStore.Audio.Media.DATA,
            MediaStore.Audio.Media.SIZE,
            MediaStore.Audio.Media.DATE_MODIFIED,
            MediaStore.Audio.Media.DURATION,
        )
        try {
            resolver.query(audioCollection(), projection, null, null, "${MediaStore.Audio.Media._ID} ASC")?.use { cursor ->
                if (offset > 0 && !cursor.moveToPosition(offset - 1)) return "[]"
                var count = 0
                while (count < limit && cursor.moveToNext()) {
                    result.put(
                        JSONObject()
                            .put("id", cursor.getLong(0))
                            .put("path", cursor.getString(1) ?: "")
                            .put("size", cursor.getLong(2))
                            .put("modified", cursor.getLong(3))
                            .put("duration", cursor.getLong(4))
                    )
                    count++
                }
            }
        } catch (e: RuntimeException) {
            Log.w(TAG, "queryAudio failed: ${e.message}")
        }
        return result.toString()
    }

    fun delete(uri: String, requestId: Int): Int {
        val parsed = Uri.parse(uri)
        return try {
            if (resolver.delete(parsed, null, null) > 0) Codes.OP_OK else Codes.OP_NOT_FOUND
        } catch (e: SecurityException) {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                launchOrFail(MediaStore.createDeleteRequest(resolver, listOf(parsed)).intentSender, requestId)
            } else {
                recover(e, requestId)
            }
        } catch (e: RuntimeException) {
            Log.w(TAG, "delete failed: ${e.message}")
            Codes.OP_FAILED
        }
    }

    fun rename(uri: String, newDisplayName: String, requestId: Int): Int {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.Q) return Codes.OP_FAILED
        if (newDisplayName.isBlank() || newDisplayName.contains('/')) return Codes.OP_INVALID_DESTINATION
        val current = getPath(uri)
        if (current.isNotEmpty() && File(File(current).parentFile, newDisplayName).exists()) {
            return Codes.OP_DESTINATION_EXISTS
        }
        val values = ContentValues().apply { put(MediaStore.MediaColumns.DISPLAY_NAME, newDisplayName) }
        return update(uri, values, requestId)
    }

    fun move(uri: String, destinationDirectory: String, requestId: Int): Int {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.Q) return Codes.OP_FAILED
        val current = getPath(uri)
        if (current.isEmpty()) return Codes.OP_NOT_FOUND
        val sourceRoot = StorageVolumesHelper.volumeRootOf(context, current) ?: return Codes.OP_INVALID_DESTINATION
        val destRoot = StorageVolumesHelper.volumeRootOf(context, destinationDirectory) ?: return Codes.OP_INVALID_DESTINATION
        if (sourceRoot != destRoot) {
            // MediaStore no mueve entre volúmenes (memoria interna ↔ SD) mediante update().
            return Codes.OP_INVALID_DESTINATION
        }
        val relative = destinationDirectory.removePrefix(destRoot).trim('/')
        val top = relative.substringBefore('/')
        if (relative.isEmpty() || top !in AUDIO_ROOTS) return Codes.OP_INVALID_DESTINATION
        if (File(destinationDirectory, File(current).name).exists()) return Codes.OP_DESTINATION_EXISTS
        val values = ContentValues().apply { put(MediaStore.MediaColumns.RELATIVE_PATH, "$relative/") }
        return update(uri, values, requestId)
    }

    private fun update(uri: String, values: ContentValues, requestId: Int): Int {
        val parsed = Uri.parse(uri)
        return try {
            if (resolver.update(parsed, values, null, null) > 0) Codes.OP_OK else Codes.OP_NOT_FOUND
        } catch (e: SecurityException) {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                launchOrFail(MediaStore.createWriteRequest(resolver, listOf(parsed)).intentSender, requestId)
            } else {
                recover(e, requestId)
            }
        } catch (e: RuntimeException) {
            Log.w(TAG, "update failed: ${e.message}")
            Codes.OP_FAILED
        }
    }

    /**
     * Sustituye el contenido de un elemento MediaStore por [sourcePath] (fichero ya verificado en la
     * caché de la app). Modo "rwt": truncar y escribir. Si el fichero pertenece a otra app se lanza
     * el diálogo createWriteRequest (API 30+) o la RecoverableSecurityException (API 29) y la llamada
     * se repite tras la aceptación. Se ejecuta en un hilo de fondo (lo invoca C# desde el pool).
     */
    fun overwrite(uri: String, sourcePath: String, requestId: Int): Int {
        val source = File(sourcePath)
        if (!source.isFile) return Codes.OP_NOT_FOUND
        val parsed = Uri.parse(uri)
        return try {
            val pfd = resolver.openFileDescriptor(parsed, "rwt") ?: return Codes.OP_NOT_FOUND
            pfd.use { descriptor ->
                FileOutputStream(descriptor.fileDescriptor).use { out ->
                    FileInputStream(source).use { input -> input.copyTo(out, 256 * 1024) }
                    out.flush()
                    out.fd.sync()
                }
            }
            Codes.OP_OK
        } catch (e: SecurityException) {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                launchOrFail(MediaStore.createWriteRequest(resolver, listOf(parsed)).intentSender, requestId)
            } else {
                recover(e, requestId)
            }
        } catch (e: FileNotFoundException) {
            Log.w(TAG, "overwrite: not found ${e.message}")
            Codes.OP_NOT_FOUND
        } catch (e: IOException) {
            Log.w(TAG, "overwrite failed: ${e.message}")
            Codes.OP_FAILED
        } catch (e: RuntimeException) {
            Log.w(TAG, "overwrite failed: ${e.message}")
            Codes.OP_FAILED
        }
    }

    /** Consentimiento por lote (Android 11+). */
    fun requestConsent(uris: Array<String>, forDelete: Boolean, requestId: Int): Boolean {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.R || uris.isEmpty()) return false
        val list = uris.map { Uri.parse(it) }
        val pending = if (forDelete) MediaStore.createDeleteRequest(resolver, list) else MediaStore.createWriteRequest(resolver, list)
        return launcher(pending.intentSender, requestId)
    }

    fun scan(paths: Array<String>) {
        if (paths.isEmpty()) return
        MediaScannerConnection.scanFile(context, paths, null, null)
    }

    private fun recover(e: SecurityException, requestId: Int): Int {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q && e is RecoverableSecurityException) {
            return launchOrFail(e.userAction.actionIntent.intentSender, requestId)
        }
        Log.w(TAG, "Permission denied: ${e.message}")
        return Codes.OP_FAILED
    }

    private fun launchOrFail(sender: IntentSender, requestId: Int): Int =
        if (launcher(sender, requestId)) Codes.OP_CONSENT_LAUNCHED else Codes.OP_FAILED
}
