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
	private const int FlowWindow = BuildingManager.TicksPerSecond;
	private readonly CashFlowTick[] _cashFlow;
	private int _ticksWithoutReceipts;
	private int _flowIndex;
	internal Credits NetCreditsPerSecond { get; private set; }
	internal long ResearchCreditsPerSecond { get; private set; }
	internal long ResearchDataPerSecond { get; private set; }
	internal bool HasEmergencyLoan { get; private set; }
	internal bool ShouldOfferEmergencyLoan => !FreeBuild && !HasEmergencyLoan &&
		Money < MinimumProductionFunds && _ticksWithoutReceipts == FlowWindow;

	internal bool TryAcceptEmergencyLoan()
	{
		if (!ShouldOfferEmergencyLoan) return false;
		HasEmergencyLoan = true;
		SetMoney(Money + EmergencyLoanPrincipal, financing: true);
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
				if (saleIncome && HasEmergencyLoan && balance >= EmergencyLoanRepayment)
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
		if (_ticksWithoutReceipts < FlowWindow) _ticksWithoutReceipts++;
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
		if (save.TicksWithoutReceipts is < 0 or > FlowWindow || save.RecentCashFlow is { Length: > FlowWindow })
			throw new ArgumentException("Invalid saved cash-flow window.");
		_ticksWithoutReceipts = save.TicksWithoutReceipts;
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
