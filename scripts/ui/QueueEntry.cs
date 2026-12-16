#nullable enable
using Godot;

internal sealed partial class QueueEntry : Control
{
	[Export] public Color PerimeterColor { get; set; } = Colors.White;
	private NinePatchRect _frame = null!;
	private HBoxContainer _consumption = null!;
	private Label _amount = null!;
	private TextureRect _unitIcon = null!;
	private MachineThumbControl _activeMachine = null!, _waitingMachine = null!;
	private TextureRect _activeItem = null!, _waitingItem = null!;
	private Texture2D _fallbackIcon = null!;
	private bool _active, _machine;
	private float _fraction;
	private long? _shownConsumption;
	private bool? _shownFunds;
	public Label ProgressLabel { get; private set; } = null!;

	public override void _Ready()
	{
		_frame = GetNode<NinePatchRect>("%ActiveFrame");
		ProgressLabel = GetNode<Label>("%Progress");
		_consumption = GetNode<HBoxContainer>("%Consumption");
		_amount = GetNode<Label>("%Amount");
		_unitIcon = _consumption.GetNode<TextureRect>("Icon");
		_activeMachine = GetNode<MachineThumbControl>("%ActiveMachine");
		_waitingMachine = GetNode<MachineThumbControl>("%Icon");
		_activeItem = GetNode<TextureRect>("%ActiveItem");
		_waitingItem = GetNode<TextureRect>("%WaitingItem");
		_fallbackIcon = _activeItem.Texture;
		_frame.Draw += DrawProgress;
	}

	public void SetNode(ResearchNode node)
	{
		_machine = node.Buildings.Count > 0;
		if (_machine)
		{
			_activeMachine.Configure(node.Buildings[0], 0);
			_waitingMachine.Configure(node.Buildings[0], 0);
		}
		else _activeItem.Texture = _waitingItem.Texture = node.Items.Count == 0
			? _fallbackIcon : FactoryBoard.GetItemTexture(node.Items[0]);
		ShowIcons();
	}

	public void SetActive(bool active)
	{
		_active = active;
		ProgressLabel.Visible = _consumption.Visible = _frame.Visible = active;
		ShowIcons();
	}

	private void ShowIcons()
	{
		_activeMachine.Visible = _active && _machine;
		_waitingMachine.Visible = !_active && _machine;
		_activeItem.Visible = _active && !_machine;
		_waitingItem.Visible = !_active && !_machine;
	}

	public void SetConsumption(ResearchNode node, FactoryWorld? world)
	{
		bool funds = node.RequiredFunds > 0;
		long amount = funds ? world?.ResearchCreditsPerSecond ?? 0 : world?.ResearchDataPerSecond ?? 0;
		if (_shownConsumption == amount && _shownFunds == funds) return;
		if (_shownFunds != funds)
			_unitIcon.Texture = funds ? GD.Load<Texture2D>("res://assets/funds.svg") : _fallbackIcon;
		_shownFunds = funds;
		_shownConsumption = amount;
		_amount.Text = funds ? ((Credits)amount).ToString() : amount.ToString();
	}

	public void SetProgress(float fraction)
	{
		if (_fraction == fraction) return;
		_fraction = fraction;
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
