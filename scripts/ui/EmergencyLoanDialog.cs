#nullable enable
using Godot;

/// <summary>An exclusive choice for the visible session, never for a preview or detached world.</summary>
public sealed partial class EmergencyLoanDialog : Window
{
	private Control _overlay = null!;
	private Window _confirmation = null!;
	private Label _reason = null!, _principal = null!, _repayment = null!;
	private Label _question = null!, _warning = null!, _error = null!, _confirmationHeading = null!;
	private Control _debtRecovery = null!, _menuSaveError = null!, _loanActions = null!;
	private string _reasonFormat = "", _principalFormat = "", _repaymentFormat = "";
	private string _deleteWarningFormat = "", _deleteErrorFormat = "", _deleteHeading = "";
	private Button _accept = null!, _decline = null!, _continue = null!, _restart = null!, _back = null!;
	private Button _confirmDeletion = null!, _confirmRestart = null!;
	private bool _inDebt;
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
		_reason = GetNode<Label>("%Reason");
		_reasonFormat = _reason.Text;
		_principal = GetNode<Label>("%PrincipalTerms");
		_repayment = GetNode<Label>("%RepaymentTerms");
		(_principalFormat, _repaymentFormat) = (_principal.Text, _repayment.Text);
		_question = GetNode<Label>("%Question");
		_accept = GetNode<Button>("%AcceptLoan");
		_decline = GetNode<Button>("%DeclineLoan");
		_loanActions = _accept.GetParent<Control>();
		_accept.Pressed += AcceptLoan;
		_decline.Pressed += () => RequestConfirmation(forRestart: false);
		_debtRecovery = GetNode<Control>("%DebtRecovery");
		_menuSaveError = GetNode<Control>("%MenuSaveError");
		_continue = GetNode<Button>("%ContinueProduction");
		_restart = GetNode<Button>("%RestartSlot");
		_continue.Pressed += ContinueProduction;
		_restart.Pressed += () => RequestConfirmation(forRestart: true);
		GetNode<Button>("%SaveAndReturn").Pressed += SaveAndReturn;

		_confirmation = GetNode<Window>("DeleteConfirmation");
		_warning = GetNode<Label>("%DeleteWarning");
		_error = GetNode<Label>("%DeleteError");
		_confirmationHeading = GetNode<Label>("%ConfirmationHeading");
		(_deleteWarningFormat, _deleteErrorFormat, _deleteHeading) = (_warning.Text, _error.Text, _confirmationHeading.Text);
		_back = GetNode<Button>("%CancelDeletion");
		_confirmDeletion = GetNode<Button>("%ConfirmDeletion");
		_confirmRestart = GetNode<Button>("%ConfirmRestart");
		_back.Pressed += CancelConfirmation;
		_confirmation.CloseRequested += CancelConfirmation;
		_confirmation.WindowInput += input =>
		{
			if (!input.IsActionPressed("ui_cancel")) return;
			_confirmation.SetInputAsHandled();
			CancelConfirmation();
		};
		_confirmDeletion.Pressed += () => Confirm(forRestart: false);
		_confirmRestart.Pressed += () => Confirm(forRestart: true);
		ApplyTerms();
	}


	public override void _Notification(int what)
	{
		if (what != NotificationTranslationChanged || !IsNodeReady()) return;
		ApplyTerms();
		if (_confirmation.Visible) ApplyConfirmationText();
	}

	private void ApplyTerms()
	{
		_reason.Text = L10n.Format(_reasonFormat, FactoryWorld.MinimumProductionFunds);
		_principal.Text = L10n.Format(_principalFormat, FactoryWorld.EmergencyLoanPrincipal);
		_repayment.Text = L10n.Format(_repaymentFormat, FactoryWorld.EmergencyLoanRepayment);
	}

	private void ApplyConfirmationText()
	{
		_warning.Text = L10n.Format(_inDebt ? "ui.bankruptcy_restart_warning" : _deleteWarningFormat, _offeredSlot.ToString("00"));
		if (_inDebt) _confirmationHeading.Text = _confirmation.Title = L10n.Text("ui.bankruptcy_restart_slot");
		if (_error.Visible)
			_error.Text = _inDebt ? L10n.Format("ui.could_not_save_to_slot_the_existing_save_is_unchanged", _offeredSlot)
				: L10n.Format(_deleteErrorFormat, _offeredSlot.ToString("00"));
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
		if (_offeredWorld != null)
		{
			if (OfferIsCurrent(game)) return;
			Dismiss();
		}
		if (!_overlay.IsVisibleInTree() || !game.NeedsBankruptcyDecision() || game.ActiveWorld is not { } world) return;
		// A migration warning or other exclusive dialog must finish before this one opens.
		if (_overlay.GetLastExclusiveWindow() != _overlay.GetWindow()) return;
		_offeredWorld = world;
		_offeredSlot = game.CurrentSaveSlot;
		_inDebt = world.HasEmergencyLoan;
		_principal.Visible = _repayment.Visible = _question.Visible = _loanActions.Visible = !_inDebt;
		_debtRecovery.Visible = _inDebt;
		_menuSaveError.Hide();
		_wasPaused = game.IsPaused;
		game.IsPaused = true;
		PopupCentered();
		(_inDebt ? _continue : _accept).GrabFocus();
	}

	private bool OfferIsCurrent(GameManager game) => _overlay.IsVisibleInTree() && _offeredWorld != null &&
		ReferenceEquals(game.ActiveWorld, _offeredWorld) && game.CurrentSaveSlot == _offeredSlot &&
		_offeredWorld.HasEmergencyLoan == _inDebt && game.NeedsBankruptcyDecision();

	private bool CanChoose(bool inDebt) => Visible && !_confirmation.Visible && _inDebt == inDebt && OfferIsCurrent(GameManager.Instance);

	private void AcceptLoan()
	{
		if (!CanChoose(inDebt: false)) return;
		if (_offeredWorld!.TryAcceptEmergencyLoan()) Dismiss();
	}

	private void ContinueProduction()
	{
		if (!CanChoose(inDebt: true)) return;
		GameManager.Instance.ContinueWithDebt();
		Dismiss();
	}

	private void SaveAndReturn()
	{
		if (!CanChoose(inDebt: true)) return;
		if (GameManager.Instance.TrySaveAndReturnIndebtedSession(_offeredWorld!, _offeredSlot)) Dismiss();
		else _menuSaveError.Show();
	}

	private void RequestConfirmation(bool forRestart)
	{
		if (!CanChoose(inDebt: forRestart)) return;
		_menuSaveError.Hide();
		_confirmation.Title = _confirmationHeading.Text = L10n.Text(forRestart ? "ui.bankruptcy_restart_slot" : _deleteHeading);
		_confirmDeletion.Visible = !forRestart;
		_confirmRestart.Visible = forRestart;
		_error.Hide();
		_warning.Show();
		ApplyConfirmationText();
		_confirmation.PopupCentered();
		_back.GrabFocus();
	}

	private void CancelConfirmation()
	{
		_confirmation.Hide();
		if (Visible) (_inDebt ? _restart : _decline).GrabFocus();
	}

	private void Confirm(bool forRestart)
	{
		var game = GameManager.Instance;
		if (!Visible || !_confirmation.Visible || _inDebt != forRestart || !OfferIsCurrent(game)) return;
		bool success = forRestart ? game.TryRestartIndebtedSession(_offeredWorld!, _offeredSlot)
			: game.TryDeclineEmergencyLoan(_offeredWorld!);
		if (success) Dismiss();
		else
		{
			_warning.Hide();
			_error.Show();
			ApplyConfirmationText();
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
