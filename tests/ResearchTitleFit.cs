using System;
using System.Linq;
using Godot;

public partial class ResearchTitleFit : Node
{
	public override async void _Ready()
	{
		try
		{
			TranslationServer.SetLocale(L10n.Chinese);
			var nodes = ResearchManager.Nodes;
			ResearchManager.Instance.ImportUnlocks(nodes.Select(n => n.Id).ToArray(), applyGrants: false);
			var tree = GD.Load<PackedScene>("res://scene/research_tree.tscn").Instantiate<ResearchTree>();
			AddChild(tree);
			var map = tree.GetNode<Control>("%ResearchMap");
			await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
			var first = map.GetNode<Control>("FirstCard");
			var cardSize = first.Size;
			int normalSize = first.GetNode<Label>("%Title").GetThemeFontSize("font_size");
			foreach (string locale in new[] { L10n.English, L10n.Chinese })
			{
				TranslationServer.SetLocale(locale);
				await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
				await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
				var legend = tree.GetNode<Control>("MapViewport/LegendFrame/Inset/Legend");
				foreach (var (state, key) in new[] { ("Unlocked", "ui.unlocked_59c3ed"), ("Ready", "ui.ready"),
					("Queued", "ui.queued"), ("Running", "ui.researching"), ("Locked", "ui.locked_7bf7f8") })
				{
					var caption = legend.GetNode<Label>($"{state}/Caption");
					string text = caption.Atr(caption.Text);
					if (text != L10n.Text(key) || !caption.IsVisibleInTree() ||
						!caption.GetCharacterBounds(text.Length - 1).HasArea() ||
						!legend.GetGlobalRect().Encloses(caption.GetGlobalRect()) ||
						(state != "Locked" && !caption.GetThemeColor("font_color").IsEqualApprox(legend.GetNode<ColorRect>($"{state}/Lamp/Edge/Color").Color)))
						throw new InvalidOperationException($"{locale}/{state}: missing, clipped or incorrectly colored legend caption '{text}'.");
				}
				foreach (var node in nodes)
				{
					var card = map.FindChild(node.Id, recursive: true, owned: false).GetParent<Control>();
					var title = card.GetNode<Label>("%Title");
					string text = L10n.Text(node.Name);
					var font = title.GetThemeFont("font");
					int size = title.GetThemeFontSize("font_size");
					float width = title.Size.X;
					var lastGlyph = title.GetCharacterBounds(text.Length - 1);
					if (!title.IsVisibleInTree() || !lastGlyph.HasArea() || !new Rect2(Vector2.Zero, title.Size).Encloses(lastGlyph) ||
						title.GetLineCount() != 1 || font.GetStringSize(text, fontSize: size).X > width || size > normalSize ||
						(size < normalSize && font.GetStringSize(text, fontSize: size + 1).X <= width) || card.Size != cardSize)
						throw new InvalidOperationException($"{locale}/{node.Id}: '{text}', font={size}, label={title.Size}, card={card.Size}.");
				}
			}
			GD.Print($"Research title fit passed for {nodes.Count} nodes in English and Chinese.");
			GetTree().Quit();
		}
		catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
	}
}
