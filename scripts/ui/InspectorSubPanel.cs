#nullable enable
using Godot;

// Auxiliary pages share the inspector's anchor, not its vertical scroll container.
internal sealed partial class InspectorSubPanel : TabContainer
{
	internal void AddPage(Control page, string title)
	{
		AddChild(page);
		int index = GetTabIdxFromControl(page);
		SetTabTitle(index, title);
		SetTabHidden(index, true);
	}

	internal void ShowPage(Control page, bool show)
	{
		int index = GetTabIdxFromControl(page);
		SetTabHidden(index, !show);
		if (show) { CurrentTab = index; Show(); }
		else
		{
			for (int i = 0; i < GetTabCount(); i++)
				if (!IsTabHidden(i)) return;
			Hide();
		}
	}

	internal void ClearPages()
	{
		Hide();
		for (int i = GetTabCount() - 1; i >= 0; i--)
		{
			var page = GetTabControl(i);
			RemoveChild(page);
			page.QueueFree();
		}
	}
}
