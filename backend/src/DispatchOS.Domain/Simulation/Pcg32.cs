namespace DispatchOS.Domain.Simulation;

/// <summary>
/// PCG-XSH-RR 32-bit generator (O'Neill, 2014). Used instead of <see cref="System.Random"/> so that
/// simulation output is specified by this code alone and stays reproducible across .NET versions.
/// Each tick derives an independent stream from (seed, tick), so reproducing tick N never requires
/// replaying ticks 0..N-1.
/// </summary>
public sealed class Pcg32
{
    private const ulong Multiplier = 6364136223846793005UL;
    private ulong _state;
    private readonly ulong _increment;

    public Pcg32(ulong seed, ulong stream)
    {
        _increment = (stream << 1) | 1UL;
        _state = 0;
        NextUInt();
        _state += seed;
        NextUInt();
    }

    public static Pcg32 ForTick(int seed, long tick, ulong salt = 0) =>
        new(unchecked((ulong)seed * 0x9E3779B97F4A7C15UL ^ salt), unchecked((ulong)tick));

    public uint NextUInt()
    {
        var old = _state;
        _state = unchecked(old * Multiplier + _increment);
        var xorShifted = (uint)(((old >> 18) ^ old) >> 27);
        var rot = (int)(old >> 59);
        return (xorShifted >> rot) | (xorShifted << (-rot & 31));
    }

    /// <summary>Uniform in [0, 1).</summary>
    public double NextDouble() => NextUInt() / 4294967296.0;

    /// <summary>Uniform integer in [minInclusive, maxExclusive).</summary>
    public int Next(int minInclusive, int maxExclusive)
    {
        if (maxExclusive <= minInclusive) return minInclusive;
        var range = (uint)(maxExclusive - minInclusive);
        // Lemire-style rejection to avoid modulo bias.
        var threshold = (uint)(-range % range);
        while (true)
        {
            var r = NextUInt();
            if (r >= threshold) return minInclusive + (int)(r % range);
        }
    }

    public bool Chance(double probability) => NextDouble() < probability;

    public T Pick<T>(IReadOnlyList<T> items) => items[Next(0, items.Count)];

    /// <summary>Knuth's Poisson sampler (fine for the small rates used here).</summary>
    public int Poisson(double lambda)
    {
        if (lambda <= 0) return 0;
        var l = Math.Exp(-lambda);
        var k = 0;
        var p = 1.0;
        do { k++; p *= NextDouble(); } while (p > l);
        return k - 1;
    }

    public T Weighted<T>(IReadOnlyList<(T Item, double Weight)> items)
    {
        var total = items.Sum(i => i.Weight);
        var r = NextDouble() * total;
        foreach (var (item, weight) in items)
        {
            if (r < weight) return item;
            r -= weight;
        }
        return items[^1].Item;
    }
}
