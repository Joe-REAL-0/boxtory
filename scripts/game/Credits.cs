#nullable enable
using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

/// <summary>Exact, signed whole credits. Digits are little-endian in base 1000.</summary>
[JsonConverter(typeof(CreditsJsonConverter))]
public readonly struct Credits : IEquatable<Credits>, IComparable<Credits>
{
	private const int Radix = 1000;
	private const int InlineCount = 7; // Every Int64, and all normal gameplay, fits without allocating.

	[InlineArray(InlineCount)]
	private struct InlineDigits { private ushort _first; }

	// Only fresh local builders are mutated. Once published, even overflow storage is read-only.
	private struct Digits
	{
		private InlineDigits _low;
		private ushort[]? _high;
		public readonly int Get(int index) => index < InlineCount ? _low[index] : _high![index - InlineCount];
		public void Set(int index, int value, int capacity)
		{
			if (index < InlineCount) _low[index] = (ushort)value;
			else (_high ??= new ushort[capacity - InlineCount])[index - InlineCount] = (ushort)value;
		}
		public readonly bool SharesHigh(in Digits other) => ReferenceEquals(_high, other._high);
	}

	private readonly Digits _digits;
	private readonly int _length; // Sign and significant digit count; default(Credits) is zero.
	private int Count => Math.Abs(_length);
	private Credits(Digits digits, int length) => (_digits, _length) = (digits, length);

	public static implicit operator Credits(int value) => (long)value;
	public static implicit operator Credits(long value)
	{
		ulong remaining = value < 0 ? unchecked(0UL - (ulong)value) : (ulong)value;
		Digits digits = default;
		int count = 0;
		while (remaining != 0)
		{
			digits.Set(count++, (int)(remaining % Radix), InlineCount);
			remaining /= Radix;
		}
		return new(digits, value < 0 ? -count : count);
	}

	internal int ToInt32Checked()
	{
		int value = 0, sign = Math.Sign(_length);
		for (int i = Count - 1; i >= 0; i--) value = checked(value * Radix + sign * _digits.Get(i));
		return value;
	}

	public int CompareTo(Credits other)
	{
		if (_length != other._length) return _length.CompareTo(other._length);
		int count = Count;
		if (_digits.SharesHigh(other._digits)) count = Math.Min(count, InlineCount);
		for (int i = count - 1; i >= 0; i--)
		{
			int cmp = _digits.Get(i) - other._digits.Get(i);
			if (cmp != 0) return _length < 0 ? -cmp : cmp;
		}
		return 0;
	}
	public bool Equals(Credits other) => CompareTo(other) == 0;
	public override bool Equals(object? obj) => obj is Credits other && Equals(other);
	public override int GetHashCode()
	{
		var hash = new HashCode();
		hash.Add(_length);
		for (int i = 0; i < Count; i++) hash.Add(_digits.Get(i));
		return hash.ToHashCode();
	}
	public static bool operator ==(Credits a, Credits b) => a.Equals(b);
	public static bool operator !=(Credits a, Credits b) => !a.Equals(b);
	public static bool operator <(Credits a, Credits b) => a.CompareTo(b) < 0;
	public static bool operator >(Credits a, Credits b) => a.CompareTo(b) > 0;
	public static bool operator <=(Credits a, Credits b) => a.CompareTo(b) <= 0;
	public static bool operator >=(Credits a, Credits b) => a.CompareTo(b) >= 0;
	public static Credits operator -(Credits value) => new(value._digits, -value._length);
	public static Credits operator -(Credits a, Credits b) => a + -b;
	public static Credits operator +(Credits a, Credits b)
	{
		if (a._length == 0) return b;
		if (b._length == 0) return a;
		bool subtract = (a._length < 0) != (b._length < 0);
		if (subtract)
		{
			int cmp = a.CompareTo(-b);
			if (cmp == 0) return default;
			if ((cmp < 0) == (a._length > 0)) (a, b) = (b, a);
		}
		else if (a.Count < b.Count) (a, b) = (b, a);
		int count = a.Count, other = b.Count, carry = 0, length = 0;
		Digits digits = default;
		for (int i = 0; i < count; i++)
		{
			int rhs = i < other ? b._digits.Get(i) : 0;
			int digit = a._digits.Get(i) + (subtract ? -rhs : rhs) + carry;
			carry = 0;
			if (digit >= Radix) { digit -= Radix; carry = 1; }
			else if (digit < 0) { digit += Radix; carry = -1; }
			if (digit == 0) continue;
			digits.Set(i, digit, count + 1);
			length = i + 1;
		}
		if (carry > 0) { digits.Set(count, carry, count + 1); length = count + 1; }
		return new(digits, a._length < 0 ? -length : length);
	}

	public static Credits operator *(Credits value, int factor)
	{
		if (factor == 0 || value._length == 0) return default;
		if (factor == 1) return value;
		if (factor == -1) return -value;
		long multiplier = Math.Abs((long)factor), carry = 0;
		int i = 0, count = value.Count;
		Digits digits = default;
		for (; i < count || carry != 0; i++)
		{
			long product = (i < count ? multiplier * value._digits.Get(i) : 0) + carry;
			digits.Set(i, (int)(product % Radix), count + 4);
			carry = product / Radix;
		}
		return new(digits, (value._length < 0) != (factor < 0) ? -i : i);
	}
	public static Credits operator *(int factor, Credits value) => value * factor;
	public static Credits operator /(Credits value, int divisor)
	{
		if (divisor == 0) throw new DivideByZeroException();
		if (divisor == 1) return value;
		if (divisor == -1) return -value;
		long magnitude = Math.Abs((long)divisor), remainder = 0;
		int count = value.Count, length = 0;
		Digits digits = default;
		for (int i = count - 1; i >= 0; i--)
		{
			long partial = remainder * Radix + value._digits.Get(i);
			int digit = (int)(partial / magnitude);
			remainder = partial % magnitude;
			if (digit == 0) continue;
			if (length == 0) length = i + 1;
			digits.Set(i, digit, length);
		}
		return new(digits, (value._length < 0) != (divisor < 0) ? -length : length);
	}

	public override string ToString()
	{
		int power = Count - 1;
		if (power < 0) return "0";
		int leading = _digits.Get(power) * Math.Sign(_length);
		if (power == 0) return leading.ToString(CultureInfo.InvariantCulture);
		int fraction = _digits.Get(power - 1);
		string suffix = Suffix(power);
		if (fraction == 0) return string.Create(CultureInfo.InvariantCulture, $"{leading}{suffix}");
		if (fraction % 100 == 0) return string.Create(CultureInfo.InvariantCulture, $"{leading}.{fraction / 100}{suffix}");
		if (fraction % 10 == 0) return string.Create(CultureInfo.InvariantCulture, $"{leading}.{fraction / 10:D2}{suffix}");
		return string.Create(CultureInfo.InvariantCulture, $"{leading}.{fraction:D3}{suffix}");
	}

	// Rates are theoretical UI estimates, never inputs to transactions.
	internal static string FormatRate(double rate)
	{
		int power = 0;
		while (rate >= Radix) { rate /= Radix; power++; }
		return string.Create(CultureInfo.InvariantCulture, $"{rate:0.###}{Suffix(power)}");
	}

	private static string Suffix(int power) => power switch
	{
		0 => "", 1 => "k", 2 => "M", 3 => "B", 4 => "T", 5 => "Q", _ => LetterSuffix(power)
	};

	private static string LetterSuffix(int power)
	{
		// Bijective base 26, skipping the single letters: aa, ab, ..., az, ba, ..., zz, aaa.
		long index = (long)power + 21;
		Span<char> buffer = stackalloc char[8];
		int start = buffer.Length;
		while (index > 0)
		{
			index--;
			buffer[--start] = (char)('a' + index % 26);
			index /= 26;
		}
		return new string(buffer[start..]);
	}

	internal static Credits ParseExact(ReadOnlySpan<char> text)
	{
		bool negative = text.StartsWith("-", StringComparison.Ordinal);
		if (negative) text = text[1..];
		if (text.IsEmpty) throw new JsonException("Expected a whole number of credits.");
		while (text.Length > 1 && text[0] == '0') text = text[1..];
		int count = (text.Length - 1) / 3 + 1;
		Digits digits = default;
		for (int end = text.Length, i = 0; end > 0; i++)
		{
			int start = Math.Max(0, end - 3), digit = 0;
			foreach (char c in text[start..end])
			{
				if (c is < '0' or > '9') throw new JsonException("Expected a whole number of credits.");
				digit = digit * 10 + c - '0';
			}
			digits.Set(i, digit, count);
			end = start;
		}
		return count == 1 && digits.Get(0) == 0 ? default : new(digits, negative ? -count : count);
	}

	internal string ToExactString()
	{
		if (_length == 0) return "0";
		int count = Count, first = _digits.Get(count - 1);
		int chars = checked((count - 1) * 3 + (first >= 100 ? 3 : first >= 10 ? 2 : 1) + (_length < 0 ? 1 : 0));
		return string.Create(chars, this, static (span, value) =>
		{
			int offset = 0;
			if (value._length < 0) span[offset++] = '-';
			for (int i = value.Count - 1; i >= 0; i--)
			{
				value._digits.Get(i).TryFormat(span[offset..], out int written, i == value.Count - 1 ? "D" : "D3", CultureInfo.InvariantCulture);
				offset += written;
			}
		});
	}
}

public sealed class CreditsJsonConverter : JsonConverter<Credits>
{
	public override Credits Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
	{
		if (reader.TokenType == JsonTokenType.String) return Credits.ParseExact(reader.GetString());
		if (reader.TokenType != JsonTokenType.Number) throw new JsonException("Expected integer credits.");
		if (reader.TryGetInt64(out long legacy)) return legacy;
		using var number = JsonDocument.ParseValue(ref reader);
		return Credits.ParseExact(number.RootElement.GetRawText());
	}
	public override void Write(Utf8JsonWriter writer, Credits value, JsonSerializerOptions options) =>
		writer.WriteStringValue(value.ToExactString());
}
