extends SceneTree

# Run with Godot .NET: --headless --path . --script tests/belt_merge.gd
func _initialize():
	run.call_deferred()

func run():
	var scene = load("res://scene/workbench.tscn").instantiate()
	root.add_child(scene)
	scene.set_process(false)
	scene.Place(0, Vector2i(0, 2)) # Wood via the rear belt.
	scene.Place(1, Vector2i(1, 2))
	scene.SetMode(1)
	scene.Select(6) # Copper ore directly from the left of the eastbound merge.
	var rotate := InputEventKey.new()
	rotate.keycode = KEY_R
	rotate.pressed = true
	scene._UnhandledInput(rotate)
	scene.Place(6, Vector2i(2, 1))
	scene.Select(1) # Reset placement rotation to east.
	scene._Process(1.35) # Both upstream outputs have cargo before the merge opens.
	scene.Place(1, Vector2i(2, 2))
	scene.Place(3, Vector2i(3, 2))
	var sales: Array[int] = []
	for frame in range(1800):
		var before: int = scene.GetEarned()
		scene._Process(1.0 / 60.0)
		var sale: int = scene.GetEarned() - before
		if sale != 0: sales.append(sale)
	var expected: Array[int] = []
	for pair in range(10): expected.append_array([1, 2])
	print("Rear/left sales (wood=1, copper=2): ", sales)
	# Replace the exhausted sources. A connected buyer without a selected item is idle.
	scene.Place(0, Vector2i(0, 2))
	scene.Select(5)
	scene._UnhandledInput(rotate)
	scene.Place(5, Vector2i(2, 1))
	var before_idle: int = scene.GetEarned()
	scene._Process(20.0)
	var wood_sales: int = scene.GetEarned() - before_idle
	print("Wood sold with connected but idle left input: ", wood_sales)
	quit(0 if sales == expected and wood_sales == 10 else 1)
