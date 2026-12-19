#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

// A card and its horizontal leads own one contiguous run of grid cells. Allocate
// the runs before drawing the wires: obstacles move down, not the wire up or down.
internal sealed class ResearchMapLayout
{
	internal static readonly Vector2 CardSize = new(242, 84);
	internal const float ColumnStep = 302;
	internal const float RowStep = 124;
	internal readonly Dictionary<string, Vector2> Positions = new(StringComparer.Ordinal);
	internal readonly List<(string Source, string Target, Vector2[] Points, bool Main)> Routes = new();
	internal readonly float[] LaneBounds;
	internal Vector2 Size { get; }

	private sealed class Run(ResearchNode node, int lane)
	{
		internal readonly ResearchNode Node = node;
		internal readonly int Lane = lane;
		internal int Column = -1, First, Last, Row = -1;
		internal readonly List<Run> Neighbors = [];
	}

	private sealed class Edge(Run source, Run target, int gap, bool main)
	{
		internal readonly Run Source = source, Target = target;
		internal readonly int Gap = gap;
		internal readonly bool Main = main;
		internal float TurnX;
	}

	internal ResearchMapLayout(IReadOnlyList<ResearchNode> nodes, IReadOnlyDictionary<ResearchCategory, int> lanes, Vector2? authoredCardSize = null)
	{
		var cardSize = authoredCardSize ?? CardSize;
		float columnStep = cardSize.X + ColumnStep - CardSize.X;
		float rowStep = cardSize.Y + RowStep - CardSize.Y;
		float rowGap = rowStep - cardSize.Y;
		var runs = nodes.ToDictionary(n => n.Id, n => new Run(n, lanes[n.Category]), StringComparer.Ordinal);
		Func<string, int> prerequisiteColumn = null!;
		prerequisiteColumn = id => Depth(runs[id]);
		int Depth(Run run)
		{
			if (run.Column >= 0) return run.Column;
			return run.First = run.Last = run.Column = run.Node.MapColumn(prerequisiteColumn);
		}
		var ordered = runs.Values.OrderBy(Depth).ThenBy(r => r.Node.Column).ThenBy(r => r.Node.Id, StringComparer.Ordinal).ToArray();
		var edges = new List<Edge>();
		var ancestors = new Dictionary<string, HashSet<string>>(nodes.Count, StringComparer.Ordinal);
		Run? milestone = null;
		foreach (var target in ordered)
		{
			var n = target.Node;
			var inherited = new HashSet<string>(StringComparer.Ordinal);
			foreach (string id in n.Prerequisites) inherited.UnionWith(ancestors[id]);
			foreach (string id in n.Prerequisites)
			{
				var source = runs[id];
				bool main = n.Category == ResearchCategory.Main && source == milestone;
				if (!main && inherited.Contains(id)) continue;
				// Branches off the milestone row turn immediately, leaving its spine clear.
				// Other wires stay level with their source until the target's approach.
				int gap = source.Node.Category == ResearchCategory.Main && !main ? source.Column : target.Column - 1;
				source.Last = Math.Max(source.Last, gap);
				target.First = Math.Min(target.First, gap + 1);
				source.Neighbors.Add(target);
				target.Neighbors.Add(source);
				edges.Add(new(source, target, gap, main));
			}
			inherited.UnionWith(n.Prerequisites);
			ancestors.Add(n.Id, inherited);
			if (n.Category == ResearchCategory.Main) milestone = target;
		}

		// Left-to-right interval packing. On a tie a through-wire gets its row before
		// a card in that column. A blocked card takes the next available whole row.
		Array.Sort(ordered, static (a, b) =>
		{
			int cmp = a.First.CompareTo(b.First);
			if (cmp == 0) cmp = b.Column.CompareTo(a.Column);
			if (cmp == 0) cmp = a.Node.Column.CompareTo(b.Node.Column);
			return cmp != 0 ? cmp : string.CompareOrdinal(a.Node.Id, b.Node.Id);
		});
		var rowEnds = new List<int>[lanes.Count];
		for (int i = 0; i < lanes.Count; i++) rowEnds[i] = [];
		int columnCount = 0;
		foreach (var run in ordered)
		{
			var ends = rowEnds[run.Lane];
			int row = ends.Count, bestAligned = -1;
			for (int r = 0; r < ends.Count; r++)
			{
				if (ends[r] >= run.First) continue;
				int aligned = 0;
				foreach (var neighbor in run.Neighbors)
					if (neighbor.Lane == run.Lane && neighbor.Row == r) aligned++;
				if (aligned > bestAligned) { bestAligned = aligned; row = r; }
			}
			run.Row = row;
			if (row == ends.Count) ends.Add(run.Last); else ends[row] = run.Last;
			columnCount = Math.Max(columnCount, run.Column + 1);
		}

		LaneBounds = new float[lanes.Count + 1];
		Span<int> laneStarts = stackalloc int[lanes.Count];
		int rowsBefore = 0;
		for (int lane = 0; lane < lanes.Count; lane++)
		{
			laneStarts[lane] = rowsBefore;
			rowsBefore += Math.Max(1, rowEnds[lane].Count);
			LaneBounds[lane + 1] = rowsBefore * rowStep + (lane + 1) * rowGap;
		}
		foreach (var run in ordered)
		{
			Positions.Add(run.Node.Id, new(run.Column * columnStep,
				LaneBounds[run.Lane] + rowGap + run.Row * rowStep));
			run.Row += laneStarts[run.Lane];
		}
		Size = new(Math.Max(0, columnCount - 1) * columnStep + cardSize.X, LaneBounds[^1]);

		var turns = new List<Edge>?[Math.Max(0, columnCount - 1)];
		foreach (var edge in edges)
			if (edge.Source.Row != edge.Target.Row) (turns[edge.Gap] ??= []).Add(edge);
		for (int i = 0; i < turns.Length; i++)
		{
			if (turns[i] is not { } gutter) continue;
			gutter.Sort(static (a, b) =>
			{
				bool down = a.Source.Row < a.Target.Row;
				int cmp = down.CompareTo(b.Source.Row < b.Target.Row);
				if (cmp == 0) cmp = down ? b.Source.Row.CompareTo(a.Source.Row) : a.Source.Row.CompareTo(b.Source.Row);
				return cmp != 0 ? cmp : a.Target.Row.CompareTo(b.Target.Row);
			});
			float gapWidth = columnStep - cardSize.X;
			float step = Math.Min(6, (gapWidth - 16) / Math.Max(1, gutter.Count - 1));
			float center = i * columnStep + cardSize.X + gapWidth / 2;
			for (int j = 0; j < gutter.Count; j++) gutter[j].TurnX = center + (j - (gutter.Count - 1) / 2f) * step;
		}
		foreach (var edge in edges)
		{
			string source = edge.Source.Node.Id, target = edge.Target.Node.Id;
			var start = Positions[source] + new Vector2(cardSize.X, cardSize.Y / 2);
			var end = Positions[target] + new Vector2(0, cardSize.Y / 2);
			// Horizontal entry and exit require exactly two bends when heights differ.
			Vector2[] points = start.Y == end.Y ? [start, end] : [start, new(edge.TurnX, start.Y), new(edge.TurnX, end.Y), end];
			Routes.Add((source, target, points, edge.Main));
		}
	}
}
