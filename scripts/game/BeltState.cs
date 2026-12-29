#nullable enable
using System;

internal sealed class BeltState
{
	internal readonly ItemDefinition?[] Inputs = new ItemDefinition?[3];
	internal ItemDefinition? Output;
	internal ItemDefinition? MovingItem;
	internal int MovingPort = -1;
	internal long ReadyTick;
	// Instant deliveries already occupy the shared input while crossing the first half-cell.
	internal long IntakeReadyTick;
	internal int NextInput;
	private int _remainingInputs;
	internal bool RequestPending;

	internal bool HasWaitingItem => Inputs[0] != null || Inputs[1] != null || Inputs[2] != null;
	internal int ConnectedInputs;

	internal void BeginTick()
	{
		_remainingInputs = ConnectedInputs;
		RequestPending = false;
	}

	// Remove a direction before probing it: a deferred supplier can lose arbitration,
	// but a retry must never probe the same direction twice in this tick.
	internal int TakeNextInput()
	{
		if (RequestPending || HasWaitingItem || _remainingInputs == 0) return -1;
		int candidates = _remainingInputs & (-1 << NextInput);
		int port = System.Numerics.BitOperations.TrailingZeroCount((uint)(candidates != 0 ? candidates : _remainingInputs));
		_remainingInputs &= ~(1 << port);
		return port;
	}

	internal bool Start(long tick, int duration)
	{
		if (MovingItem != null || Output != null || tick < IntakeReadyTick) return false;
		for (int port = 0; port < Inputs.Length; port++)
		{
			if (Inputs[port] == null) continue;
			MovingItem = Inputs[port];
			Inputs[port] = null;
			IntakeReadyTick = 0;
			MovingPort = port;
			ReadyTick = checked(tick + duration);
			return true;
		}
		return false;
	}

	internal bool Settle(long tick)
	{
		if (MovingItem == null || ReadyTick > tick || Output != null) return false;
		Output = MovingItem;
		MovingItem = null;
		StopMotion();
		return true;
	}

	internal void StopMotion() { MovingPort = -1; ReadyTick = 0; }

	internal void Clear()
	{
		Array.Clear(Inputs);
		Output = MovingItem = null;
		IntakeReadyTick = 0;
		NextInput = 0;
		_remainingInputs = 0;
		RequestPending = false;
		StopMotion();
	}
}
