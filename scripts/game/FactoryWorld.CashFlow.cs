#nullable enable
using System;
using System.Text.Json.Serialization;

// One bucket per simulation tick. Save buckets newest first, omitting unused older ticks.
public struct CashFlowTick
{
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public Credits NetCredits { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public long ResearchCredits { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public long ResearchData { get; set; }
	internal readonly bool IsEmpty => NetCredits == 0 && ResearchCredits == 0 && ResearchData == 0;
}

public sealed partial class FactoryWorld
{
	internal const int MinimumProductionFunds = 65; // Ore crate (20), furnace (30), market (15).
	internal const int EmergencyLoanPrincipal = 100, EmergencyLoanRepayment = 120;
	internal const int EmergencyLoanRepaymentThreshold = 300;
	private const int FlowWindow = BuildingManager.TicksPerSecond;
	internal const int AidObservationTicks = 6 * BuildingManager.TicksPerSecond;
	internal const int AidDeclineCooldownTicks = 10 * 60 * BuildingManager.TicksPerSecond;
	private readonly CashFlowTick[] _cashFlow;
	private int _ticksWithoutReceipts;
	private int _aidCooldownTicksRemaining;
	private int _flowIndex;
	internal Credits NetCreditsPerSecond { get; private set; }
	internal long ResearchCreditsPerSecond { get; private set; }
	internal long ResearchDataPerSecond { get; private set; }
	internal bool HasEmergencyLoan { get; private set; }
	internal bool ShouldOfferEmergencyLoan => !FreeBuild && !HasEmergencyLoan && _aidCooldownTicksRemaining == 0 &&
		_ticksWithoutReceipts == AidObservationTicks && Money < MinimumProductionFunds && !CanFundStarterLineBySelling();

	private bool CanFundStarterLineBySelling()
	{
		Credits funds = Money + Inventory.LiquidationValue;
		if (funds >= MinimumProductionFunds) return true;
		foreach (var building in _buildings)
		{
			if (building.PendingPurchase)
			{
				// Ghosts own no body or preloaded cargo. Only parts already deposited can be recovered.
				var deposits = building.DeliveredParts;
				if (deposits.IsEmpty || Inventory.SlotCount == 0) continue;
				if (deposits.SmallEngines != 0)
					funds += ItemManager.Instance.GetSaleValue(InstallationParts.SmallEngineId) * deposits.SmallEngines;
				if (deposits.Transceivers != 0)
					funds += ItemManager.Instance.GetSaleValue(ResearchManager.TransceiverId) * deposits.Transceivers;
			}
			else funds += building.BodyRefund + building.StoredItemValue;
			if (funds >= MinimumProductionFunds) return true;
		}
		// Do not sum RemovalRefund: it can quote the same incoming cargo on both ends of a belt.
		foreach (var (outlet, shipment) in _inFlight)
			if (ShipmentOwnsItem(outlet.Sender) && (funds += shipment.Item.LiquidationValue) >= MinimumProductionFunds) return true;
		foreach (var (cargo, _) in _processCargo.UnorderedItems)
			if ((funds += cargo.Delivery.Item.LiquidationValue) >= MinimumProductionFunds) return true;
		return false;
	}

	internal bool TryAcceptEmergencyLoan()
	{
		if (!ShouldOfferEmergencyLoan) return false;
		HasEmergencyLoan = true;
		SetMoney(Money + EmergencyLoanPrincipal, financing: true);
		return true;
	}

	internal bool TryDeclineEmergencyLoan()
	{
		if (!ShouldOfferEmergencyLoan) return false;
		_aidCooldownTicksRemaining = AidDeclineCooldownTicks;
		return true;
	}

#if BOXTORY_DEBUG
	internal void SetDebugBalance(Credits balance) => SetMoney(balance, financing: true);
#endif

	private void SetMoney(Credits balance, bool financing = false, bool saleIncome = false)
	{
		if (balance == _money) return;
		if (!FreeBuild)
		{
			// A receipt counts even if expenses make the net rate negative. The loan itself is not income.
			if (!financing && balance > _money)
			{
				_ticksWithoutReceipts = 0;
				if (saleIncome && HasEmergencyLoan && balance >= EmergencyLoanRepaymentThreshold)
				{
					HasEmergencyLoan = false;
					balance -= EmergencyLoanRepayment;
				}
			}
			var delta = balance - _money;
			_cashFlow[_flowIndex].NetCredits += delta;
			NetCreditsPerSecond += delta;
		}
		_money = balance;
		if (_boundToGameManager) GameManager.Instance.SetEconomyState(_money, _earned);
	}

	internal void BeginCashFlowTick()
	{
		if (FreeBuild) return;
		if (++_flowIndex == FlowWindow) _flowIndex = 0;
		ref var expired = ref _cashFlow[_flowIndex];
		NetCreditsPerSecond -= expired.NetCredits;
		ResearchCreditsPerSecond -= expired.ResearchCredits;
		ResearchDataPerSecond -= expired.ResearchData;
		expired = default;
		if (_ticksWithoutReceipts < AidObservationTicks) _ticksWithoutReceipts++;
		if (_aidCooldownTicksRemaining > 0) _aidCooldownTicksRemaining--;
	}

	internal void RecordResearchSpend(bool credits, int amount)
	{
		if (amount == 0 || FreeBuild) return;
		ref var tick = ref _cashFlow[_flowIndex];
		if (credits) { tick.ResearchCredits += amount; ResearchCreditsPerSecond += amount; }
		else { tick.ResearchData += amount; ResearchDataPerSecond += amount; }
	}

	private CashFlowTick[]? SaveCashFlow()
	{
		if (FreeBuild) return null;
		int oldest = FlowWindow - 1;
		while (oldest >= 0 && _cashFlow[BucketAtAge(oldest)].IsEmpty) oldest--;
		if (oldest < 0) return null;
		var ticks = new CashFlowTick[oldest + 1];
		for (int age = 0; age < ticks.Length; age++) ticks[age] = _cashFlow[BucketAtAge(age)];
		return ticks;
	}

	private int BucketAtAge(int age) => (_flowIndex + FlowWindow - age) % FlowWindow;

	private void RestoreCashFlow(FactoryWorldSaveData save)
	{
		HasEmergencyLoan = save.HasEmergencyLoan;
		if (save.TicksWithoutReceipts is < 0 or > AidObservationTicks || save.AidCooldownTicksRemaining is < 0 or > AidDeclineCooldownTicks ||
			save.RecentCashFlow is { Length: > FlowWindow })
			throw new ArgumentException("Invalid saved cash-flow or aid window.");
		_ticksWithoutReceipts = save.TicksWithoutReceipts;
		_aidCooldownTicksRemaining = save.AidCooldownTicksRemaining;
		if (save.RecentCashFlow is not { } ticks) return;
		for (int age = 0; age < ticks.Length; age++)
		{
			ref readonly var tick = ref ticks[age];
			if (tick.ResearchData < 0 || tick.ResearchCredits < 0) throw new ArgumentException("Invalid saved research spend.");
			_cashFlow[BucketAtAge(age)] = tick;
			NetCreditsPerSecond += tick.NetCredits;
			ResearchCreditsPerSecond = checked(ResearchCreditsPerSecond + tick.ResearchCredits);
			ResearchDataPerSecond = checked(ResearchDataPerSecond + tick.ResearchData);
		}
	}
}
