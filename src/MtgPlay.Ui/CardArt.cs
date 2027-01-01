using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MtgEngine;

namespace MtgPlay.Ui;

/// <summary>Where the card pictures come from and go. The program sets only <see cref="Dir"/>; tests set the rest.</summary>
public sealed record ArtOptions
{
    public const string ScryfallApi = "https://api.scryfall.com";
    public const string ScryfallImages = "https://cards.scryfall.io";

    /// <summary>The folder the pictures are kept in (the user's local app data, so a new build finds them).</summary>
    public required string Dir { get; init; }
    public Uri Api { get; init; } = new(ScryfallApi);
    public Uri Images { get; init; } = new(ScryfallImages);
    /// <summary>Scryfall allows two card-list requests a second.</summary>
    public TimeSpan ApiGap { get; init; } = TimeSpan.FromMilliseconds(600);
}

/// <summary>
/// The optional card pictures (ruling PLAY-2027-01-01-card-art). The one network use of the program (P7): it downloads
/// only after the user confirms, only from Scryfall's two hosts, and only the cards and tokens of the four decks. Full
/// card pictures as Scryfall serves them, never cropped or changed. The page loads them from this program (127.0.0.1).
/// A token that can't be matched for certain keeps its plain face.
/// </summary>
public sealed class CardArt : IDisposable
{
    private const int Batch = 75;                 // /cards/collection takes at most 75 cards a request
    private const int PicturesPerMb = 10;         // a "normal" picture is about 100 KB

    private sealed record DeckCard(string Id, string Oracle, string Name, int Faces);
    private sealed record CardEntry(List<string> Files, List<string> Tokens);
    private sealed record TokenEntry(string Oracle, string Name, List<string> Types, List<string> Subtypes, List<string> Colors,
        int? Power, int? Toughness, List<string> Keywords, string File);

    private sealed class Index
    {
        public int Version { get; set; } = 1;
        public SortedDictionary<string, CardEntry> Cards { get; set; } = new(StringComparer.Ordinal);   // by oracle id
        public SortedDictionary<string, TokenEntry> Tokens { get; set; } = new(StringComparer.Ordinal); // by Scryfall id
    }

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly Regex Guidish = new("^[0-9a-zA-Z-]{1,60}$", RegexOptions.CultureInvariant);

    private readonly ArtOptions _o;
    private readonly List<DeckCard> _wanted = new();
    private readonly int _tokenShapes;
    private readonly object _lock = new();
    private Index _index = new();
    private readonly HashSet<string> _onDisk = new(StringComparer.Ordinal);
    private CancellationTokenSource? _stop;
    private Task _run = Task.CompletedTask;
    private HttpClient? _http;
    private long _lastApi;
    private int _done, _total;
    private string? _error;
    private readonly SortedDictionary<string, string> _plain = new(StringComparer.Ordinal);  // card name → why

    public CardArt(ArtOptions o, string decksDir, IEnumerable<string> decks)
    {
        _o = o;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var shapes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var deck in decks)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(decksDir, deck + ".json")));
            foreach (var c in doc.RootElement.GetProperty("cards").EnumerateArray())
            {
                Shapes(c, shapes);
                string id = c.GetProperty("id").GetString()!;
                if (!seen.Add(id) || !c.TryGetProperty("oracleId", out var oracle)) continue;
                bool two = c.TryGetProperty("faces", out _) || (c.TryGetProperty("layout", out var l) && l.GetString() == "dfc");
                _wanted.Add(new DeckCard(id, oracle.GetString()!, c.GetProperty("name").GetString()!, two ? 2 : 1));
            }
        }
        _tokenShapes = shapes.Count;
        Load();
    }

    // The different tokens the decks' cards can make: only for the count in the confirmation, before anything is asked
    // of Scryfall.
    private static void Shapes(JsonElement e, HashSet<string> shapes)
    {
        if (e.ValueKind == JsonValueKind.Array) { foreach (var x in e.EnumerateArray()) Shapes(x, shapes); return; }
        if (e.ValueKind != JsonValueKind.Object) return;
        if (e.TryGetProperty("node", out var n) && n.ValueKind == JsonValueKind.String && n.GetString() == "createToken")
        {
            string Part(string name) => e.TryGetProperty(name, out var v) ? v.GetRawText() : "";
            if (e.TryGetProperty("predefined", out _) || e.TryGetProperty("name", out _))
                shapes.Add(string.Join("|", Part("predefined"), Part("name"), Part("power"), Part("toughness"), Part("colors"), Part("subtypes"), Part("keywords")));
        }
        foreach (var p in e.EnumerateObject()) Shapes(p.Value, shapes);
    }

    // ------------------------------------------------------------------ what is on disk

    private string IndexPath => Path.Combine(_o.Dir, "index.json");

    private void Load()
    {
        try
        {
            if (File.Exists(IndexPath) && JsonSerializer.Deserialize<Index>(File.ReadAllText(IndexPath), Json) is { Version: 1 } read) _index = read;
            if (Directory.Exists(_o.Dir))
                foreach (var f in Directory.EnumerateFiles(_o.Dir, "*.jpg")) _onDisk.Add(Path.GetFileName(f));
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { _index = new Index(); }
    }

    private void SaveIndex()
    {
        lock (_lock) Write(IndexPath, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(_index, Json)));
    }

    // Whole files only: a stopped download leaves nothing half written under the name.
    private static void Write(string path, byte[] bytes)
    {
        File.WriteAllBytes(path + ".tmp", bytes);
        File.Move(path + ".tmp", path, overwrite: true);
    }

    private bool Has(DeckCard c) => _index.Cards.TryGetValue(c.Oracle, out var e) && e.Files.All(_onDisk.Contains);
    private bool HasToken(string id) => _index.Tokens.TryGetValue(id, out var t) && _onDisk.Contains(t.File);

    /// <summary>The pictures a download would fetch now: exact for cards, an estimate for tokens until their cards are in.</summary>
    private int Missing()
    {
        var cards = _wanted.Where(c => !Has(c)).ToList();
        var known = _wanted.Where(Has).SelectMany(c => _index.Cards[c.Oracle].Tokens).Distinct().ToList();
        int tokens = cards.Count == 0 ? known.Count(id => !HasToken(id))
            : Math.Max(0, _tokenShapes - _index.Tokens.Values.Where(t => _onDisk.Contains(t.File)).Select(t => t.File).Distinct().Count());
        return cards.Sum(c => c.Faces) + tokens;
    }

    /// <summary>The picture file of that name, or null. Only names the index holds are served.</summary>
    public string? PathOf(string name)
    {
        lock (_lock) return _onDisk.Contains(name) ? Path.Combine(_o.Dir, name) : null;
    }

    // ------------------------------------------------------------------ what the page is told

    /// <summary>
    /// Writes "art": for each definition with a picture, its addresses on this server (front, then back). Deck cards by
    /// their id; tokens by the token definition, matched on what the seat can read of it. Nothing at all without pictures.
    /// </summary>
    public void WritePictures(Utf8JsonWriter w, IEnumerable<KeyValuePair<string, CardFactsView>> seen)
    {
        lock (_lock)
        {
            if (_onDisk.Count == 0) return;
            w.WriteStartObject("art");
            void Put(string def, IEnumerable<string> files)
            {
                w.WriteStartArray(def);
                foreach (var f in files) w.WriteStringValue("/art/" + f);
                w.WriteEndArray();
            }
            foreach (var c in _wanted)
                if (Has(c)) Put(c.Id, _index.Cards[c.Oracle].Files);
            foreach (var (def, f) in seen)
                if (TokenFile(def, f) is { } file) Put(def, new[] { file });
            w.WriteEndObject();
        }
    }

    // "card::token::n": one of the tokens Scryfall links to that card, and only when exactly one fits.
    private string? TokenFile(string def, CardFactsView f)
    {
        int at = def.IndexOf("::token::", StringComparison.Ordinal);
        if (at < 0) return null;
        string cardId = def[..at];
        var card = _wanted.FirstOrDefault(c => c.Id == cardId);
        if (card == null || !_index.Cards.TryGetValue(card.Oracle, out var entry)) return null;
        var fits = entry.Tokens.Where(HasToken).Select(id => _index.Tokens[id]).Where(t => Same(t.Name, t.Types, t.Subtypes,
            t.Colors, t.Power, t.Toughness, t.Keywords, f)).GroupBy(t => t.Oracle).ToList();
        return fits.Count == 1 ? fits[0].First().File : null;
    }

    private static bool Same(string name, List<string> types, List<string> subtypes, List<string> colors, int? power,
        int? toughness, List<string> keywords, CardFactsView f)
    {
        static string Norm(string s) => new(s.ToLowerInvariant().Where(char.IsLetter).ToArray());
        static bool Set(IEnumerable<string> a, IEnumerable<string>? b) =>
            a.Select(Norm).ToHashSet().SetEquals((b ?? Array.Empty<string>()).Select(Norm));
        // The engine's colours are letters ("R"); the index keeps words.
        static string Colour(string c) => c switch { "W" => "White", "U" => "Blue", "B" => "Black", "R" => "Red", "G" => "Green", _ => c };
        return Norm(name) == Norm(f.Name) && Set(types, f.Types.IsDefault ? null : f.Types)
            && Set(subtypes, f.Subtypes.IsDefault ? null : f.Subtypes) && Set(colors.Select(Colour), f.Colors.IsDefault ? null : f.Colors.Select(Colour))
            && power == f.Power && toughness == f.Toughness
            // Scryfall lists "Equip" as a keyword; to the engine it is the token's ability.
            && Set(keywords.Where(k => k != "Equip"), f.Keywords.IsDefault ? null : f.Keywords);
    }

    /// <summary>The download panel's facts. Reading them asks nothing of the network.</summary>
    public void WriteStatus(Utf8JsonWriter w)
    {
        lock (_lock)
        {
            int missing = Missing();
            w.WriteNumber("have", _onDisk.Count);
            w.WriteNumber("missing", missing);
            w.WriteNumber("megabytes", (missing + PicturesPerMb - 1) / PicturesPerMb);
            w.WriteNumber("haveMegabytes", Math.Round(_onDisk.Sum(Size) / 1e6, 1));
            w.WriteBoolean("running", !_run.IsCompleted);
            w.WriteNumber("done", _done);
            w.WriteNumber("total", _total);
            w.WriteString("error", _error);
            w.WriteStartArray("plain");
            foreach (var (name, why) in _plain) { w.WriteStartObject(); w.WriteString("name", name); w.WriteString("why", why); w.WriteEndObject(); }
            w.WriteEndArray();
        }
    }

    private long Size(string name)
    {
        var info = new FileInfo(Path.Combine(_o.Dir, name));
        return info.Exists ? info.Length : 0;
    }

    // ------------------------------------------------------------------ the download (only after the user confirmed)

    /// <summary>Starts fetching what is missing; does nothing while a download runs.</summary>
    public void Start()
    {
        lock (_lock)
        {
            if (!_run.IsCompleted) return;
            _stop?.Dispose();
            _stop = new CancellationTokenSource();
            _error = null;
            _plain.Clear();
            _done = 0;
            _total = Missing();
            var token = _stop.Token;
            _run = Task.Run(() => Download(token));
        }
    }

    public void Stop()
    {
        lock (_lock) _stop?.Cancel();
    }

    /// <summary>The running download, or a finished one (tests).</summary>
    public Task Running { get { lock (_lock) return _run; } }

    private async Task Download(CancellationToken stop)
    {
        try
        {
            Directory.CreateDirectory(_o.Dir);
            List<DeckCard> cards;
            lock (_lock) cards = _wanted.Where(c => !Has(c)).ToList();
            foreach (var chunk in cards.Chunk(Batch))
            {
                var found = await Collection("oracle_id", chunk.Select(c => c.Oracle), stop);
                foreach (var c in chunk)
                {
                    var data = found.FirstOrDefault(d => OracleOf(d) == c.Oracle);
                    if (data.ValueKind != JsonValueKind.Object) { Plain(c.Name, "Scryfall has no such card"); continue; }
                    await Card(c, data, stop);
                }
            }
            List<string> tokens;
            lock (_lock) tokens = _wanted.Where(Has).SelectMany(c => _index.Cards[c.Oracle].Tokens).Distinct().Where(id => !HasToken(id)).ToList();
            lock (_lock) _total = _done + tokens.Count;   // exact from here on
            foreach (var chunk in tokens.Chunk(Batch))
            {
                var found = await Collection("id", chunk, stop);
                foreach (var id in chunk)
                {
                    var data = found.FirstOrDefault(d => Text(d, "id") == id);
                    if (data.ValueKind != JsonValueKind.Object) { Plain("a token", "Scryfall has no token " + id); continue; }
                    await Token(id, data, stop);
                }
            }
            lock (_lock) _total = _done;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException or JsonException
            or KeyNotFoundException or InvalidOperationException or OperationCanceledException)
        {
            lock (_lock) _error = e is OperationCanceledException ? "Scryfall did not answer in time" : e.Message;
        }
    }

    private void Plain(string name, string why) { lock (_lock) _plain[name] = why; }

    private async Task Card(DeckCard c, JsonElement data, CancellationToken stop)
    {
        var pictures = Pictures(data);
        string id = Text(data, "id") ?? "";
        if (pictures.Count < c.Faces || !Guidish.IsMatch(id)) { Plain(c.Name, "Scryfall has no picture of it yet"); return; }
        var files = new List<string>();
        for (int face = 0; face < c.Faces; face++)
        {
            string file = id + "-" + face + ".jpg";
            if (!await Picture(pictures[face], file, stop)) { Plain(c.Name, "its picture could not be found"); return; }
            files.Add(file);
        }
        var tokens = new List<string>();
        if (data.TryGetProperty("all_parts", out var parts) && parts.ValueKind == JsonValueKind.Array)
            foreach (var p in parts.EnumerateArray())
                if (Text(p, "component") == "token" && Text(p, "id") is { } t && Guidish.IsMatch(t)) tokens.Add(t);
        lock (_lock) _index.Cards[c.Oracle] = new CardEntry(files, tokens);
        SaveIndex();
    }

    private async Task Token(string id, JsonElement data, CancellationToken stop)
    {
        string oracle = OracleOf(data) ?? id, name = Text(data, "name") ?? "";
        var pictures = Pictures(data);
        // A token of two faces is two different tokens on one card: which one is meant can't be told.
        if (pictures.Count != 1) { Plain(name, pictures.Count == 0 ? "Scryfall has no picture of this token" : "a token printed with two sides"); return; }
        // Two printings of one token share a picture.
        string? have;
        lock (_lock) have = _index.Tokens.Values.FirstOrDefault(t => t.Oracle == oracle && _onDisk.Contains(t.File))?.File;
        string file = have ?? id + "-0.jpg";
        if (have == null && !await Picture(pictures[0], file, stop)) { Plain(name, "its picture could not be found"); return; }
        var line = (Text(data, "type_line") ?? "").Split('—', 2);
        var types = Words(line[0]).Where(t => t is not ("Token" or "Legendary" or "Basic" or "Snow")).ToList();
        var subtypes = line.Length > 1 ? Words(line[1]) : new List<string>();
        var colors = List(data, "colors").Select(c => c switch { "W" => "White", "U" => "Blue", "B" => "Black", "R" => "Red", "G" => "Green", _ => c }).ToList();
        lock (_lock)
            _index.Tokens[id] = new TokenEntry(oracle, name, types, subtypes, colors, Number(data, "power"), Number(data, "toughness"), List(data, "keywords"), file);
        SaveIndex();
    }

    private static List<string> Words(string s) => s.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
    private static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static int? Number(JsonElement e, string name) => int.TryParse(Text(e, name), out int n) ? n : null;
    private static List<string> List(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Select(x => x.GetString() ?? "").ToList() : new();

    // A card of two printed sides keeps some facts only on its faces.
    private static string? OracleOf(JsonElement card) => Text(card, "oracle_id")
        ?? (card.TryGetProperty("card_faces", out var f) && f.ValueKind == JsonValueKind.Array && f.GetArrayLength() > 0 ? Text(f[0], "oracle_id") : null);

    // The full picture of each side: one on the card itself (also split, adventure and prepare cards), or one a face.
    private static List<string> Pictures(JsonElement card)
    {
        var found = new List<string>();
        if (Text(card, "image_status") is "missing" or "placeholder") return found;
        if (card.TryGetProperty("image_uris", out var one) && Text(one, "normal") is { } url) found.Add(url);
        else if (card.TryGetProperty("card_faces", out var faces) && faces.ValueKind == JsonValueKind.Array)
            foreach (var f in faces.EnumerateArray())
                if (f.TryGetProperty("image_uris", out var uris) && Text(uris, "normal") is { } side) found.Add(side);
        return found;
    }

    private async Task<List<JsonElement>> Collection(string key, IEnumerable<string> ids, CancellationToken stop)
    {
        var body = JsonSerializer.Serialize(new { identifiers = ids.Select(id => new Dictionary<string, string> { [key] = id }) });
        long wait = _lastApi + (long)_o.ApiGap.TotalMilliseconds - Environment.TickCount64;
        if (_lastApi != 0 && wait > 0) await Task.Delay((int)wait, stop);
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var res = await Http().PostAsync(new Uri(_o.Api, "/cards/collection"), content, stop);
        _lastApi = Environment.TickCount64;
        Check(res);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsByteArrayAsync(stop));
        return doc.RootElement.GetProperty("data").EnumerateArray().Select(e => e.Clone()).ToList();
    }

    /// <summary>One picture into <paramref name="file"/>. False: Scryfall says there is none at that address.</summary>
    private async Task<bool> Picture(string address, string file, CancellationToken stop)
    {
        lock (_lock) if (_onDisk.Contains(file)) return true;
        // P7: only Scryfall's picture host, whatever the card data says.
        if (!Uri.TryCreate(address, UriKind.Absolute, out var url) || url.Scheme != _o.Images.Scheme || url.Host != _o.Images.Host || url.Port != _o.Images.Port)
            throw new InvalidOperationException("a picture address is not on Scryfall");
        using var res = await Http().GetAsync(url, stop);
        if (res.StatusCode == HttpStatusCode.NotFound) return false;
        Check(res);
        var bytes = await res.Content.ReadAsByteArrayAsync(stop);
        if (bytes.Length < 3 || bytes[0] != 0xFF || bytes[1] != 0xD8) return false;   // not a JPEG
        Write(Path.Combine(_o.Dir, file), bytes);
        lock (_lock) { _onDisk.Add(file); _done++; }
        return true;
    }

    private static void Check(HttpResponseMessage res)
    {
        if (res.StatusCode == HttpStatusCode.TooManyRequests) throw new HttpRequestException("Scryfall asks to wait a minute before going on");
        if (!res.IsSuccessStatusCode) throw new HttpRequestException("Scryfall answered " + (int)res.StatusCode);
    }

    private HttpClient Http()
    {
        if (_http != null) return _http;
        // A redirect could leave the two hosts, so none is followed.
        var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(30) };
        // Scryfall asks for both headers. The name of the program and its version, nothing about the user.
        http.DefaultRequestHeaders.Add("User-Agent", "MtgPlay/" + PlayVersion.Current);
        http.DefaultRequestHeaders.Add("Accept", "application/json;q=0.9,*/*;q=0.8");
        return _http = http;
    }

    public void Dispose()
    {
        Stop();
        try { Running.Wait(TimeSpan.FromSeconds(5)); } catch (AggregateException) { }
        _http?.Dispose();
    }
}
