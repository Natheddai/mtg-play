using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MtgEngine;

namespace MtgPlay;

/// <summary>One compiler deck file, resolved into what NewGameOptions needs.</summary>
public sealed class Deck
{
    public required string Name { get; init; }            // file stem: dain, frodo, ...
    public required string Sha256 { get; init; }          // of the deck file's bytes
    public required string CommanderName { get; init; }
    public required string CommanderId { get; init; }
    public required IReadOnlyList<string> ColorIdentity { get; init; }
    /// <summary>The 99 non-commander card ids, in decklist order, copies expanded, stand-ins applied.</summary>
    public required IReadOnlyList<string> Library { get; init; }
    /// <summary>Card id per stand-in copy, in the order they were assigned (for tests).</summary>
    public required IReadOnlyList<string> StandIns { get; init; }
    public required CardDatabase Cards { get; init; }
    public required string CardsJson { get; init; }       // the deck's `cards` array, raw
    public required string Dsl { get; init; }
}

public sealed class DeckError : Exception
{
    public DeckError(string message) : base(message) { }
}

public static class Decks
{
    public static readonly string[] DefaultSeats = { "dain", "frodo", "slow_samurai", "vrondiss" };

    private static readonly Dictionary<string, string> BasicSubtype = new()
    {
        ["W"] = "Plains", ["U"] = "Island", ["B"] = "Swamp", ["R"] = "Mountain", ["G"] = "Forest",
    };

    public static string Sha256Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    public static string Sha256Hex(string utf8) => Sha256Hex(Encoding.UTF8.GetBytes(utf8));

    /// <summary>The part of a decklist name before " // " (an Adventure is "A // B" in list, "A" in cards).</summary>
    public static string CardKey(string listName)
    {
        int i = listName.IndexOf(" // ", StringComparison.Ordinal);
        return i < 0 ? listName : listName.Substring(0, i);
    }

    public static Deck Load(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        string name = Path.GetFileNameWithoutExtension(path);
        return Parse(name, bytes);
    }

    public static Deck Parse(string name, byte[] bytes)
    {
        using var doc = JsonDocument.Parse(bytes);
        var root = doc.RootElement;
        string dsl = root.GetProperty("dsl").GetString() ?? throw new DeckError($"{name}: no dsl");
        string commander = root.GetProperty("commander").GetString() ?? throw new DeckError($"{name}: no commander");
        var identity = root.GetProperty("colorIdentity").EnumerateArray().Select(e => e.GetString()!).ToList();
        var cardsEl = root.GetProperty("cards");
        string cardsJson = cardsEl.GetRawText();

        // name -> id, and the deck's own compiled basics by subtype.
        var idByName = new Dictionary<string, string>(StringComparer.Ordinal);
        var basicBySubtype = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var c in cardsEl.EnumerateArray())
        {
            string id = c.GetProperty("id").GetString()!;
            string cname = c.GetProperty("name").GetString()!;
            idByName[cname] = id;
            bool basic = c.TryGetProperty("supertypes", out var st) && st.EnumerateArray().Any(x => x.GetString() == "Basic");
            if (basic && c.TryGetProperty("subtypes", out var sub))
                foreach (var s in sub.EnumerateArray()) basicBySubtype[s.GetString()!] = id;
        }

        string BasicFor(string colour)
        {
            if (!BasicSubtype.TryGetValue(colour, out var sub))
                throw new DeckError($"{name}: colour '{colour}' has no basic land type");
            if (!basicBySubtype.TryGetValue(sub, out var id))
                throw new DeckError($"{name}: no compiled basic {sub} in the deck's cards");
            return id;
        }

        if (identity.Count < 1 || identity.Count > 2)
            throw new DeckError($"{name}: stand-in rule covers 1 or 2 colours, deck has {identity.Count}");

        string? commanderId = null;
        var library = new List<string>();
        var standIns = new List<string>();
        int standInCopy = 0; // copies counted one at a time across the whole deck
        foreach (var line in root.GetProperty("list").EnumerateArray())
        {
            string lname = line.GetProperty("name").GetString()!;
            int count = line.GetProperty("count").GetInt32();
            string status = line.GetProperty("status").GetString()!;
            string key = CardKey(lname);
            bool isCommander = key == CardKey(commander);

            if (isCommander)
            {
                if (status != "supported")
                    throw new DeckError($"{name}: commander '{commander}' is not supported (status {status})");
                if (!idByName.TryGetValue(key, out var cid))
                    throw new DeckError($"{name}: commander '{commander}' has no compiled card");
                if (count != 1) throw new DeckError($"{name}: commander line count {count}");
                commanderId = cid;
                continue;
            }

            for (int k = 0; k < count; k++)
            {
                if (status == "supported")
                {
                    if (!idByName.TryGetValue(key, out var id))
                        throw new DeckError($"{name}: supported line '{lname}' has no compiled card '{key}'");
                    library.Add(id);
                }
                else
                {
                    string colour = identity.Count == 1 ? identity[0] : identity[standInCopy % 2];
                    standInCopy++;
                    string id = BasicFor(colour);
                    library.Add(id);
                    standIns.Add(id);
                }
            }
        }
        if (commanderId == null) throw new DeckError($"{name}: commander '{commander}' not in its decklist");
        if (library.Count != 99) throw new DeckError($"{name}: {library.Count} non-commander cards, expected 99");

        var db = DslLoader.LoadFromJson("{\"schemaVersion\":" + JsonSerializer.Serialize(dsl) + ",\"cards\":" + cardsJson + "}");
        return new Deck
        {
            Name = name, Sha256 = Sha256Hex(bytes), CommanderName = commander, CommanderId = commanderId,
            ColorIdentity = identity, Library = library, StandIns = standIns, Cards = db, CardsJson = cardsJson, Dsl = dsl,
        };
    }

    /// <summary>
    /// One CardDatabase for a set of decks, merged by card id. A shared id must be byte-identical across files
    /// (compared as the card's canonical raw JSON); a mismatch is an error naming the id.
    /// </summary>
    public static CardDatabase Merge(IEnumerable<Deck> decks)
    {
        var raw = new SortedDictionary<string, (string json, string deck)>(StringComparer.Ordinal);
        var defs = new SortedDictionary<string, CardDefinition>(StringComparer.Ordinal);
        foreach (var d in decks)
        {
            using var doc = JsonDocument.Parse(d.CardsJson);
            foreach (var c in doc.RootElement.EnumerateArray())
            {
                string id = c.GetProperty("id").GetString()!;
                string json = c.GetRawText();
                if (raw.TryGetValue(id, out var prev))
                {
                    if (prev.json != json)
                        throw new DeckError($"card '{id}' differs between {prev.deck} and {d.Name}");
                    continue;
                }
                raw[id] = (json, d.Name);
            }
            foreach (var def in d.Cards.All)
                if (!defs.ContainsKey(def.Id)) defs[def.Id] = def;
        }
        return new CardDatabase(defs.Values);
    }

    public static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "CLAUDE.md")) && Directory.Exists(Path.Combine(dir.FullName, "decks")))
                return dir.FullName;
            dir = dir.Parent;
        }
        dir = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "CLAUDE.md")) && Directory.Exists(Path.Combine(dir.FullName, "decks")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("repo root (CLAUDE.md + decks/) not found");
    }

    /// <summary>Loads each distinct deck name once from decks/, in sorted name order.</summary>
    public static SortedDictionary<string, Deck> LoadAll(string decksDir, IEnumerable<string> names)
    {
        var r = new SortedDictionary<string, Deck>(StringComparer.Ordinal);
        foreach (var n in names.Distinct().OrderBy(x => x, StringComparer.Ordinal))
        {
            string p = Path.Combine(decksDir, n + ".json");
            if (!File.Exists(p)) throw new DeckError($"unknown deck '{n}' (no {n}.json in decks/)");
            r[n] = Load(p);
        }
        return r;
    }
}
