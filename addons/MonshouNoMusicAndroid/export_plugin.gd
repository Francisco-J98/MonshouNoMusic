@tool
extends EditorPlugin

# Pegamento de exportación (solo editor). Godot exige un EditorExportPlugin para empaquetar AARs
# de plugins Android v2; se escribe en GDScript porque es código exclusivo del editor y no forma
# parte del juego exportado (toda la lógica de la app está en C#).

var _export_plugin: AndroidExportPlugin


func _enter_tree() -> void:
	_export_plugin = AndroidExportPlugin.new()
	add_export_plugin(_export_plugin)


func _exit_tree() -> void:
	remove_export_plugin(_export_plugin)
	_export_plugin = null


class AndroidExportPlugin extends EditorExportPlugin:
	const PLUGIN_NAME := "MonshouNoMusicAndroid"

	# Deben coincidir con android-plugin/plugin/build.gradle.kts.
	const DEPENDENCIES := [
		"androidx.media:media:1.7.0",
		"androidx.core:core:1.17.0",
	]

	func _supports_platform(platform: EditorExportPlatform) -> bool:
		return platform is EditorExportPlatformAndroid

	func _get_android_libraries(platform: EditorExportPlatform, debug: bool) -> PackedStringArray:
		if debug:
			return PackedStringArray([PLUGIN_NAME + "/bin/debug/" + PLUGIN_NAME + "-debug.aar"])
		return PackedStringArray([PLUGIN_NAME + "/bin/release/" + PLUGIN_NAME + "-release.aar"])

	func _get_android_dependencies(platform: EditorExportPlatform, debug: bool) -> PackedStringArray:
		return PackedStringArray(DEPENDENCIES)

	func _get_name() -> String:
		return PLUGIN_NAME
