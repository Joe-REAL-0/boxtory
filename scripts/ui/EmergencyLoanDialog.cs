#nullable enable
using Godot;

/// <summary>An exclusive choice for the visible session, never for a preview or detached world.</summary>
public sealed partial class EmergencyLoanDialog : Window
{
	private Control _overlay = null!;
	private Window _confirmation = null!;
	private Label _warning = null!;
	private Label _error = null!;
	private string _warningFormat = "", _errorFormat = "";
	private Label _principal = null!, _repayment = null!;
	private string _principalFormat = "", _repaymentFormat = "";
	private BlueprintActionButton _back = null!;
	private BlueprintActionButton _accept = null!;
	private BlueprintActionButton _decline = null!;
	private FactoryWorld? _offeredWorld;
	private int _offeredSlot;
	private bool _wasPaused;

	public override void _EnterTree()
	{
		_overlay = GetParent<Control>();
		_overlay.VisibilityChanged += OnOverlayVisibilityChanged;
	}

	public override void _Ready()
	{
		_principal = GetNode<Label>("%PrincipalTerms");
		_repayment = GetNode<Label>("%RepaymentTerms");
		(_principalFormat, _repaymentFormat) = (_principal.Text, _repayment.Text);
		ApplyTerms();
		_accept = GetNode<BlueprintActionButton>("%AcceptLoan");
		_decline = GetNode<BlueprintActionButton>("%DeclineLoan");
		_accept.Pressed += AcceptLoan;
		_decline.Pressed += RequestDeletion;

		_confirmation = GetNode<Window>("DeleteConfirmation");
		_warning = GetNode<Label>("%DeleteWarning");
		_error = GetNode<Label>("%DeleteError");
		(_warningFormat, _errorFormat) = (_warning.Text, _error.Text);
		_back = GetNode<BlueprintActionButton>("%CancelDeletion");
		var delete = GetNode<BlueprintActionButton>("%ConfirmDeletion");
		_back.Pressed += CancelDeletion;
		_confirmation.CloseRequested += CancelDeletion;
		_confirmation.WindowInput += input =>
		{
			if (!input.IsActionPressed("ui_cancel")) return;
			_confirmation.SetInputAsHandled();
			CancelDeletion();
		};
		delete.Pressed += ConfirmDeletion;
	}

	public override void _Notification(int what)
	{
		if (what != NotificationTranslationChanged || !IsNodeReady()) return;
		ApplyTerms();
		if (_warning.Visible) _warning.Text = L10n.Format(_warningFormat, _offeredSlot.ToString("00"));
		if (_error.Visible) _error.Text = L10n.Format(_errorFormat, _offeredSlot.ToString("00"));
	}

	private void ApplyTerms()
	{
		_principal.Text = L10n.Format(_principalFormat, FactoryWorld.EmergencyLoanPrincipal);
		_repayment.Text = L10n.Format(_repaymentFormat, FactoryWorld.EmergencyLoanRepayment);
	}

	public override void _ExitTree()
	{
		_overlay.VisibilityChanged -= OnOverlayVisibilityChanged;
		Dismiss();
	}

	private void OnOverlayVisibilityChanged()
	{
		if (!_overlay.IsVisibleInTree()) Dismiss();
	}

	public override void _Process(double delta)
	{
		var game = GameManager.Instance;
		if (_offeredWorld != null && !OfferIsCurrent(game)) Dismiss();
		if (_offeredWorld != null || !_overlay.IsVisibleInTree() || game.ActiveWorld is not { ShouldOfferEmergencyLoan: true } world) return;
		// A migration warning or other exclusive dialog must finish before this one opens.
		if (_overlay.GetLastExclusiveWindow() != _overlay.GetWindow()) return;
		_offeredWorld = world;
		_offeredSlot = game.CurrentSaveSlot;
		_wasPaused = game.IsPaused;
		game.IsPaused = true;
		PopupCentered();
		_accept.GrabFocus();
	}

	private bool OfferIsCurrent(GameManager game) => _overlay.IsVisibleInTree() && _offeredWorld != null &&
		ReferenceEquals(game.ActiveWorld, _offeredWorld) && game.CurrentSaveSlot == _offeredSlot &&
		game.IsEmergencyLoanPending;

	private void AcceptLoan()
	{
		if (!Visible || _confirmation.Visible || !OfferIsCurrent(GameManager.Instance)) return;
		if (_offeredWorld!.TryAcceptEmergencyLoan()) Dismiss();
	}

	private void RequestDeletion()
	{
		if (!Visible || _confirmation.Visible || !OfferIsCurrent(GameManager.Instance)) return;
		_warning.Text = L10n.Format(_warningFormat, _offeredSlot.ToString("00"));
		_error.Hide();
		_warning.Show();
		_confirmation.PopupCentered();
		_back.GrabFocus();
	}

	private void CancelDeletion()
	{
		_confirmation.Hide();
		if (Visible) _decline.GrabFocus();
	}

	private void ConfirmDeletion()
	{
		var game = GameManager.Instance;
		if (!_confirmation.Visible || !OfferIsCurrent(game)) return;
		if (game.TryDeclineEmergencyLoan(_offeredWorld!)) Dismiss();
		else
		{
			_warning.Hide();
			_error.Text = L10n.Format(_errorFormat, _offeredSlot.ToString("00"));
			_error.Show();
		}
	}

	private void Dismiss()
	{
		if (_offeredWorld == null) return;
		var sameWorld = ReferenceEquals(GameManager.Instance.ActiveWorld, _offeredWorld);
		_offeredWorld = null;
		_confirmation.Hide();
		Hide();
		if (sameWorld) GameManager.Instance.IsPaused = _wasPaused;
	}
}
