#nullable enable
using Godot;

/// <summary>An optional offer for the active workshop, displayed in the session HUD.</summary>
public sealed partial class EmergencyLoanDialog : VBoxContainer
{
	private Control _overlay = null!, _menu = null!;
	private Label _terms = null!, _cooldown = null!;
	private FactoryWorld? _offeredWorld;
	private int _offeredSlot;
	private float _bottomInset = 64f;

	public override void _Ready()
	{
		_overlay = GetParent<Control>();
		_menu = _overlay.GetNode<Control>("EscapeMenu");
		_terms = GetNode<Label>("%Terms");
		_cooldown = GetNode<Label>("%Cooldown");
		GetNode<Button>("%AcceptLoan").Pressed += () => Choose(accept: true);
		GetNode<Button>("%DeclineLoan").Pressed += () => Choose(accept: false);
		// Keep the bottom anchor fixed when wrapped text shrinks as well as when it grows.
		MinimumSizeChanged += FitToContent;
		ApplyTerms();
	}

	public override void _Notification(int what)
	{
		if (what == NotificationTranslationChanged && IsNodeReady()) ApplyTerms();
	}

	private void ApplyTerms()
	{
		_terms.Text = L10n.Format("ui.emergency_loan_terms", FactoryWorld.EmergencyLoanPrincipal,
			FactoryWorld.EmergencyLoanRepaymentThreshold, FactoryWorld.EmergencyLoanRepayment);
		_cooldown.Text = L10n.Format("ui.emergency_loan_cooldown", FactoryWorld.AidDeclineCooldownTicks / (60 * BuildingManager.TicksPerSecond));
	}

	private void FitToContent()
	{
		OffsetTop = -_bottomInset - GetCombinedMinimumSize().Y;
		OffsetBottom = -_bottomInset;
	}

	internal void SetBuildMode(bool building)
	{
		// Clear the research chart footer normally, or the taller catalog and category bar in build mode.
		_bottomInset = building ? 324f : 64f;
		FitToContent();
	}

	public override void _Process(double delta)
	{
		var game = GameManager.Instance;
		if (!game.IsInSession || !_overlay.IsVisibleInTree() || _menu.Visible || game.ActiveWorld is not { } world ||
			(_offeredWorld != null && (!ReferenceEquals(world, _offeredWorld) || _offeredSlot != game.CurrentSaveSlot)) ||
			!world.ShouldOfferEmergencyLoan)
		{
			Dismiss();
			return;
		}
		if (_offeredWorld != null) return;
		_offeredWorld = world;
		_offeredSlot = game.CurrentSaveSlot;
		Show();
	}

	private void Choose(bool accept)
	{
		var game = GameManager.Instance;
		if (IsVisibleInTree() && !_menu.Visible && game.IsInSession && _offeredWorld is { } world &&
			ReferenceEquals(world, game.ActiveWorld) && _offeredSlot == game.CurrentSaveSlot)
		{
			if (accept) world.TryAcceptEmergencyLoan();
			else world.TryDeclineEmergencyLoan();
		}
		Dismiss();
	}

	private void Dismiss()
	{
		if (_offeredWorld == null) return;
		_offeredWorld = null;
		Hide();
	}
}
