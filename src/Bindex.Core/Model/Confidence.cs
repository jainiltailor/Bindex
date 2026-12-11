using System.Globalization;

namespace Bindex.Core.Model;

/// <summary>
/// A confidence score between 0 and 1 attached to every link Bindex produces.
/// </summary>
public readonly record struct Confidence : IComparable<Confidence>
{
    public static readonly Confidence Certain = new(1.0);
    public static readonly Confidence None = new(0.0);

    public Confidence(double value)
    {
        if (double.IsNaN(value) || value < 0.0 || value > 1.0)
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "Confidence must be between 0 and 1.");
        }

        Value = value;
    }

    public double Value { get; }

    /// <summary>True when this score meets or exceeds the given threshold.</summary>
    public bool Meets(Confidence threshold) => Value >= threshold.Value;

    public int CompareTo(Confidence other) => Value.CompareTo(other.Value);

    public static bool operator <(Confidence left, Confidence right) => left.CompareTo(right) < 0;

    public static bool operator >(Confidence left, Confidence right) => left.CompareTo(right) > 0;

    public static bool operator <=(Confidence left, Confidence right) => left.CompareTo(right) <= 0;

    public static bool operator >=(Confidence left, Confidence right) => left.CompareTo(right) >= 0;

    public override string ToString() => Value.ToString("0.00", CultureInfo.InvariantCulture);
}
