using System.Collections.Immutable;
using System.Text.Json;
using System.Text.RegularExpressions;
using MtgEngine;

namespace MtgPlay.Ui;

/// <summary>
/// What the page's card picker needs to say about a look at cards (ruling: a play-test finding, 0.14.0): what each
/// kind of card is called and where the cards not taken go. Nothing here knows a card by name.
/// </summary>
public static class CardPicker
{
    /// <summary>
    /// Where the cards not taken go. With kinds (701.20a) and hideaway (702.75a) the engine's surface says the bottom
    /// in a random order; otherwise its description says "bottom" or they stay on top (PLAYER_API §4h).
    /// </summary>
    public static string Rest(LibraryLookRequest r) =>
        r.Groups is not null || r.FaceDown || (r.Description?.Contains("bottom", StringComparison.OrdinalIgnoreCase) ?? false) ? "bottom" : "top";

    public static void WriteGroups(Utf8JsonWriter w, LibraryLookRequest r, PlayerView v, Func<string, CardFactsView?>? factsOf)
    {
        if (r.Groups is not { } groups) return;
        var members = groups.Select(g => g.Select(oid => r.Cards.IndexOf(oid)).Where(i => i >= 0).ToList()).ToList();
        var facts = members.Select(g => g.Select(i => i < r.CardDefinitions.Length ? factsOf?.Invoke(r.CardDefinitions[i]) : null).ToList()).ToList();
        string? source = v.Stack.LastOrDefault(s => s.SourceObjectId == r.SourceObjectId)?.DefinitionId;
        var names = Names(facts, source == null ? null : factsOf?.Invoke(source)?.Text);
        w.WriteStartArray("groups");
        for (int k = 0; k < members.Count; k++)
        {
            w.WriteStartObject();
            if (names[k] != null) w.WriteString("name", names[k]);
            w.WriteStartArray("cards");
            foreach (var i in members[k]) w.WriteNumberValue(i);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <summary>
    /// The engine gives the groups no names. They are read from the resolving card's own words ("a creature card and/or
    /// a land card from among them") when those give one name per group and every card of a group fits its name;
    /// otherwise a group is called by the one card type all its cards share and no other group's cards all share.
    /// Null when neither says: the page then calls it by its number.
    /// </summary>
    public static List<string?> Names(IReadOnlyList<List<CardFactsView?>> groups, string? sourceText)
    {
        static bool Is(CardFactsView f, string word) => f.Types.Concat(f.Subtypes).Contains(word, StringComparer.OrdinalIgnoreCase);
        var said = (sourceText ?? "").Split('.', '\n').Where(s => s.Contains("from among", StringComparison.OrdinalIgnoreCase))
            .Select(s => Regex.Matches(s, @"\ban? ([A-Za-z-]+(?: or [A-Za-z-]+)?) card\b").Select(m => m.Groups[1].Value).ToList())
            .FirstOrDefault(m => m.Count == groups.Count);
        if (said != null && groups.Select((g, k) => g.All(f => f != null && said[k].Split(" or ").Any(word => Is(f, word)))).All(x => x))
            return said.ToList<string?>();
        var common = groups.Select(g => g.Count == 0 || g.Any(f => f == null) ? new List<string>()
            : g.Skip(1).Aggregate(g[0]!.Types.ToList(), (all, f) => all.Where(t => Is(f!, t)).ToList())).ToList();
        return common.Select((types, k) =>
        {
            var own = types.Where(t => !common.Where((_, j) => j != k).Any(other => other.Contains(t))).ToList();
            return own.Count == 1 ? own[0].ToLowerInvariant() : null;
        }).ToList();
    }
}
