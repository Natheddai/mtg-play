namespace MtgPlay;

/// <summary>
/// P3: the only source of randomness in mtg-play. SplitMix64 (Steele, Lea, Flood 2014), written out here so the
/// sequence never depends on a runtime's System.Random. Integer-only: probabilities are expressed as
/// "NextInt(100) &lt; p" so no floating point is involved anywhere in a decision.
/// </summary>
public sealed class SplitMix64
{
    public const ulong Golden = 0x9E3779B97F4A7C15UL;
    private ulong _state;

    public SplitMix64(ulong seed) { _state = seed; }

    /// <summary>The SplitMix64 output finalizer applied to (x + golden): a stateless 64-bit mix.</summary>
    public static ulong Mix(ulong x)
    {
        ulong z = x + Golden;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    public ulong NextU64()
    {
        _state += Golden;
        ulong z = _state;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    /// <summary>Uniform integer in [0, n), unbiased (rejects the top partial block of 2^64).</summary>
    public int NextInt(int n)
    {
        if (n <= 0) throw new ArgumentOutOfRangeException(nameof(n), n, "bound must be positive");
        ulong un = (ulong)n;
        // Largest accepted value: the end of the last complete block of n values within [0, 2^64).
        ulong bound = ulong.MaxValue - ((ulong.MaxValue % un) + 1) % un;
        while (true)
        {
            ulong r = NextU64();
            if (r <= bound) return (int)(r % un);
        }
    }

    /// <summary>True with probability percent/100 (one draw).</summary>
    public bool Chance(int percent) => NextInt(100) < percent;

    /// <summary>
    /// The stream of one seat for one purpose in one game: mix(gameSeed, seat, purpose). Different seats and
    /// different purposes give unrelated streams, so one seat's draws never shift another's.
    /// </summary>
    public static SplitMix64 Derive(ulong gameSeed, int seat, ulong purpose)
    {
        ulong h = Mix(gameSeed);
        h = Mix(h ^ (ulong)(uint)seat);
        h = Mix(h ^ purpose);
        return new SplitMix64(h);
    }

    /// <summary>Fisher-Yates permutation: for i = n-1 down to 1, swap i with NextInt(i+1). n-1 draws.</summary>
    public T[] Permutation<T>(IReadOnlyList<T> items)
    {
        var a = new T[items.Count];
        for (int i = 0; i < a.Length; i++) a[i] = items[i];
        for (int i = a.Length - 1; i >= 1; i--)
        {
            int j = NextInt(i + 1);
            (a[i], a[j]) = (a[j], a[i]);
        }
        return a;
    }

    /// <summary>
    /// A uniformly random subset of size k, in draw order: a partial Fisher-Yates from the front
    /// (for i = 0..k-1, swap i with i + NextInt(n-i)). k draws.
    /// </summary>
    public T[] Subset<T>(IReadOnlyList<T> items, int k)
    {
        if (k < 0 || k > items.Count) throw new ArgumentOutOfRangeException(nameof(k), k, $"subset of {items.Count}");
        var a = new T[items.Count];
        for (int i = 0; i < a.Length; i++) a[i] = items[i];
        for (int i = 0; i < k; i++)
        {
            int j = i + NextInt(a.Length - i);
            (a[i], a[j]) = (a[j], a[i]);
        }
        var r = new T[k];
        Array.Copy(a, r, k);
        return r;
    }
}
