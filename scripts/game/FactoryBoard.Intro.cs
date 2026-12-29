#nullable enable
using System.Collections.Generic;
using Godot;

public partial class FactoryBoard
{
	private const float RevealCellSeconds = 0.26f;
	private const float DeploySeconds = 0.42f;
	private static readonly Color GhostTint = new(0.30f, 0.68f, 1f, 0.54f);

	private sealed class DeployEffect
	{
		internal required Control GhostClip, SolidClip;
		internal required Node2D Ghost, Solid, Scan;
		internal float Elapsed;

		internal void Free()
		{
			GhostClip.QueueFree();
			SolidClip.QueueFree();
			Scan.QueueFree();
		}
	}

	private readonly Dictionary<PlacedBuilding, DeployEffect> _deploys = new();
	private readonly Dictionary<Vector2I, float> _revealStarts = new();
	private readonly Dictionary<PlacedBuilding, float> _buildingRevealReady = new();
	private Node2D? _revealNode;
	private Texture2D? _revealTexture;
	private bool _revealActive;
	private bool _lockedPlotsPendingShow;
	private bool _mapHiddenForIntro;
	private Tween? _lockedPlotsFade;
	private float _revealElapsed, _revealTotal;

	internal bool RevealPlaying => _revealActive;

	internal void HideMapForIntro()
	{
		_mapHiddenForIntro = true;
		if (_floor != null) _floor.Visible = false;
		if (_land != null) _land.Visible = false;
		Refresh();
	}

	internal void PlayReveal()
	{
		_mapHiddenForIntro = false;
		ClearIntroAnimations();
		if (_world == null || !IsInsideTree()) return;
		var owned = new HashSet<Vector2I>();
		for (int y = 0; y < _world.Height; y++)
			for (int x = 0; x < _world.Width; x++)
			{
				var cell = new Vector2I(x, y);
				if (_world.OwnsCell(cell)) owned.Add(cell);
			}
		if (owned.Count == 0) return;
		var start = new Vector2I(_world.Width / 2, _world.Height / 2);
		if (!owned.Contains(start))
		{
			float best = float.MaxValue;
			foreach (var cell in owned)
			{
				float d = (cell - start).LengthSquared();
				if (d < best) { best = d; start = cell; }
			}
		}
		var queue = new Queue<Vector2I>();
		var visited = new HashSet<Vector2I> { start };
		queue.Enqueue(start);
		int wave = 0;
		while (queue.Count > 0)
		{
			int batch = queue.Count;
			float batchStart = wave * RevealCellSeconds;
			wave++;
			for (int i = 0; i < batch; i++)
			{
				var cell = queue.Dequeue();
				_revealStarts[cell] = batchStart;
				foreach (var step in BfsSteps)
				{
					var next = cell + step;
					if (!owned.Contains(next) || !visited.Add(next)) continue;
					queue.Enqueue(next);
				}
			}
		}
		_revealTotal = wave * RevealCellSeconds;
		for (int i = 0; i < _world.Buildings.Count; i++)
		{
			var building = _world.Buildings[i];
			// Fixed corridor devices appear with the deck, not in the floor deployment wave.
			if (building.PendingPurchase || building.Kind == BuildingKind.CorridorPort) continue;
			float ready = 0f;
			for (int y = 0; y < building.Size.Y; y++)
				for (int x = 0; x < building.Size.X; x++)
				{
					var cell = building.Cell + new Vector2I(x, y);
					if (_revealStarts.TryGetValue(cell, out var t)) ready = Mathf.Max(ready, t + RevealCellSeconds);
				}
			_buildingRevealReady[building] = ready;
		}
		_revealTexture = (_floor?.TileSet?.GetSource(0) as TileSetAtlasSource)?.Texture;
		_revealElapsed = 0f;
		_revealActive = true;
		_revealNode = new Node2D { Name = "Reveal", ZIndex = 1 };
		_revealNode.Draw += DrawRevealCells;
		AddChild(_revealNode);
		if (_floor != null)
		{
			_floor.Visible = false;
			MoveChild(_revealNode, _floor.GetIndex() + 1);
		}
		if (_land != null) _land.Visible = false;
		_lockedPlotsPendingShow = true;
		Refresh();
	}

	private static readonly Vector2I[] BfsSteps =
	{
		Vector2I.Right, Vector2I.Left, Vector2I.Down, Vector2I.Up
	};

	private void DrawRevealCells()
	{
		if (_revealTexture == null || _revealNode == null) return;
		foreach (var (cell, start) in _revealStarts)
		{
			float progress = Mathf.Clamp((_revealElapsed - start) / RevealCellSeconds, 0f, 1f);
			if (progress <= 0f) continue;
			float eased = Mathf.SmoothStep(0f, 1f, progress);
			float scale = Mathf.Lerp(0.5f, 1f, eased);
			float alpha = Mathf.Clamp(progress * 1.6f, 0f, 1f);
			var center = (Vector2)cell * CellSize + Vector2.One * (CellSize * 0.5f);
			_revealNode.DrawSetTransform(center, 0f, Vector2.One * scale);
			_revealNode.DrawTextureRectRegion(
				_revealTexture,
				new Rect2(-CellSize * 0.5f, -CellSize * 0.5f, CellSize, CellSize),
				new Rect2(((cell.X + cell.Y) & 1) * CellSize, 0, CellSize, CellSize),
				new Color(1f, 1f, 1f, alpha));
			_revealNode.DrawSetTransform(Vector2.Zero, 0f, Vector2.One);
		}
	}

	private bool HiddenByReveal(PlacedBuilding building) =>
		_revealActive && _buildingRevealReady.TryGetValue(building, out var ready) && _revealElapsed < ready;

	private void OnBuildingPlaced(PlacedBuilding building)
	{
		if (_world?.At(building.Cell) != building) return;
		if (building.Kind == BuildingKind.CorridorPort)
		{
			_machinery?.QueueRedraw();
			_belts?.QueueRedraw();
			return;
		}
		if (building.PendingPurchase)
		{
			RefreshGhost(building);
			return;
		}
		RemoveGhost(building);
		if (HiddenByReveal(building) || _deploys.ContainsKey(building)) return;

		// Clip in board coordinates so rotated sprites, base plates and labels share one edge.
		Control CreateClip()
		{
			var clip = new Control { ClipContents = true, MouseFilter = MouseFilterEnum.Ignore, ZIndex = 4 };
			AddChild(clip);
			return clip;
		}
		var effect = new DeployEffect
		{
			GhostClip = CreateClip(), SolidClip = CreateClip(),
			Ghost = new Node2D { SelfModulate = GhostTint }, Solid = new Node2D(), Scan = new Node2D { ZIndex = 5 }
		};
		// Anchor both clips to fixed edges. Moving a Control and counter-moving its
		// Node2D child causes pixel jitter when Godot rounds only the Control.
		var rect = Footprint(building.Cell, building.Size);
		effect.GhostClip.Position = rect.Position;
		effect.Ghost.Position = -rect.Position;
		var bottom = new Vector2(rect.Position.X, rect.End.Y);
		var flipY = new Vector2(1f, -1f);
		effect.SolidClip.Position = bottom;
		effect.SolidClip.Scale = flipY;
		effect.Solid.Position = -bottom * flipY;
		effect.Solid.Scale = flipY;
		effect.Ghost.Draw += () => DrawDeployGhost(effect.Ghost, building);
		effect.Solid.Draw += () => DrawBuilding(effect.Solid, building);
		effect.Scan.Draw += () => effect.Scan.DrawLine(Vector2.Zero, Vector2.Right * building.Size.X * CellSize, Colors.White, 2f);
		effect.GhostClip.AddChild(effect.Ghost);
		effect.SolidClip.AddChild(effect.Solid);
		AddChild(effect.Scan);
		_deploys.Add(building, effect);
		UpdateDeploy(building, effect);
		RedrawBuildingLayers();
	}

	private static void UpdateDeploy(PlacedBuilding building, DeployEffect effect)
	{
		var rect = Footprint(building.Cell, building.Size);
		float height = rect.Size.Y * (1f - effect.Elapsed / DeploySeconds);
		var edge = rect.Position + Vector2.Down * height;
		effect.GhostClip.Size = new Vector2(rect.Size.X, height);
		effect.SolidClip.Size = new Vector2(rect.Size.X, rect.Size.Y - height);
		effect.SolidClip.Visible = height < rect.Size.Y;
		effect.Scan.Position = edge;
	}

	private void RedrawBuildingLayers()
	{
		_belts?.QueueRedraw();
		_machinery?.QueueRedraw();
		_ports?.QueueRedraw();
		_items?.QueueRedraw();
		_powerControls?.QueueRedraw();
		_placementGhost?.QueueRedraw();
	}

	private void DrawDeployGhost(CanvasItem canvas, PlacedBuilding building)
	{
		var rect = Footprint(building.Cell, building.Size);
		if (building.Kind == BuildingKind.Belt)
			DrawBelt(canvas, rect, BeltMask(building.Cell, building.Rotation, building.Mirrored, building.LogisticsInputOnly), building.Rotation, building.Mirrored, building.Definition.Variant);
		else
			DrawMachine(canvas, building.Kind, rect, building.Rotation, variant: building.Definition.Variant, mirrored: building.Mirrored);
		if (building.Blueprint is { } blueprint) DrawBoxBlueprint(canvas, rect, blueprint);
	}

	private void UpdateIntroAnimations(double delta)
	{
		float dt = (float)delta;
		if (_revealActive)
		{
			_revealElapsed += dt;
			_revealNode?.QueueRedraw();
			if (_buildingRevealReady.Count > 0)
			{
				_readyBuildings.Clear();
				foreach (var (building, ready) in _buildingRevealReady)
					if (_revealElapsed >= ready) _readyBuildings.Add(building);
				foreach (var building in _readyBuildings)
				{
					_buildingRevealReady.Remove(building);
					if (_world?.At(building.Cell) == building && !building.PendingPurchase)
						OnBuildingPlaced(building);
				}
				_readyBuildings.Clear();
			}
			if (_ghosts.Count > 0)
				foreach (var (building, node) in _ghosts)
					node.Visible = !HiddenByReveal(building);
			if (_revealElapsed >= _revealTotal)
			{
				_revealActive = false;
				_buildingRevealReady.Clear();
			}
		}
		if (_deploys.Count > 0)
		{
			foreach (var (building, effect) in _deploys)
			{
				effect.Elapsed += dt;
				if (building.PendingPurchase || _world?.At(building.Cell) != building || effect.Elapsed >= DeploySeconds)
					_deployFinished.Add(building);
				else UpdateDeploy(building, effect);
			}
			foreach (var building in _deployFinished)
			{
				_deploys[building].Free();
				_deploys.Remove(building);
			}
			if (_deployFinished.Count > 0) RedrawBuildingLayers();
			_deployFinished.Clear();
		}
		if (_lockedPlotsPendingShow && !_revealActive && _deploys.Count == 0)
		{
			_lockedPlotsPendingShow = false;
			_revealStarts.Clear();
			if (_revealNode != null)
			{
				_revealNode.QueueFree();
				_revealNode = null;
			}
			if (_floor != null) _floor.Visible = true;
			if (_land != null)
			{
				_land.Visible = true;
				var tint = _land.Modulate;
				_land.Modulate = new Color(tint.R, tint.G, tint.B, 0f);
				_lockedPlotsFade?.Kill();
				_lockedPlotsFade = _land.CreateTween().SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.Out);
				_lockedPlotsFade.TweenProperty(_land, "modulate:a", 1f, 0.35);
				_land.QueueRedraw();
			}
			Refresh();
		}
	}

	private readonly List<PlacedBuilding> _readyBuildings = new();
	private readonly List<PlacedBuilding> _deployFinished = new();

	private bool IsBuildingHidden(PlacedBuilding building) =>
		_mapHiddenForIntro || (_lockedPlotsPendingShow && building.Kind == BuildingKind.CorridorPort) ||
		building.PendingPurchase || _ghosts.ContainsKey(building) || _deploys.ContainsKey(building) || HiddenByReveal(building);

	private void ClearIntroAnimations()
	{
		_lockedPlotsFade?.Kill();
		_lockedPlotsFade = null;
		_mapHiddenForIntro = false;
		_revealActive = false;
		_revealStarts.Clear();
		_buildingRevealReady.Clear();
		foreach (var effect in _deploys.Values) effect.Free();
		_deploys.Clear();
		if (_revealNode != null)
		{
			_revealNode.QueueFree();
			_revealNode = null;
		}
		if (_floor != null) _floor.Visible = true;
		_lockedPlotsPendingShow = false;
		if (_land != null)
		{
			_land.Visible = true;
			_land.Modulate = Colors.White;
		}
	}
}
