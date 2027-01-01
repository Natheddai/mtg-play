using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Net;
using System.Text;
using System.Text.Json;
using MtgEngine;
using MtgPlay.Ui;

namespace MtgPlay.Tests;

/// <summary>Card art (ruling PLAY-2027-01-01-card-art), against a stand-in for Scryfall on this machine: no test uses
/// the real network.</summary>
public static partial class Program
{
    private static void ArtTests()
    {
        Test("P7 art: only CardArt.cs knows an outside address, and it is Scryfall's two hosts", ArtOnlyScryfall);
        Test("art: nothing is asked before the confirmation, and without pictures the page is as before", ArtNothingBeforeConfirm);
        Test("art: a stopped download resumes, asking only for the decks' cards and tokens that are missing", ArtStopAndResume);
        Test("art: a token gets a picture only when exactly one fits", ArtTokensMatched);
        Test("art: a card Scryfall lacks stays plain, and a picture on another host is never asked", ArtPlainAndOffHost);
    }

    private static void ArtOnlyScryfall()
    {
        var o = new ArtOptions { Dir = "x" };
        Eq(o.Api.ToString(), "https://api.scryfall.com/", "the card host");
        Eq(o.Images.ToString(), "https://cards.scryfall.io/", "the picture host");
        foreach (var f in SourceFiles().Where(f => !f.Contains("MtgPlay.Tests", StringComparison.Ordinal)))
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(f), "https?://[a-z][a-z0-9.-]*"))
                Assert(Path.GetFileName(f) == "CardArt.cs", $"{Path.GetFileName(f)} names {m.Value}");
    }

    /// <summary>Two hosts as Scryfall has them (cards and pictures), both on 127.0.0.1.</summary>
    private sealed class FakeScryfall : IDisposable
    {
        private readonly HttpListener _api, _images;
        public readonly Uri Api, Images;
        public readonly ConcurrentQueue<string> Asked = new();          // "api /path" or "image /path"
        public readonly ConcurrentQueue<string> Oracles = new(), Ids = new();
        public readonly ConcurrentQueue<string> Agents = new();
        public readonly HashSet<string> Unknown = new();                // oracle ids answered "not found"
        public Func<string, string>? PictureAt;                          // oracle id → another address for its picture
        public int StopAfterPictures = int.MaxValue;
        public readonly ManualResetEventSlim Held = new(), Release = new();
        private int _pictures;

        public FakeScryfall()
        {
            (_api, Api) = Listen();
            (_images, Images) = Listen();
            _ = Serve(_api, Cards);
            _ = Serve(_images, Picture);
        }

        private static (HttpListener, Uri) Listen()
        {
            for (int attempt = 0; ; attempt++)
            {
                var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
                probe.Start();
                int port = ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
                var l = new HttpListener();
                l.Prefixes.Add($"http://127.0.0.1:{port}/");
                try { l.Start(); return (l, new Uri($"http://127.0.0.1:{port}")); }
                catch (HttpListenerException) when (attempt < 20) { }
            }
        }

        private static async Task Serve(HttpListener l, Action<HttpListenerContext> answer)
        {
            while (l.IsListening)
            {
                HttpListenerContext c;
                try { c = await l.GetContextAsync(); }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { return; }
                _ = Task.Run(() => { try { answer(c); } catch (Exception e) when (e is HttpListenerException or IOException or ObjectDisposedException) { } });
            }
        }

        private static void Send(HttpListenerContext c, int status, byte[] body)
        {
            c.Response.StatusCode = status;
            c.Response.ContentLength64 = body.Length;
            c.Response.OutputStream.Write(body);
            c.Response.Close();
        }

        private void Cards(HttpListenerContext c)
        {
            Asked.Enqueue("api " + c.Request.Url!.AbsolutePath);
            Agents.Enqueue(c.Request.UserAgent + " | " + c.Request.Headers["Accept"]);
            using var reader = new StreamReader(c.Request.InputStream);
            using var doc = JsonDocument.Parse(reader.ReadToEnd());
            var data = new List<object>();
            foreach (var id in doc.RootElement.GetProperty("identifiers").EnumerateArray())
            {
                if (id.TryGetProperty("oracle_id", out var o))
                {
                    string oracle = o.GetString()!;
                    Oracles.Enqueue(oracle);
                    if (Unknown.Contains(oracle)) continue;
                    var card = _cards[oracle];
                    object Uris(int face) => new { normal = PictureAt?.Invoke(oracle) ?? new Uri(Images, $"/normal/{oracle}-{face}.jpg").ToString() };
                    // Every card links the same Treasure, so one token is asked for once.
                    var parts = new[] { new { component = "token", id = "t-treasure" }, new { component = "token", id = "t-dragon" } };
                    data.Add(card.Faces == 1
                        ? new { id = "c-" + oracle, oracle_id = oracle, image_uris = Uris(0), all_parts = parts }
                        : new { id = "c-" + oracle, oracle_id = oracle, card_faces = new[] { new { image_uris = Uris(0) }, new { image_uris = Uris(1) } }, all_parts = parts });
                }
                else
                {
                    string token = id.GetProperty("id").GetString()!;
                    Ids.Enqueue(token);
                    if (token == "t-dragon")
                        data.Add(new
                        {
                            id = token, oracle_id = "o-dragon", name = "Dragon", type_line = "Token Creature — Dragon", power = "5", toughness = "5",
                            colors = new[] { "R" }, keywords = new[] { "Equip" }, // not a keyword to the engine
                            image_uris = new { normal = new Uri(Images, $"/normal/{token}.jpg").ToString() },
                        });
                    else data.Add(new
                    {
                        id = token, oracle_id = "o-treasure", name = "Treasure", type_line = "Token Artifact — Treasure",
                        colors = Array.Empty<string>(), keywords = Array.Empty<string>(),
                        image_uris = new { normal = new Uri(Images, $"/normal/{token}.jpg").ToString() },
                    });
                }
            }
            Send(c, 200, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { data })));
        }

        private void Picture(HttpListenerContext c)
        {
            if (Interlocked.Increment(ref _pictures) > StopAfterPictures) { Held.Set(); Release.Wait(TimeSpan.FromSeconds(30)); }
            Asked.Enqueue("image " + c.Request.Url!.AbsolutePath);
            Send(c, 200, new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3 });
        }

        private readonly Dictionary<string, (string Id, string Name, int Faces)> _cards = DeckCards();

        public void Dispose() { Release.Set(); _api.Close(); _images.Close(); }
    }

    private static Dictionary<string, (string Id, string Name, int Faces)> DeckCards()
    {
        var cards = new Dictionary<string, (string, string, int)>(StringComparer.Ordinal);
        foreach (var file in Directory.GetFiles(DecksDir, "*.json"))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            foreach (var c in doc.RootElement.GetProperty("cards").EnumerateArray())
                cards[c.GetProperty("oracleId").GetString()!] = (c.GetProperty("id").GetString()!, c.GetProperty("name").GetString()!,
                    c.TryGetProperty("faces", out _) || (c.TryGetProperty("layout", out var l) && l.GetString() == "dfc") ? 2 : 1);
        }
        return cards;
    }

    private static ArtOptions FakeArt(FakeScryfall fake, string dir) =>
        new() { Dir = dir, Api = fake.Api, Images = fake.Images, ApiGap = TimeSpan.Zero };

    private static string ArtDir() => Directory.CreateTempSubdirectory("mtgplay-art").FullName;

    private static void Download(CardArt art) { art.Start(); Assert(art.Running.Wait(TimeSpan.FromSeconds(60)), "the download ends"); }

    private static JsonElement Written(Action<Utf8JsonWriter> body)
    {
        var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer)) { w.WriteStartObject(); body(w); w.WriteEndObject(); }
        using var doc = JsonDocument.Parse(buffer.ToArray());
        return doc.RootElement.Clone();
    }

    private static void ArtNothingBeforeConfirm()
    {
        using var fake = new FakeScryfall();
        string dir = Path.Combine(ArtDir(), "art");
        using var ui = new Ui(UiOpts() with { Art = FakeArt(fake, dir) });
        ui.Http.GetStringAsync("/").GetAwaiter().GetResult();
        var status = JsonDocument.Parse(ui.Http.GetStringAsync("/api/art").GetAwaiter().GetResult()).RootElement;
        int faces = DeckCards().Values.Sum(c => c.Faces);
        Assert(status.GetProperty("missing").GetInt32() > faces, "the confirmation counts the cards and the tokens");
        Assert(status.GetProperty("megabytes").GetInt32() > 0, "and gives a size");
        ui.Post("/api/new", new { deck = "dain", seed = 1 });
        ClickFirst(ui, JsonDocument.Parse(ui.State()).RootElement.GetProperty("view").GetProperty("prompt"));
        Assert(!JsonDocument.Parse(ui.State()).RootElement.TryGetProperty("art", out _), "no art in the state without pictures");
        Eq((int)ui.Http.GetAsync("/art/c-0.jpg").GetAwaiter().GetResult().StatusCode, 404, "no picture to serve");
        // A page of another site cannot start it: the POST needs this page's origin.
        var foreign = new HttpRequestMessage(HttpMethod.Post, "/api/art/start") { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        foreign.Headers.Add("Origin", "http://example.invalid");
        Eq((int)ui.Http.SendAsync(foreign).GetAwaiter().GetResult().StatusCode, 403, "another origin is refused");
        Eq(fake.Asked.Count, 0, "requests before the confirmation");
        Assert(!Directory.Exists(dir), "nothing written before the confirmation");
        var started = ui.Post("/api/art/start", new { });
        Assert(started.GetProperty("ok").GetBoolean(), "the confirmation starts it");
        Assert(ui.Server.Art!.Running.Wait(TimeSpan.FromSeconds(60)), "the download ends");
        var state = JsonDocument.Parse(ui.State()).RootElement;
        var art = state.GetProperty("art");
        foreach (var (id, _, n) in DeckCards().Values) Eq(art.GetProperty(id).GetArrayLength(), n, "pictures of " + id);
        string url = art.EnumerateObject().First().Value[0].GetString()!;
        Assert(url.StartsWith("/art/", StringComparison.Ordinal), "served by this program: " + url);
        Eq((int)ui.Http.GetAsync(url).GetAwaiter().GetResult().StatusCode, 200, "the picture is served");
        Assert(fake.Agents.All(a => a.StartsWith("MtgPlay/" + PlayVersion.Current + " | application/json", StringComparison.Ordinal)), "User-Agent and Accept");
    }

    private static void ArtStopAndResume()
    {
        using var fake = new FakeScryfall { StopAfterPictures = 40 };
        string dir = ArtDir();
        var cards = DeckCards();
        using (var first = new CardArt(FakeArt(fake, dir), DecksDir, UiServer.DeckOrder))
        {
            first.Start();
            Assert(fake.Held.Wait(TimeSpan.FromSeconds(60)), "40 pictures came");
            first.Stop();
            Assert(first.Running.Wait(TimeSpan.FromSeconds(10)), "stopped");
            Eq(Written(first.WriteStatus).GetProperty("error").ValueKind, JsonValueKind.Null, "stopping is not an error");
        }
        fake.Release.Set();
        fake.StopAfterPictures = int.MaxValue;
        int had = Directory.GetFiles(dir, "*.jpg").Length;
        Assert(had is > 30 and <= 40, "part of the pictures: " + had);
        Eq(Directory.GetFiles(dir, "*.tmp").Length, 0, "no half files");
        var complete = Directory.GetFiles(dir, "*.jpg").Select(Path.GetFileName).ToHashSet();
        while (fake.Asked.TryDequeue(out _)) { }
        while (fake.Oracles.TryDequeue(out _)) { }
        using var second = new CardArt(FakeArt(fake, dir), DecksDir, UiServer.DeckOrder);
        Download(second);
        Assert(fake.Oracles.All(cards.ContainsKey), "only cards of the decks");
        Assert(fake.Oracles.Count < cards.Count, "cards already complete are not asked again");
        Assert(fake.Asked.Where(a => a.StartsWith("image ", StringComparison.Ordinal)).All(a => !complete.Any(f => a.EndsWith(f!.Replace("c-", ""), StringComparison.Ordinal))),
            "no picture that is here is fetched again");
        Assert(fake.Asked.Where(a => a.StartsWith("api ", StringComparison.Ordinal)).All(a => a == "api /cards/collection"), "only the card list");
        Eq(string.Join(" ", fake.Ids.Distinct().OrderBy(x => x, StringComparer.Ordinal)), "t-dragon t-treasure", "only the tokens the cards link");
        Eq(Directory.GetFiles(dir, "*.jpg").Length, cards.Values.Sum(c => c.Faces) + 2, "every card face and the two tokens");
        var status = Written(second.WriteStatus);
        Eq(status.GetProperty("missing").GetInt32(), 0, "nothing missing");
        Eq(status.GetProperty("plain").GetArrayLength(), 0, "nothing left plain");
        while (fake.Asked.TryDequeue(out _)) { }
        Download(second);
        Eq(fake.Asked.Count, 0, "a further run fetches nothing");
    }

    private static CardFactsView Facts(string def, string name, string[] types, string[] subtypes, string[] colors, int? power = null) =>
        new(def, name, null, 0, types.ToImmutableArray(), subtypes.ToImmutableArray(), colors.ToImmutableArray(), power, power,
            ImmutableArray<string>.Empty, null, "");

    private static void ArtTokensMatched()
    {
        using var fake = new FakeScryfall();
        using var art = new CardArt(FakeArt(fake, ArtDir()), DecksDir, UiServer.DeckOrder);
        Download(art);
        string card = DeckCards().Values.First().Id;
        var seen = new Dictionary<string, CardFactsView>
        {
            [card + "::token::0"] = Facts(card + "::token::0", "Treasure", new[] { "Artifact" }, new[] { "Treasure" }, Array.Empty<string>()),
            [card + "::token::1"] = Facts(card + "::token::1", "Treasure", new[] { "Creature" }, new[] { "Treasure" }, Array.Empty<string>(), 1),
            [card + "::token::2"] = Facts(card + "::token::2", "Treasure", new[] { "Artifact" }, new[] { "Treasure" }, new[] { "R" }),
            [card + "::token::3"] = Facts(card + "::token::3", "Dragon", new[] { "Creature" }, new[] { "Dragon" }, new[] { "R" }, 5),
        };
        var pictures = Written(w => art.WritePictures(w, seen)).GetProperty("art");
        Eq(pictures.GetProperty(card + "::token::0")[0].GetString(), "/art/t-treasure-0.jpg", "the token that fits");
        Assert(!pictures.TryGetProperty(card + "::token::1", out _), "other types: plain, never the card's own picture");
        Assert(!pictures.TryGetProperty(card + "::token::2", out _), "another colour: plain");
        Eq(pictures.GetProperty(card + "::token::3")[0].GetString(), "/art/t-dragon-0.jpg", "the engine's colour letters match Scryfall's");
    }

    private static void ArtPlainAndOffHost()
    {
        using var fake = new FakeScryfall();
        var cards = DeckCards();
        var lost = cards.First(c => c.Value.Faces == 1);
        fake.Unknown.Add(lost.Key);
        using (var art = new CardArt(FakeArt(fake, ArtDir()), DecksDir, UiServer.DeckOrder))
        {
            Download(art);
            var plain = Written(art.WriteStatus).GetProperty("plain");
            Eq(plain.GetArrayLength(), 1, "one card stays plain");
            Eq(plain[0].GetProperty("name").GetString(), lost.Value.Name, "named");
            Assert(!Written(w => art.WritePictures(w, new Dictionary<string, CardFactsView>())).GetProperty("art").TryGetProperty(lost.Value.Id, out _), "no picture for it");
        }
        using var elsewhere = new FakeScryfall();
        fake.PictureAt = _ => new Uri(elsewhere.Images, "/x.jpg").ToString();
        using var other = new CardArt(FakeArt(fake, ArtDir()), DecksDir, UiServer.DeckOrder);
        Download(other);
        Assert(Written(other.WriteStatus).GetProperty("error").GetString()!.Contains("not on Scryfall"), "refused");
        Eq(elsewhere.Asked.Count, 0, "the other host is never asked");
    }
}
