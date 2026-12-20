extends SceneTree

# Check inherited item scenes in the exported PCK, not just the base ItemInfo.
var failed := false

func _initialize() -> void:
	call_deferred("run")

func run() -> void:
	var row := HBoxContainer.new()
	root.add_child(row)
	for prefab in [
		"common/recipe_item", "hud/hud_product_tile", "inspector/production_target_item",
		"machine/warehouse_stock_slot", "common/item_info"
	]:
		var slot = load("res://scene/prefab/%s.tscn" % prefab).instantiate()
		slot.SetItem("iron_ore", 1, false, 0)
		row.add_child(slot)
		await process_frame
		await process_frame
		check_icon(slot, prefab)
		slot.SetItem("copper_ingot", 2, false, 2)
		await process_frame
		check_icon(slot, prefab)
		var quantity: Label = slot.get_node("Quantity")
		var level: Label = slot.get_node("PackingLevel")
		var top_right := Vector2(level.get_rect().end.x, level.position.y)
		if (not quantity.is_visible_in_tree() or not level.is_visible_in_tree()
				or not quantity.get_rect().end.is_equal_approx(slot.size - Vector2(2, 2))
				or not top_right.is_equal_approx(Vector2(slot.size.x - 2, 2))):
			push_error("%s: misplaced badges %s, %s in %s" % [prefab, quantity.get_rect(), level.get_rect(), slot.size])
			failed = true
	if not failed:
		print("Item icons and badges fit their slots.")
	quit(1 if failed else 0)

func check_icon(slot: Control, prefab: String) -> void:
	var icon: TextureRect = slot.get_node("Icon")
	var bounds := Rect2(Vector2.ZERO, slot.size)
	var rect := icon.get_rect()
	# Compact and packed icons have a small intentional vertical offset.
	if (not icon.is_visible_in_tree() or not icon.texture or not rect.has_area()
			or not bounds.encloses(rect) or rect.get_center().distance_to(bounds.get_center()) > 2.0):
		push_error("%s: misplaced icon %s in %s" % [prefab, rect, bounds])
		failed = true
