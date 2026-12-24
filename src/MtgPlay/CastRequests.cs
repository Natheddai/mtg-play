using System.Collections.Immutable;
using MtgEngine;

namespace MtgPlay;

/// <summary>Helpers for the questions of PlayerApi 1.17.0-1.22.0 (modes, gift, X, a free cast, convoke, look groups).</summary>
public static class CastRequests
{
    /// <summary>§4n: the engine's plan, with the creatures it taps for convoke or improvise.</summary>
    public static ManaSourcesResponse Suggested(ManaSourcesRequest r) =>
        new ManaSourcesResponse(r.RequestId, r.PlayerIndex, r.Suggested) { Convoke = r.SuggestedConvoke };

    public static List<int> LegalModes(ChooseModesRequest r) =>
        r.Options.Where(o => o.Legal).Select(o => o.Index).ToList();

    /// <summary>§4m: at most one card from each group and no card twice, as many cards as that allows (up to MaxTake).</summary>
    public static ImmutableArray<int> FromGroups(ImmutableArray<ImmutableArray<int>> groups, int maxTake)
    {
        var holder = new Dictionary<int, int>();   // card -> group
        bool Place(int g, HashSet<int> seen)
        {
            foreach (var c in groups[g])
                if (seen.Add(c) && (!holder.TryGetValue(c, out var other) || Place(other, seen))) { holder[c] = g; return true; }
            return false;
        }
        for (int g = 0; g < groups.Length && holder.Count < maxTake; g++) Place(g, new HashSet<int>());
        return holder.OrderBy(x => x.Value).Select(x => x.Key).ToImmutableArray();
    }
}
