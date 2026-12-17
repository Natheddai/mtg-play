using System.Globalization;
using System.Text;
using System.Text.Json;

namespace MtgPlay;

/// <summary>
/// Win rates read from play records (ruling PLAY-2026-12-17-bot-v1-step2b §3): per agent and per (agent, deck), each with
/// a 95% Wilson range; a capped game is a non-win for every seat. The same numbers come from one run's records and from
/// joined shards (<see cref="Join"/>), because they are read from the records alone.
/// </summary>
public static class RunStats
{
    public sealed record Line(string Agent, string? Deck, int Seats, int Wins, double Rate, double Low, double High);

    /// <summary>95% Wilson score interval (z = 1.96) for k wins in n.</summary>
    public static (double Low, double High) Wilson(int k, int n)
    {
        if (n == 0) return (0, 0);
        const double z = 1.96;
        double p = (double)k / n, z2 = z * z;
        double den = 1 + z2 / n, centre = p + z2 / (2 * n), half = z * Math.Sqrt(p * (1 - p) / n + z2 / (4.0 * n * n));
        return ((centre - half) / den, (centre + half) / den);
    }

    /// <summary>Per agent (Deck null) and per (agent, deck): seats played, wins, rate and Wilson range. Sorted by agent,
    /// then deck (the per-agent line first).</summary>
    public static List<Line> Wins(IEnumerable<string> recordLines)
    {
        var seats = new SortedDictionary<(string, string), (int N, int W)>();
        foreach (var line in recordLines)
        {
            if (line.Length == 0) continue;
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            int? winner = root.GetProperty("winner").ValueKind == JsonValueKind.Number ? root.GetProperty("winner").GetInt32() : null;
            foreach (var s in root.GetProperty("seats").EnumerateArray())
            {
                string agent = s.GetProperty("agent").GetString()!, deck = s.GetProperty("deck").GetString()!;
                bool won = winner == s.GetProperty("seat").GetInt32();
                foreach (var key in new[] { (agent, ""), (agent, deck) })
                {
                    var (n, w) = seats.TryGetValue(key, out var v) ? v : (0, 0);
                    seats[key] = (n + 1, w + (won ? 1 : 0));
                }
            }
        }
        return seats.Select(kv =>
        {
            var (lo, hi) = Wilson(kv.Value.W, kv.Value.N);
            return new Line(kv.Key.Item1, kv.Key.Item2.Length == 0 ? null : kv.Key.Item2, kv.Value.N, kv.Value.W, (double)kv.Value.W / kv.Value.N, lo, hi);
        }).ToList();
    }

    public static string Format(Line l) => string.Create(CultureInfo.InvariantCulture,
        $"{l.Agent}{(l.Deck != null ? " as " + l.Deck : "")}: won {l.Wins} of {l.Seats} = {100 * l.Rate:F1}% (95% {100 * l.Low:F1}-{100 * l.High:F1}%)");

    public static void WriteJson(Utf8JsonWriter w, List<Line> lines)
    {
        w.WriteStartArray("wins");
        foreach (var l in lines)
        {
            w.WriteStartObject();
            w.WriteString("agent", l.Agent);
            if (l.Deck != null) w.WriteString("deck", l.Deck); else w.WriteNull("deck");
            w.WriteNumber("seats", l.Seats);
            w.WriteNumber("wins", l.Wins);
            w.WriteNumber("rate", Math.Round(l.Rate, 4));
            w.WriteNumber("wilsonLow", Math.Round(l.Low, 4));
            w.WriteNumber("wilsonHigh", Math.Round(l.High, 4));
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    public static IEnumerable<string> Lines(byte[] records) =>
        Encoding.UTF8.GetString(records).Split('\n').Where(l => l.Length > 0);

    /// <summary>
    /// Joins the records of seed-range shards into the one file an unsplit run writes: every shard's lines, ordered by
    /// game seed, with no seed twice and no gap. Records are deterministic per seed, so the result equals one run's.
    /// </summary>
    public static byte[] Join(IEnumerable<byte[]> shards)
    {
        var bySeed = new SortedDictionary<ulong, string>();
        foreach (var shard in shards)
            foreach (var line in Lines(shard))
            {
                using var doc = JsonDocument.Parse(line);
                ulong seed = doc.RootElement.GetProperty("seed").GetUInt64();
                if (!bySeed.TryAdd(seed, line)) throw new InvalidDataException($"seed {seed} is in two shards");
            }
        if (bySeed.Count == 0) throw new InvalidDataException("no records to join");
        ulong first = bySeed.Keys.First(), expect = first;
        foreach (var s in bySeed.Keys)
        {
            if (s != expect) throw new InvalidDataException($"seed {expect} is missing (next is {s})");
            expect++;
        }
        var sb = new StringBuilder();
        foreach (var l in bySeed.Values) sb.Append(l).Append('\n');
        return Encoding.UTF8.GetBytes(sb.ToString());
    }
}
