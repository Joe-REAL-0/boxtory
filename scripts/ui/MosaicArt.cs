#nullable enable
using System;
using System.Collections.Generic;
using Godot;

internal static class MosaicArt
{
	internal readonly record struct Tile(string SourceName, Texture2D? Texture = null, Rect2 Region = default,
		BuildingKind? Machine = null, int Variant = 0)
	{
		internal string Name => Machine is { } kind && BuildingDefinition.IsTransportKind(kind)
			? $"{L10n.Text(SourceName)} Lv.{BuildingDefinition.TransportLevelFor(kind, Variant)}" : L10n.Text(SourceName);
		internal void Draw(CanvasItem canvas, Rect2 rect)
		{
			if (Machine is { } kind) FactoryBoard.DrawMachine(canvas, kind, rect, 0, variant: Variant);
			else if (Texture is { } texture)
			{
				if (Region.Size != Vector2.Zero) canvas.DrawTextureRectRegion(texture, rect, Region);
				else
				{
					Vector2 size = texture.GetSize();
					size *= Mathf.Min(rect.Size.X / size.X, rect.Size.Y / size.Y);
					canvas.DrawTextureRect(texture, new Rect2(rect.GetCenter() - size / 2, size), false);
				}
			}
		}
	}

	private static readonly (string Id, string Name)[] Symbols =
	[
		("0", "ui.digit_0"), ("1", "ui.digit_1"), ("2", "ui.digit_2"), ("3", "ui.digit_3"), ("4", "ui.digit_4"),
		("5", "ui.digit_5"), ("6", "ui.digit_6"), ("7", "ui.digit_7"), ("8", "ui.digit_8"), ("9", "ui.digit_9"),
		("plus", "ui.plus"), ("minus", "ui.minus"), ("times", "ui.times"), ("divide", "ui.divide"),
		("circle", "ui.white_circle"), ("square", "ui.white_square"), ("triangle", "ui.white_triangle"), ("diamond", "ui.white_diamond"),
		("red", "ui.red_block"), ("orange", "ui.orange_block"), ("yellow", "ui.yellow_block"), ("green", "ui.green_block"),
		("cyan", "ui.cyan_block"), ("blue", "ui.blue_block"), ("purple", "ui.purple_block")
	];
	private static readonly Dictionary<string, Tile> Palette = new(StringComparer.Ordinal);
	private static long _revision = -1;

	internal static IReadOnlyDictionary<string, Tile> Tiles
	{
		get
		{
			if (_revision == PrototypeCatalog.Revision) return Palette;
			Palette.Clear();
			var atlas = GD.Load<Texture2D>("res://assets/ui/blueprint_mosaic.svg");
			for (int i = 0; i < Symbols.Length; i++)
			{
				var (id, name) = Symbols[i];
				Palette.Add(id, new(name, atlas, new Rect2(i % 5 * 32, i / 5 * 32, 32, 32)));
			}
			Palette.Add("funds", new("ui.funds_bf5249", GD.Load<Texture2D>("res://assets/funds.svg")));
			Palette.Add("research", new("ui.research_data_e70800", GD.Load<Texture2D>("res://assets/research_data.svg")));
			foreach (var (kind, variant, name) in MachineManager.Instance.MosaicMachines)
				Palette.Add($"machine:{kind}:{variant}", new(name, Machine: kind, Variant: variant));
			foreach (string id in ItemManager.Instance.ItemIds)
				Palette.Add($"item:{id}", new(ItemManager.Instance.GetInfo(id).Name, FactoryBoard.GetItemTexture(id)));
			_revision = PrototypeCatalog.Revision;
			return Palette;
		}
	}

	internal static bool TryGet(string? id, out Tile tile)
	{
		tile = default;
		return id != null && Tiles.TryGetValue(id, out tile);
	}

	internal static int Count(BlueprintMosaic mosaic)
	{
		int count = 0;
		for (int i = 0; i < 4; i++)
			if (TryGet(mosaic.At(i), out _)) count++;
		return count;
	}

	internal static Rect2 Area(Rect2 bounds)
	{
		float side = Mathf.Min(bounds.Size.X, bounds.Size.Y);
		return new Rect2(bounds.GetCenter() - Vector2.One * (side * .5f), Vector2.One * side);
	}

	internal static void Draw(CanvasItem canvas, Rect2 bounds, BlueprintMosaic mosaic)
	{
		var style = StyleManager.Instance;
		var area = Area(bounds);
		canvas.DrawRect(area, style.SurfaceRecessed);
		int count = 0;
		Tile first = default, second = default, third = default;
		for (int i = 0; i < 4; i++)
		{
			if (!TryGet(mosaic.At(i), out var tile)) continue;
			if (count == 0) first = tile;
			else if (count == 1) second = tile;
			else if (count == 2) third = tile;
			count++;
		}
		Vector2 half = Vector2.One * (area.Size.X * .5f);
		switch (count)
		{
			case 0: return;
			case 1:
				first.Draw(canvas, area);
				return;
			case 2:
				first.Draw(canvas, area);
				var corner = new Rect2(area.End - half, half);
				canvas.DrawRect(corner, style.SurfaceRecessed);
				second.Draw(canvas, corner);
				return;
			case 3:
				first.Draw(canvas, new Rect2(area.Position + new Vector2(half.X * .5f, 0), half));
				second.Draw(canvas, new Rect2(area.Position + new Vector2(0, half.Y), half));
				third.Draw(canvas, new Rect2(area.Position + half, half));
				return;
			default:
				for (int i = 0; i < 4; i++)
					if (TryGet(mosaic.At(i), out var tile))
						tile.Draw(canvas, new Rect2(area.Position + new Vector2(i % 2, i / 2) * half, half));
				return;
		}
	}

	internal static void DrawGrid(CanvasItem canvas, Rect2 bounds, BlueprintMosaic mosaic)
	{
		var area = Area(bounds);
		canvas.DrawRect(area, StyleManager.Instance.SurfaceRecessed);
		Vector2 half = Vector2.One * (area.Size.X * .5f);
		for (int i = 0; i < 4; i++)
			if (TryGet(mosaic.At(i), out var tile))
				tile.Draw(canvas, new Rect2(area.Position + new Vector2(i % 2, i / 2) * half, half));
	}
}
