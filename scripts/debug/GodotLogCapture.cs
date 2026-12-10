#nullable enable
using System;
using System.Collections.Generic;
using Godot;

/// <summary>Logger callbacks can run concurrently on engine threads. Never touch a node or log recursively here.</summary>
internal sealed partial class GodotLogCapture : Logger
{
	internal const int MaxLines = 500;
	private const int MaxMessageLength = 2048;
	private readonly Queue<string> _pending = new(MaxLines);

	public override void _LogMessage(string message, bool error) => Append(error ? "STDERR" : "INFO", message);

	public override void _LogError(string function, string file, int line, string code, string rationale,
		bool editorNotify, int errorType, Godot.Collections.Array<ScriptBacktrace> scriptBacktraces)
	{
		string category = (ErrorType)errorType switch
		{
			ErrorType.Warning => "WARNING",
			ErrorType.Script => "SCRIPT ERROR",
			ErrorType.Shader => "SHADER ERROR",
			_ => "ERROR"
		};
		Append(category, $"{(rationale.Length == 0 ? code : rationale)} ({file}:{line} {function})");
	}

	internal void Append(string category, string message)
	{
		var text = message.AsSpan().TrimEnd('\n').TrimEnd('\r');
		string entry = text.Length > MaxMessageLength
			? $"[{category}] {text[..MaxMessageLength]}…\n"
			: $"[{category}] {text}\n";
		lock (_pending)
		{
			if (_pending.Count == MaxLines) _pending.Dequeue();
			_pending.Enqueue(entry);
		}
	}

	internal void DrainInto(List<string> batch)
	{
		lock (_pending)
			while (_pending.TryDequeue(out var entry)) batch.Add(entry);
	}

	internal void ClearPending()
	{
		lock (_pending) _pending.Clear();
	}
}
