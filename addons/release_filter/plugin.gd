@tool
extends EditorPlugin

class ReleaseFilter extends EditorExportPlugin:
	var debug_export: bool

	func _get_name() -> String:
		# Godot runs filters alphabetically; skip C# files before the C# exporter adds them.
		return "Boxtory Release Filter"

	func _export_begin(_features: PackedStringArray, is_debug: bool, _path: String, _flags: int) -> void:
		debug_export = is_debug

	func _export_file(path: String, _type: String, _features: PackedStringArray) -> void:
		if path.begins_with("res://addons/release_filter/"):
			skip()
		elif not debug_export and (path.begins_with("res://scripts/debug/")
				or path.begins_with("res://tests/")
				or path == "res://scene/prefab/menu/debug_console.tscn"
				or path.match("res://data/localization/*/debug.po")):
			skip()

var filter := ReleaseFilter.new()

func _enter_tree() -> void:
	add_export_plugin(filter)

func _exit_tree() -> void:
	remove_export_plugin(filter)
