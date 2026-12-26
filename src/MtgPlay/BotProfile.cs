using System.Text.Json;
using System.Text.RegularExpressions;

namespace MtgPlay;

/// <summary>
/// A bot v1 profile (docs/BOT_V1.md §3): the dials, the card-role table and the "you may" table, read from a JSON file
/// (integers only, P6). The record names it as <c>name@version</c>; a test pins each shipped file's SHA-256 to that name,
/// so a changed byte without a version bump fails (§3c). Unknown keys and unknown role words are errors, never ignored.
/// </summary>
public sealed class BotProfile
{
    public const string DefaultPath = "profiles/default.json";

    /// <summary>The role words (§3a). Casts: ramp, spell (default), removal, sweeperOpponents, protect, tapLand.
    /// Activations: fetchLand, draw, pumpSelf, pumpTeam, removal, loyalty, level, hideawayLand, forge, never (an activation with no key is never activated, except an
    /// Equipment's equip, §4b).</summary>
    public static readonly string[] RoleWords =
        { "ramp", "spell", "removal", "sweeperOpponents", "protect", "tapLand", "fetchLand", "draw", "pumpSelf", "pumpTeam", "never",
          "loyalty", "boost", "removalTapped", "level", "hideawayLand", "forge", "copyTrigger" };

    public required string Name { get; init; }
    public required string Version { get; init; }
    public string Id => $"{Name}@{Version}";
    /// <summary>SHA-256 of the file's bytes, lower-case hex.</summary>
    public required string Sha256 { get; init; }

    public int Keep7MinLands { get; init; }
    public int Keep7MaxLands { get; init; }
    public int Keep7MinSpells { get; init; }
    public int Keep6MinLands { get; init; }
    public int Keep6MaxLands { get; init; }
    public int AlwaysKeepAtOrBelow { get; init; }
    public int BottomTargetLands { get; init; }
    public int RampTurns { get; init; }
    public int CommanderFocus { get; init; }
    public int Aggression { get; init; }
    public int RemovalPatience { get; init; }
    public string BoardStyle { get; init; } = "tall";
    public string AttackTarget { get; init; } = "mostThreatening";
    public string ThreatModel { get; init; } = "largestOpponent";
    public int CommanderValue { get; init; }
    public int MinLifeToFetch { get; init; }
    public int MaxPreviewsPerDecision { get; init; }
    public IReadOnlyList<string> EvasionKeywords { get; init; } = Array.Empty<string>();
    public SortedDictionary<string, string> Roles { get; init; } = new(StringComparer.Ordinal);
    public IReadOnlyList<OptionalRule> Optional { get; init; } = Array.Empty<OptionalRule>();
    public bool OptionalDefault { get; init; } = true;

    /// <summary>One "you may" row (§3e): the stack item's definition id and its sentence, "*" standing for the rule
    /// number in brackets.</summary>
    public sealed record OptionalRule(string Source, string Description, bool Answer)
    {
        public bool Matches(string? source, string? description)
        {
            if (source != Source || description == null) return false;
            var pattern = "^" + Regex.Escape(Description).Replace("\\(\\*\\)", "\\([^)]*\\)") + "$";
            return Regex.IsMatch(description, pattern, RegexOptions.CultureInvariant);
        }
    }

    /// <summary>The role of casting a card (its Adventure when adventure is true); null when the table has no key.</summary>
    public string? CastRole(string definitionId, bool adventure) =>
        Roles.TryGetValue(adventure ? AdventureKey(definitionId) : definitionId, out var r) ? r : null;

    /// <summary>The role of a card's activated ability (key <c>id#index</c>); null when the table has no key.</summary>
    public string? AbilityRole(string definitionId, int abilityIndex) =>
        Roles.TryGetValue($"{definitionId}#{abilityIndex}", out var r) ? r : null;

    /// <summary>The role of an ability an Equipment gives the creature it is attached to (key <c>id#granted</c>, play
    /// 0.2.0): the engine offers it as the carrier's own ability, so its <c>carrier#index</c> key depends on who carries
    /// it. Null when the table has no key.</summary>
    public string? GrantedRole(string equipmentDefinitionId) =>
        Roles.TryGetValue($"{equipmentDefinitionId}#granted", out var r) ? r : null;

    /// <summary>The target role of a card's triggered abilities (key <c>id#trigger</c>, play 0.2.0): which target its
    /// triggers pick (protect: the own best creature; removal: the opponents' biggest threat). Kept apart from the cast
    /// key so that a creature whose trigger hits opponents is still cast as a spell. Null when the table has no key.</summary>
    public string? TriggerRole(string definitionId) =>
        Roles.TryGetValue($"{definitionId}#trigger", out var r) ? r : null;

    /// <summary>The definition id a role key names: the key without <c>#index</c>, <c>#trigger</c> or <c>@adventure</c>,
    /// and a token's <c>::token::n</c> suffix kept (the token is defined by that card).</summary>
    public static string KeyDefinition(string key)
    {
        int i = key.IndexOfAny(new[] { '#', '@' });
        return i < 0 ? key : key[..i];
    }

    /// <summary>The table key of a card's Adventure: <c>id@adventure</c>. A definition id of the engine's Adventure half
    /// (<c>id::adventure</c>) maps to the same key.</summary>
    public static string AdventureKey(string definitionId)
    {
        const string half = "::adventure";
        var baseId = definitionId.EndsWith(half, StringComparison.Ordinal) ? definitionId[..^half.Length] : definitionId;
        return baseId + "@adventure";
    }

    public static BotProfile Load(string path) => Parse(File.ReadAllBytes(path), path);

    public static BotProfile Parse(byte[] bytes, string source = "profile")
    {
        using var doc = JsonDocument.Parse(bytes);
        var root = doc.RootElement;
        var known = new HashSet<string>(StringComparer.Ordinal)
        {
            "name", "version", "mulligan", "rampTurns", "commanderFocus", "aggression", "removalPatience", "boardStyle",
            "attackTarget", "threatModel", "commanderValue", "minLifeToFetch", "maxPreviewsPerDecision", "evasionKeywords",
            "roles", "optional", "optionalDefault",
        };
        foreach (var p in root.EnumerateObject())
            if (!known.Contains(p.Name)) throw new FormatException($"{source}: unknown key '{p.Name}'");
        foreach (var k in known)
            if (!root.TryGetProperty(k, out _)) throw new FormatException($"{source}: missing key '{k}'");

        var m = root.GetProperty("mulligan");
        var mk = new[] { "keep7MinLands", "keep7MaxLands", "keep7MinSpells", "keep6MinLands", "keep6MaxLands", "alwaysKeepAtOrBelow", "bottomTargetLands" };
        foreach (var p in m.EnumerateObject())
            if (Array.IndexOf(mk, p.Name) < 0) throw new FormatException($"{source}: unknown mulligan key '{p.Name}'");

        var roles = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in root.GetProperty("roles").EnumerateObject())
        {
            var w = p.Value.GetString() ?? "";
            if (Array.IndexOf(RoleWords, w) < 0) throw new FormatException($"{source}: role '{w}' of '{p.Name}' is not a role word");
            roles[p.Name] = w;
        }
        var optional = root.GetProperty("optional").EnumerateArray()
            .Select(o => new OptionalRule(o.GetProperty("source").GetString()!, o.GetProperty("description").GetString()!, o.GetProperty("answer").GetBoolean()))
            .ToList();

        string Str(string k) => root.GetProperty(k).GetString() ?? throw new FormatException($"{source}: '{k}' is null");
        int Int(JsonElement e, string k) => e.GetProperty(k).GetInt32();
        var p2 = new BotProfile
        {
            Name = Str("name"), Version = Str("version"), Sha256 = Decks.Sha256Hex(bytes),
            Keep7MinLands = Int(m, "keep7MinLands"), Keep7MaxLands = Int(m, "keep7MaxLands"), Keep7MinSpells = Int(m, "keep7MinSpells"),
            Keep6MinLands = Int(m, "keep6MinLands"), Keep6MaxLands = Int(m, "keep6MaxLands"),
            AlwaysKeepAtOrBelow = Int(m, "alwaysKeepAtOrBelow"), BottomTargetLands = Int(m, "bottomTargetLands"),
            RampTurns = Int(root, "rampTurns"), CommanderFocus = Int(root, "commanderFocus"), Aggression = Int(root, "aggression"),
            RemovalPatience = Int(root, "removalPatience"), BoardStyle = Str("boardStyle"), AttackTarget = Str("attackTarget"),
            ThreatModel = Str("threatModel"), CommanderValue = Int(root, "commanderValue"), MinLifeToFetch = Int(root, "minLifeToFetch"),
            MaxPreviewsPerDecision = Int(root, "maxPreviewsPerDecision"),
            EvasionKeywords = root.GetProperty("evasionKeywords").EnumerateArray().Select(e => e.GetString()!).ToList(),
            Roles = roles, Optional = optional, OptionalDefault = root.GetProperty("optionalDefault").GetBoolean(),
        };
        if (p2.BoardStyle is not ("tall" or "wide")) throw new FormatException($"{source}: boardStyle '{p2.BoardStyle}'");
        if (p2.AttackTarget != "mostThreatening") throw new FormatException($"{source}: attackTarget '{p2.AttackTarget}' is not built");
        if (p2.ThreatModel is not ("largestOpponent" or "allOpponents")) throw new FormatException($"{source}: threatModel '{p2.ThreatModel}'");
        return p2;
    }

    /// <summary>profiles/default.json as built into the library (play 0.8.0: the page's opponents play it).</summary>
    private static byte[] Embedded()
    {
        using var s = typeof(BotProfile).Assembly.GetManifestResourceStream(DefaultPath)
            ?? throw new FileNotFoundException(DefaultPath);
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    private static BotProfile? _default;
    private static readonly object Gate = new();

    /// <summary>profiles/default.json of the repository (loaded once).</summary>
    public static BotProfile Default
    {
        get
        {
            lock (Gate) return _default ??= Parse(Embedded(), DefaultPath);
        }
    }
}
