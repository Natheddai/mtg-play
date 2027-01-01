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
    /// Where the cards not taken go: "bottom", "top", or null when nothing says, and then the page and log name neither.
    /// Hideaway (702.75a, a face-down request) puts them on the bottom. Otherwise the engine's description, which does not
    /// always say it, and then the resolving card's own words: "the rest on the bottom" or "the rest on top"; a look at
    /// one top card that moves no "rest" leaves it where it is (701.20b).
    /// </summary>
    public static string? Rest(LibraryLookRequest r, string? sourceText)
    {
        if (r.FaceDown || (r.Description?.Contains("bottom", StringComparison.OrdinalIgnoreCase) ?? false)) return "bottom";
        var said = (sourceText ?? "").Split('\n')
            .Where(line => Regex.IsMatch(line, @"\b(look at|reveal) the top\b", RegexOptions.IgnoreCase))
            .Select(line =>
                Regex.IsMatch(line, @"\b(rest|other|others)\b[^.]*\bbottom\b", RegexOptions.IgnoreCase) ? "bottom"
                : Regex.IsMatch(line, @"\b(rest|other|others)\b[^.]*\bon (the )?top\b", RegexOptions.IgnoreCase) ? "top"
                : Regex.IsMatch(line, @"\btop card of your library\b", RegexOptions.IgnoreCase)
                    && !Regex.IsMatch(line, @"\b(rest|bottom)\b", RegexOptions.IgnoreCase) ? "top"
                : null)
            .Distinct().ToList();
        return said.Count == 1 ? said[0] : null;
    }

    /// <summary>The words of the card whose ability is asking, from the stack; null when it is not there.</summary>
    public static string? SourceText(LibraryLookRequest r, PlayerView v, Func<string, CardFactsView?>? factsOf)
    {
        string? source = v.Stack.LastOrDefault(s => s.SourceObjectId == r.SourceObjectId)?.DefinitionId;
        return source == null ? null : factsOf?.Invoke(source)?.Text;
    }

    public static void WriteGroups(Utf8JsonWriter w, LibraryLookRequest r, PlayerView v, Func<string, CardFactsView?>? factsOf)
    {
        if (r.Groups is not { } groups) return;
        var members = groups.Select(g => g.Select(oid => r.Cards.IndexOf(oid)).Where(i => i >= 0).ToList()).ToList();
        var facts = members.Select(g => g.Select(i => i < r.CardDefinitions.Length ? factsOf?.Invoke(r.CardDefinitions[i]) : null).ToList()).ToList();
        var names = Names(facts, SourceText(r, v, factsOf));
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
