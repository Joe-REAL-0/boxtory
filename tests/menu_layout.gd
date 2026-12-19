extends SceneTree

# Run against an exported PCK: scene conversion can change an instance's anchors.
var failed := false

func _initialize() -> void:
	call_deferred("run")

func run() -> void:
	change_scene_to_file("res://scene/main.tscn")
	await scene_changed
	var menu := current_scene.get_node("SceneContent/MainMenu")
	var pause := current_scene.get_node("GlobalUI/SessionOverlay/EscapeMenu")
	root.mode = Window.MODE_WINDOWED
	for resolution: Vector2i in [Vector2i(960, 640), Vector2i(1366, 768), Vector2i(1920, 1080)]:
		root.size = resolution
		await process_frame
		await process_frame
		await check_panel(menu, "%Start", "SaveSelectPanel/Archive/Center/Card")
		await check_panel(menu, "%Settings", "SettingsPanel/Settings/Center/Card")
	menu.hide()
	pause.get_parent().show()
	pause.OpenMenu()
	await check_panel(pause, "%SaveAs", "SaveSelectPanel/Archive/Center/Card")
	await check_panel(pause, "%Settings", "SettingsPanel/Settings/Center/Card")
	if not failed:
		print("Save and settings cards fit and are centered in both menu hosts.")
	quit(1 if failed else 0)

func check_panel(host: Node, trigger: NodePath, card_path: NodePath) -> void:
	host.get_node(trigger).pressed.emit()
	await process_frame
	await process_frame
	var card: Control = host.get_node(card_path)
	var rect := card.get_global_rect()
	var view := root.get_visible_rect()
	if not card.is_visible_in_tree() or not view.encloses(rect) or rect.get_center().distance_to(view.get_center()) > 1.0:
		push_error("%s at %s: card %s, viewport %s" % [card.get_path(), root.size, rect, view])
		failed = true
	card.get_node("%Back").pressed.emit()
