package com.monshounomusic.android

import android.content.Context
import android.os.Build
import android.os.Environment
import android.os.StatFs
import android.os.storage.StorageManager
import android.os.storage.StorageVolume
import android.util.Log
import org.json.JSONArray
import org.json.JSONObject
import java.io.File

/**
 * Volúmenes de almacenamiento montados (memoria interna, SD, USB OTG) con su ruta raíz.
 * API 30+: StorageVolume.getDirectory(). API 24–29: raíz derivada de getExternalFilesDirs()
 * (…/Android/data/<pkg>/files) emparejada con StorageManager.getStorageVolume(File), sin reflexión.
 */
object StorageVolumesHelper {

    private const val TAG = "MonshouNoMusicVolumes"

    data class Volume(val root: String, val volume: StorageVolume?)

    fun list(context: Context): List<Volume> {
        val storage = context.getSystemService(Context.STORAGE_SERVICE) as StorageManager
        val result = ArrayList<Volume>(4)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            for (v in storage.storageVolumes) {
                val dir = v.directory ?: continue
                result.add(Volume(dir.absolutePath, v))
            }
            return result
        }
        for (filesDir in context.getExternalFilesDirs(null)) {
            if (filesDir == null) continue
            val path = filesDir.absolutePath
            val index = path.indexOf("/Android/data/")
            if (index <= 0) continue
            val root = path.substring(0, index)
            result.add(Volume(root, storage.getStorageVolume(filesDir)))
        }
        if (result.isEmpty()) {
            @Suppress("DEPRECATION")
            result.add(Volume(Environment.getExternalStorageDirectory().absolutePath, null))
        }
        return result
    }

    fun toJson(context: Context): String {
        val array = JSONArray()
        for (entry in list(context)) {
            val v = entry.volume
            val state = v?.state ?: Environment.MEDIA_MOUNTED
            if (state != Environment.MEDIA_MOUNTED && state != Environment.MEDIA_MOUNTED_READ_ONLY) continue
            val description = v?.getDescription(context) ?: entry.root
            var total = 0L
            var free = 0L
            try {
                val stat = StatFs(entry.root)
                total = stat.totalBytes
                free = stat.availableBytes
            } catch (e: IllegalArgumentException) {
                Log.w(TAG, "StatFs failed for ${entry.root}")
            }
            val removable = v?.isRemovable ?: false
            array.put(
                JSONObject()
                    .put("path", entry.root)
                    .put("name", description)
                    .put("primary", v?.isPrimary ?: true)
                    .put("removable", removable)
                    .put("usb", removable && description.contains("USB", ignoreCase = true))
                    .put("writable", state == Environment.MEDIA_MOUNTED)
                    .put("total", total)
                    .put("free", free)
            )
        }
        return array.toString()
    }

    /** Raíz del volumen que contiene [path], o null si no pertenece a ninguno montado. */
    fun volumeRootOf(context: Context, path: String): String? {
        val canonical = try { File(path).canonicalPath } catch (e: java.io.IOException) { path }
        return list(context)
            .map { it.root }
            .filter { canonical == it || canonical.startsWith("$it/") }
            .maxByOrNull { it.length }
    }
}
