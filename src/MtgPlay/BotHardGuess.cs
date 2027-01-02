using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json;
using MtgEngine;

namespace MtgPlay;

/// <summary>
/// The cards bot-hard imagines where it can't see (P2, engine I26): its own library is its deck list less the cards it
/// sees; an opponent's hand and library are basic lands of their commander's colours at a usual land share, the rest
/// blank. Built from the seat's view and card facts and its own deck, and from nothing else.
/// </summary>
public static class BotHardGuess
{
    /// <summary>Lands per 100 unseen cards of an opponent.</summary>
    public const int LandShare = 37;

    private static readonly (string Colour, string Id, string Name)[] Basics =
    {
        ("W", "plains", "Plains"), ("U", "island", "Island"), ("B", "swamp", "Swamp"), ("R", "mountain", "Mountain"), ("G", "forest", "Forest"),
    };

    private static readonly ConditionalWeakTable<Deck, CardDatabase> Databases = new();

    /// <summary>The own deck's cards and the five basic lands.</summary>
    public static CardDatabase Database(Deck deck) => Databases.GetValue(deck, static d =>
    {
        using var doc = JsonDocument.Parse(d.CardsJson);
        var cards = doc.RootElement.EnumerateArray().Select(c => c.GetRawText()).ToList();
        var ids = doc.RootElement.EnumerateArray().Select(c => c.GetProperty("id").GetString()).ToHashSet(StringComparer.Ordinal);
        foreach (var (colour, id, name) in Basics)
            if (!ids.Contains(id))
                cards.Add($"{{\"id\":\"{id}\",\"oracleId\":\"imagined-{id}\",\"name\":\"{name}\",\"supertypes\":[\"Basic\"],\"types\":[\"Land\"],\"subtypes\":[\"{name}\"],\"colorIdentity\":[\"{colour}\"]}}");
        // A stand-in creature per colour: what an opponent may be holding. No card in particular.
        foreach (var (colour, _, _) in Basics)
            cards.Add($"{{\"id\":\"ghost_{colour}\",\"oracleId\":\"imagined-ghost-{colour}\",\"name\":\"Imagined {colour}\",\"manaCost\":\"{{2}}{{{colour}}}\",\"types\":[\"Creature\"],\"colorIdentity\":[\"{colour}\"],\"power\":3,\"toughness\":3}}");
        return DslLoader.LoadFromJson("{\"schemaVersion\":" + JsonSerializer.Serialize(d.Dsl) + ",\"cards\":[" + string.Join(",", cards) + "]}");
    });

    public static Guess Make(PlayerView view, Func<string, CardFactsView?> facts, Deck deck, ulong seed)
    {
        var rng = new SplitMix64(seed);
        var db = Database(deck);
        var seats = ImmutableArray.CreateBuilder<SeatGuess>();
        foreach (var s in view.Seats)
        {
            if (s.HasLost || s.HasLeft) continue;
            if (s.Seat == view.Seat)
            {
                var rest = deck.Library.ToList();
                foreach (var seen in view.Self.Hand.Select(c => c.DefinitionId)
                             .Concat(view.Battlefield.Where(p => p.Owner == view.Seat && !p.IsToken && p.CommanderKey == null).Select(p => p.DefinitionId))
                             .Concat(s.Graveyard.Select(c => c.DefinitionId))
                             .Concat(view.Exile.Where(c => c.Owner == view.Seat || c.Owner == null).Select(c => c.DefinitionId)))
                    rest.Remove(seen);
                seats.Add(new SeatGuess(s.Seat, default, Fill(rest, s.LibrarySize, rng), default));
                continue;
            }
            var colours = Colours(view, facts, s);
            var basics = colours.Select(c => Basics.First(b => b.Colour == c).Id).ToList();
            seats.Add(new SeatGuess(s.Seat, Unseen(basics, colours, s.HandSize, rng), Unseen(basics, colours, s.LibrarySize, rng), default));
        }
        return new Guess(db, rng.NextU64(), seats.ToImmutable());
    }

    private static List<string> Colours(PlayerView view, Func<string, CardFactsView?> facts, SeatView s) =>
        s.CommandZone.Select(c => c.DefinitionId)
            .Concat(s.CommanderCasts.IsDefaultOrEmpty ? Enumerable.Empty<string>() : s.CommanderCasts.Select(c => c.DefinitionId))
            .Concat(view.Battlefield.Where(p => p.Owner == s.Seat && p.CommanderKey != null).Select(p => p.DefinitionId))
            .Distinct(StringComparer.Ordinal)
            .SelectMany(d => facts(d) is { } f && !f.Colors.IsDefaultOrEmpty ? f.Colors : ImmutableArray<string>.Empty)
            .Where(c => Basics.Any(b => b.Colour == c)).Distinct(StringComparer.Ordinal).OrderBy(c => c, StringComparer.Ordinal).ToList();

    private static ImmutableArray<string?> Unseen(List<string> basics, List<string> colours, int count, SplitMix64 rng)
    {
        var cards = new List<string?>(count);
        int lands = basics.Count == 0 ? 0 : (count * LandShare + 50) / 100;
        for (int i = 0; i < lands; i++) cards.Add(basics[i % basics.Count]);
        int ghosts = colours.Count == 0 ? 0 : Math.Min(count - lands, count * 25 / 100);
        for (int i = 0; i < ghosts; i++) cards.Add("ghost_" + colours[i % colours.Count]);
        while (cards.Count < count) cards.Add(null);
        return Shuffled(cards, rng);
    }

    private static ImmutableArray<string?> Fill(List<string> known, int count, SplitMix64 rng)
    {
        var cards = Shuffled(known.Select(x => (string?)x).ToList(), rng).Take(count).Select(x => (string?)x).ToList();
        while (cards.Count < count) cards.Add(null);
        return Shuffled(cards, rng);
    }

    private static ImmutableArray<string?> Shuffled(List<string?> cards, SplitMix64 rng)
    {
        for (int i = cards.Count - 1; i > 0; i--)
        {
            int j = rng.NextInt(i + 1);
            (cards[i], cards[j]) = (cards[j], cards[i]);
        }
        return cards.ToImmutableArray();
    }
}
