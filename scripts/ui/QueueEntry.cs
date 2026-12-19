#nullable enable
using Godot;

internal static class ResearchIcon
{
	internal static (BuildingKind? Machine, Texture2D? Texture) Resolve(ResearchNode node, Texture2D fallback)
	{
		if (node.Buildings.Count > 0) return (node.Buildings[0], null);
		return (null, node.Items.Count > 0 ? FactoryBoard.GetItemTexture(node.Items[0]) : fallback);
	}
}

internal sealed partial class QueueEntry : Control
{
	[Export] public Color PerimeterColor { get; set; } = Colors.White;
	private NinePatchRect _frame = null!;
	private MachineThumbControl _machine = null!;
	private TextureRect _item = null!;
	private Label _progress = null!;
	private Texture2D _fallbackIcon = null!;
	private int _percent;
	private float _fraction;
	public ResearchNode Project { get; private set; } = null!;

	public override void _Ready()
	{
		_frame = GetNode<NinePatchRect>("%ActiveFrame");
		_progress = GetNode<Label>("%Progress");
		_machine = GetNode<MachineThumbControl>("%Icon");
		_item = GetNode<TextureRect>("%Item");
		_fallbackIcon = _item.Texture;
		_frame.Draw += DrawProgress;
	}

	public override void _Draw()
	{
		if (!_frame.Visible) StyleManager.Instance.DrawRecessedWell(this, new Rect2(Vector2.Zero, Size));
	}

	public void SetActive(bool active)
	{
		CustomMinimumSize = Vector2.One * (active ? 56 : 40);
		_progress.Visible = _frame.Visible = active;
		QueueRedraw();
	}

	public void SetNode(ResearchNode node)
	{
		Project = node;
		var (machine, texture) = ResearchIcon.Resolve(node, _fallbackIcon);
		_machine.Visible = machine.HasValue;
		_item.Visible = !machine.HasValue;
		if (machine is BuildingKind kind) _machine.Configure(kind, 0);
		else _item.Texture = texture;
	}

	public void RefreshHint(string? waitReason)
	{
		string label = L10n.Text(Project.RequiredFunds > 0 ? "ui.total_credit_cost" : "ui.data_required");
		string cost = $"{label}  {Project.RequiredProgress}";
		InfoManager.Instance.Register(this, Project.Name, waitReason == null ? cost : $"{cost}\n{waitReason}");
	}

	public void SetProgress(float fraction)
	{
		if (_fraction == fraction) return;
		_fraction = fraction;
		int percent = Mathf.Min(99, Mathf.RoundToInt(fraction * 100f));
		if (percent != _percent)
		{
			_percent = percent;
			_progress.Text = $"{percent}%";
		}
		_frame.QueueRedraw();
	}

	private void DrawProgress()
	{
		if (_fraction <= 0) return;
		var rect = new Rect2(Vector2.Zero, _frame.Size).Grow(-1);
		float remaining = 2 * (rect.Size.X + rect.Size.Y) * _fraction;
		var topRight = new Vector2(rect.End.X, rect.Position.Y);
		var bottomLeft = new Vector2(rect.Position.X, rect.End.Y);
		DrawSide(rect.Position, topRight);
		DrawSide(topRight, rect.End);
		DrawSide(rect.End, bottomLeft);
		DrawSide(bottomLeft, rect.Position);

		void DrawSide(Vector2 start, Vector2 end)
		{
			if (remaining <= 0) return;
			float length = start.DistanceTo(end);
			if (length == 0) return;
			float drawn = Mathf.Min(length, remaining);
			_frame.DrawLine(start, start.Lerp(end, drawn / length), PerimeterColor, 2);
			remaining -= drawn;
		}
	}
}
