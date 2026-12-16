public partial class ResearchManager
{
	internal bool TrySetDebugStoredData(int amount)
	{
		if (amount < 0 || amount > StoredDataCapacity) return false;
		StoredData = amount;
		return true;
	}
}
