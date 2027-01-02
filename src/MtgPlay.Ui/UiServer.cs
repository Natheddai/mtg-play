using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MtgEngine;

namespace MtgPlay.Ui;

public sealed record UiOptions
{
    /// <summary>0 = any free port (tests).</summary>
    public int Port { get; init; } = 5170;
    public required string DecksDir { get; init; }
    /// <summary>Where finished games are appended (play-record/2, one line per game). Null = not written (tests).</summary>
    public string? RecordsPath { get; init; }
    /// <summary>Where bug reports are written. Null = no report can be saved.</summary>
    public string? ReportDir { get; init; }
    /// <summary>Test only, runner side: called inside an answer, to make it fail the way an engine error would.</summary>
    public Action? DebugFault { get; init; }
    /// <summary>Test only, runner side: changes the setup before a game starts (the non-interference test).</summary>
    public Func<Runner.Setup, Runner.Setup>? SetupTransform { get; init; }
    /// <summary>Test only, runner side: a value added to /api/state under "debug" (the ablation of the P2 test).</summary>
    public Func<Runner.Session, object?>? DebugExtra { get; init; }
    /// <summary>Test only, runner side: a line added to the game log whenever its value changes (the ablation of the log's P2 test).</summary>
    public Func<Runner.Session, string?>? DebugLogLine { get; init; }
    /// <summary>Test only: switches one request check off (the ablations of the cross-site tests). Never set by the program.</summary>
    public RequestCheck SkipCheck { get; init; } = RequestCheck.None;
    /// <summary>The optional card pictures. Null: no pictures and no download.</summary>
    public ArtOptions? Art { get; init; }
    /// <summary>Stop the program this many seconds after the last window closed (<see cref="Presence"/>). 0 = never.</summary>
    public int StopAfterSeconds { get; init; }
    /// <summary>The same, during a game, after a window went without a goodbye: a tab the browser unloaded.</summary>
    public int StopLostAfterSeconds { get; init; } = 8 * 60 * 60;
}

/// <summary>The three request checks (ruling PLAY-2026-12-12-ui-slice2 §1, UI-1 review finding 1).</summary>
[Flags]
public enum RequestCheck { None = 0, Host = 1, Origin = 2, ContentType = 4 }

/// <summary>
/// The human seat's host (ruling PLAY-2026-12-05-ui-slice1 §1-2). Owns one game at a time: a <see cref="Runner.Session"/>
/// with seat 0 the <see cref="HumanAgent"/> and seats 1-3 bot-v1 (or random-2, the page's "Easy"), answering as in the runner. Listens on 127.0.0.1
/// only. The page reads only GET /api/state (seat 0's <see cref="HumanSeatView"/> plus the game's id and seed) and
/// writes only POST /api/answer (POST /api/repeat for a proposal to repeat) and POST /api/concede (and POST /api/new to start a game from the start page).
/// </summary>
public sealed partial class UiServer : IAsyncDisposable
{
    public const int HumanSeat = 0;
    public const string DefaultOpponents = BotV1Agent.AgentName;
    /// <summary>What the start page offers; the second is its "Easy".</summary>
    public static readonly string[] OpponentChoices = { BotV1Agent.AgentName, BotHardAgent.AgentName, Random2Agent.AgentName };
    public static readonly string[] DeckOrder = Decks.DefaultSeats;   // dain, frodo, slow_samurai, vrondiss
    public const string DefaultDeck = "frodo";

    private readonly UiOptions _o;
    private readonly object _lock = new();
    private WebApplication? _app;
    private Runner.Session? _game;
    private GameLog? _log;
    private string _deck = DefaultDeck;
    private IReadOnlyList<string> _ownDeck = Array.Empty<string>();
    /// <summary>The human seat's own decklist and commander, as the game was set up.</summary>
    public IReadOnlyList<string> OwnDeck => _ownDeck;
    private int _gameId;
    private string _opponents = DefaultOpponents;
    private string _opponentVersion = "";
    /// <summary>The bot seat deciding now, or -1. Read without the lock, which the game holds while bots play.</summary>
    private volatile int _thinking = -1;
    private string? _lastRejection;
    private GameResult? _result;
    private string? _recordError;
    private readonly List<HumanAnswer> _answers = new();
    private string? _problem;

    public UiServer(UiOptions o)
    {
        _o = o;
        if (o.Art != null) Art = new CardArt(o.Art, o.DecksDir, DeckOrder);
    }

    /// <summary>The card pictures and their download; null when the program has no folder for them.</summary>
    public CardArt? Art { get; }

    /// <summary>The address it listens on, e.g. http://127.0.0.1:5170.</summary>
    public IReadOnlyList<string> Addresses { get; private set; } = Array.Empty<string>();
    public string Url => Addresses[0];

    public async Task StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = Array.Empty<string>(),
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Logging.ClearProviders();
        // P7: loopback only, never all interfaces. Explicit endpoints override any configured URLs.
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, _o.Port));
        var app = builder.Build();

        // Cross-site gap (UI-1 review finding 1): only this page, at this address, may talk to the server.
        app.Use(async (ctx, next) =>
        {
            var (status, why) = Check(ctx.Request);
            if (status != 0)
            {
                ctx.Response.StatusCode = status;
                ctx.Response.ContentType = "text/plain; charset=utf-8";
                await ctx.Response.WriteAsync(why);
                return;
            }
            await next(ctx);
        });

        app.MapGet("/", () => Asset("index.html", "text/html; charset=utf-8"));
        app.MapGet("/app.css", () => Asset("app.css", "text/css; charset=utf-8"));
        app.MapGet("/app.js", () => Asset("app.js", "text/javascript; charset=utf-8"));
        app.MapGet("/api/state", () => Json(State()));
        app.MapGet("/api/thinking", () => Json(Write(w => w.WriteNumber("seat", _thinking))));
        app.MapPost("/api/new", async (HttpRequest rq) => Json(NewGame(await ReadBody(rq))));
        // "New game" on the end screen: the finished game is forgotten, so a reload shows the start page (O-27).
        app.MapPost("/api/leave", () => Json(Leave()));
        app.MapPost("/api/answer", async (HttpRequest rq) => Json(AnswerReq(await ReadBody(rq))));
        app.MapPost("/api/loops", async (HttpRequest rq) => Json(LoopsCall(await ReadBody(rq))));
        app.MapPost("/api/repeat", Repeat);
        app.MapPost("/api/resolve", async (HttpRequest rq) => Json(ResolveCall(await ReadBody(rq))));
        app.MapPost("/api/always", async (HttpRequest rq) => Json(AlwaysCall(await ReadBody(rq))));
        app.MapPost("/api/concede", () => Json(Concede()));
        app.MapPost("/api/report", () => Json(Report()));
        app.MapGet("/api/missing", () => Json(Missing()));
        // Card pictures: reading the status asks nothing of the network; only "start", sent by the confirmation's
        // Download button, does (P7). The POSTs pass the same checks as every other (this page only).
        app.MapGet("/api/art", () => Json(ArtStatus()));
        app.MapPost("/api/art/start", () => { Art?.Start(); return Json(ArtStatus()); });
        app.MapPost("/api/art/stop", () => { Art?.Stop(); return Json(ArtStatus()); });
        app.MapGet("/art/{file}", (string file, HttpContext ctx) =>
        {
            if (Art?.PathOf(file) is not { } path) return Results.NotFound();
            ctx.Response.Headers.CacheControl = "max-age=86400";
            return Results.Bytes(File.ReadAllBytes(path), "image/jpeg");
        });
        // Held open by each window for as long as it shows the page.
        app.MapGet("/api/presence", (HttpContext ctx) => Hold(ctx, app.Lifetime.ApplicationStopping));
        app.MapPost("/api/goodbye", async (HttpRequest rq) => Json(Goodbye(await ReadBody(rq))));
        // UI-3: the Quit button. The answer goes out first, then the program stops.
        app.MapPost("/api/quit", (HttpContext ctx) =>
        {
            ctx.Response.OnCompleted(() => { app.Lifetime.StopApplication(); return Task.CompletedTask; });
            return Json("{\"ok\":true}");
        });

        await app.StartAsync();
        _app = app;
        Addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.ToList();
        _port = new Uri(Addresses[0]).Port;
        if (_o.StopAfterSeconds > 0) _ = StopWhenNoWindow(app.Lifetime);
    }

    private readonly Presence _presence = new();

    private async Task Hold(HttpContext ctx, CancellationToken stopping)
    {
        using var end = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, stopping);
        ctx.Response.ContentType = "text/event-stream";
        ctx.Response.Headers.CacheControl = "no-store";
        string window = ctx.Request.Query["window"].ToString();
        _presence.Opened(window);
        try
        {
            await ctx.Response.WriteAsync("retry: 1000\n\n", end.Token);
            while (true)
            {
                await ctx.Response.Body.FlushAsync(end.Token);
                await Task.Delay(TimeSpan.FromSeconds(5), end.Token);
                await ctx.Response.WriteAsync(":\n\n", end.Token);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException) { }
        finally { _presence.Closed(window); }
    }

    private string Goodbye(JsonElement body)
    {
        if (body.TryGetProperty("window", out var w) && w.ValueKind == JsonValueKind.String) _presence.Goodbye(w.GetString()!);
        return Ok();
    }

    private async Task StopWhenNoWindow(IHostApplicationLifetime lifetime)
    {
        using var second = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await second.WaitForNextTickAsync(lifetime.ApplicationStopping))
                if (_presence.Tick(_o.StopAfterSeconds, _o.StopLostAfterSeconds, InGame())) { lifetime.StopApplication(); return; }
        }
        catch (OperationCanceledException) { }
    }

    // _game is read without the lock: the engine may be at work under it, and the timer must not wait.
    private bool InGame() => _game is { } g && g.EndedBy == null && _problem == null;

    private int _port = -1;

    /// <summary>
    /// 0 = allowed; else the status and a short plain-text reason. A request is refused when its Host is not
    /// 127.0.0.1:port or localhost:port (DNS rebinding), and a POST when its Origin, if sent, is not one of those two
    /// (another site's page) or its body is not declared application/json (a "simple" cross-site POST is text/plain).
    /// </summary>
    private (int Status, string Why) Check(HttpRequest rq)
    {
        if (_port < 0) return (503, "the server is starting");
        string a = "127.0.0.1:" + _port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string b = "localhost:" + _port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if ((_o.SkipCheck & RequestCheck.Host) == 0)
        {
            string host = rq.Host.Value ?? "";
            if (!string.Equals(host, a, StringComparison.OrdinalIgnoreCase) && !string.Equals(host, b, StringComparison.OrdinalIgnoreCase))
                return (403, "refused: this server answers only its own page at " + a);
        }
        if (!HttpMethods.IsPost(rq.Method)) return (0, "");
        if ((_o.SkipCheck & RequestCheck.Origin) == 0 && rq.Headers.TryGetValue("Origin", out var origins))
        {
            string origin = origins.ToString();
            if (!string.Equals(origin, "http://" + a, StringComparison.OrdinalIgnoreCase) && !string.Equals(origin, "http://" + b, StringComparison.OrdinalIgnoreCase))
                return (403, "refused: a request from another site");
        }
        if ((_o.SkipCheck & RequestCheck.ContentType) == 0)
        {
            string type = (rq.ContentType ?? "").Split(';')[0].Trim();
            if (!string.Equals(type, "application/json", StringComparison.OrdinalIgnoreCase))
                return (415, "refused: the body must be application/json");
        }
        return (0, "");
    }

    public Task WaitForShutdownAsync() => _app!.WaitForShutdownAsync();

    public async ValueTask DisposeAsync()
    {
        Art?.Dispose();
        if (_app != null) { await _app.StopAsync(); await _app.DisposeAsync(); }
    }

    private static IResult Asset(string name, string type)
    {
        using var s = typeof(UiServer).Assembly.GetManifestResourceStream("wwwroot/" + name)
            ?? throw new FileNotFoundException(name);
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return Results.Bytes(ms.ToArray(), type);
    }

    private static IResult Json(string body) => Results.Text(body, "application/json; charset=utf-8");

    private static async Task<JsonElement> ReadBody(HttpRequest rq)
    {
        using var doc = await JsonDocument.ParseAsync(rq.Body);
        return doc.RootElement.Clone();
    }

    // ------------------------------------------------------------------ the game

    /// <summary>Seats: the human's deck in seat 0, the other three in the fixed order dain, frodo, slow_samurai, vrondiss.</summary>
    public static string[] SeatsFor(string deck) => new[] { deck }.Concat(DeckOrder.Where(d => d != deck)).ToArray();

    private string NewGame(JsonElement body)
    {
        string deck = body.TryGetProperty("deck", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString()! : DefaultDeck;
        ulong seed = 0;
        if (body.TryGetProperty("seed", out var s) && s.ValueKind == JsonValueKind.Number && !s.TryGetUInt64(out seed))
            return Error("the seed must be a whole number, 0 or more");
        if (!DeckOrder.Contains(deck)) return Error($"unknown deck '{deck}'");
        string opponents = body.TryGetProperty("opponents", out var o) && o.ValueKind == JsonValueKind.String ? o.GetString()! : DefaultOpponents;
        if (!OpponentChoices.Contains(opponents)) return Error($"unknown opponents '{opponents}'");
        lock (_lock)
        {
            var setup = Runner.Prepare(_o.DecksDir, SeatsFor(deck));
            if (_o.SetupTransform != null) setup = _o.SetupTransform(setup);
            var agents = new IAgent[] { new HumanAgent() }.Concat(Enumerable.Range(1, 3).Select(_ => AgentRegistry.Create(opponents))).ToArray();
            _opponents = opponents;
            _opponentVersion = agents[1].Version;
            _game = new Runner.Session(setup, agents, seed, new RunOptions());
            _log = new GameLog();
            _moves.NewGame(Watching(body));
            var game = _game; var log = _log;
            _game.AfterStep = () => Observe(game, log);
            _game.BeforeDecision = seat => _thinking = seat;
            Observe(game, log);
            _deck = deck;
            var own = setup.SeatDecks[HumanSeat];
            _ownDeck = own.Library.Append(own.CommanderId).ToList();
            _gameId++;
            _lastRejection = null;
            _result = null;
            _recordError = null;
            _answers.Clear();
            ForgetResolve();
            ForgetLoop();
            _problem = null;
            return Guard(Advance);
        }
    }

    private string Leave()
    {
        lock (_lock)
        {
            if (_game == null) return Ok();
            if (_game.EndedBy == null && _problem == null) return Error("the game is still in progress");
            _game = null;
            _log = null;
            ForgetResolve();
            ForgetLoop();
            return Ok();
        }
    }

    /// <summary>
    /// POST /api/repeat: the same body as /api/answer, for a proposal to repeat, which can run for minutes (§4zh). A
    /// space goes out every 20 seconds, which JSON ignores, so that the browser does not give up on the answer.
    /// </summary>
    private async Task Repeat(HttpContext ctx)
    {
        var body = await ReadBody(ctx.Request);
        var work = Task.Run(() => AnswerReq(body));
        ctx.Response.ContentType = "application/json; charset=utf-8";
        while (await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(20))) != work)
        {
            await ctx.Response.WriteAsync(" ");
            await ctx.Response.Body.FlushAsync();
        }
        await ctx.Response.WriteAsync(await work);
    }

    private string AnswerReq(JsonElement body)
    {
        lock (_lock)
        {
            if (_game == null || _game.EndedBy != null) return Error("no game is waiting for an answer");
            var req = _game.SeatHandle(HumanSeat).Pending();
            if (req == null) return Error("nothing is asked of you now");
            int requestId = body.TryGetProperty("requestId", out var r) ? r.GetInt32() : -1;
            int[] pick = body.TryGetProperty("pick", out var p) && p.ValueKind == JsonValueKind.Array
                ? p.EnumerateArray().Select(x => x.GetInt32()).ToArray() : Array.Empty<int>();
            int[][] pairs = body.TryGetProperty("pairs", out var q) && q.ValueKind == JsonValueKind.Array
                ? q.EnumerateArray().Select(x => x.EnumerateArray().Select(y => y.GetInt32()).ToArray()).ToArray() : Array.Empty<int[]>();
            // Another window on the same game (a second double-click) may have answered this question already.
            if (requestId != req.RequestId) return Write(w => { w.WriteBoolean("ok", false); w.WriteBoolean("stale", true); });
            bool back = body.TryGetProperty("cancel", out var c) && c.ValueKind == JsonValueKind.True;
            var resp = back ? Prompts.Cancel(req, requestId, out var err) : Prompts.Answer(req, requestId, pick, pairs, out err);
            if (resp == null) return Error(err!);
            // Where a look's other cards go is read while its source is still on the stack.
            string? rest = null;
            if (req is LibraryLookRequest look)
            {
                var seat = _game.SeatHandle(HumanSeat);
                rest = CardPicker.Rest(look, CardPicker.SourceText(look, seat.View(), SeatFacts.For(seat)));
            }
            // A hand answer ends a resolve and clears why it stopped.
            _resolving = null;
            _stopped = null;
            _repeated = null;
            bool ok = true;
            return Take(req, resp, pick, pairs, back, Watching(body), rest, ref ok);
        }
    }

    /// <summary>One answer to the engine's question, and the game on until the next: a click, or a resolve's pass.</summary>
    private string Take(DecisionRequest req, DecisionResponse resp, int[] pick, int[][] pairs, bool back, bool watch, string? rest, ref bool ok)
    {
        // Kept before the engine sees it, so a report after an error holds the answer that caused it.
        _answers.Add(new HumanAnswer(req.RequestId, pick, pairs, Cancel: back));
        _moves.Begin(watch, _game!.SeatHandle(HumanSeat));
        string? rejected = null;
        var done = Guard(() =>
        {
            _o.DebugFault?.Invoke();
            var result = _game.SubmitExternal(HumanSeat, resp);
            if (!result.Ok)
            {
                // P5, human seat: the engine's reason is shown and the request asked again; counted in the record.
                rejected = _lastRejection = result.Rejection?.Reason ?? "(no reason)";
                return;
            }
            _lastRejection = null;
            var took = back ? null : Taking(req, pick, pairs, rest);
            if (took != null) _log!.Took(_game.SeatHandle(HumanSeat), took);
            Observe(_game, _log!);
            if (req is SearchLibraryRequest && !back && pick.Length == 0) _log!.EmptySearch();
            Advance();
        });
        ok = rejected == null && done == Ok();
        return rejected != null ? Rejected(rejected) : done;
    }

    // The log's words for an accepted answer to a look or a search (null when there is nothing to add).
    private static GameLog.Taking? Taking(DecisionRequest req, int[] pick, int[][] pairs, string? rest)
    {
        var none = Array.Empty<string>();
        switch (req)
        {
            case LibraryLookRequest l when l.CardDefinitions.Length == l.Cards.Length:
            {
                var taken = pick.Where(i => i < l.Cards.Length).Select(i => l.CardDefinitions[i]).ToList();
                var yard = pairs.Where(x => x.Length > 0 && x[0] < l.Cards.Length).Select(x => l.CardDefinitions[x[0]]).ToList();
                int at = pick.Where(i => i >= l.Cards.Length).Select(i => i - l.Cards.Length).FirstOrDefault();
                string to = l.FaceDown ? "exiled face down"
                    : l.Destinations is { } d && at < d.Length && d[at] == "battlefield" ? "onto the battlefield" : "into your hand";
                int left = l.Cards.Length - taken.Count - yard.Count;
                string? then = left == 0 ? null
                    : rest == null ? null
                    : (left == 1 ? "The other card " : "The other " + left.ToString(System.Globalization.CultureInfo.InvariantCulture) + " cards ")
                        + (rest == "bottom" ? "went to the bottom of your library in a random order." : "stayed on top of your library.");
                return new(taken, l.PlayerIndex, to, yard, then);
            }
            case SearchLibraryRequest s when pick.Length > 0 && !s.CardDefinitions.IsDefaultOrEmpty:
            {
                var taken = pick.Select(i => s.Cards.IndexOf(s.Eligible[i])).Where(k => k >= 0 && k < s.CardDefinitions.Length)
                    .Select(k => s.CardDefinitions[k]).ToList();
                // The engine's sentence says where a searched card goes ("... put it into your hand, then shuffle.").
                return new(taken, s.LibraryOwner, null, none, s.Sentence == null ? null : "(" + s.Sentence.Trim() + ")");
            }
            default: return null;
        }
    }

    private string Concede()
    {
        lock (_lock)
        {
            if (_game == null || _game.EndedBy != null) return Error("no game in progress");
            _resolving = null;
            _stopped = null;
            _repeated = null;
            _answers.Add(new HumanAnswer(-1, Array.Empty<int>(), Array.Empty<int[]>(), Concede: true));
            _moves.Begin(false);   // the rest of the game is not played back
            return Guard(() =>
            {
                _game.Leave(HumanSeat);   // 104.3a
                Observe(_game, _log!);
                _lastRejection = null;
                Advance();
            });
        }
    }

    /// <summary>Runs a game step; an error is kept for the bug report and the page is told to make one.</summary>
    private string Guard(Action step)
    {
        try { step(); return Ok(); }
        catch (Exception e)
        {
            _problem = e.ToString();
            return Write(w => { w.WriteBoolean("ok", false); w.WriteString("crashed", BugReport.Scrub(e.Message)); });
        }
    }

    private string Report()
    {
        lock (_lock)
        {
            if (_game == null) return Error("start a game first");
            if (_o.ReportDir == null) return Error("this program has nowhere to save reports");
            try
            {
                string name = BugReport.Save(_o.ReportDir, _game.GameSeed, ReportText());
                return Write(w => { w.WriteBoolean("ok", true); w.WriteString("file", name); w.WriteString("folder", Path.GetFileName(_o.ReportDir)); });
            }
            catch (Exception e) { return Error("the report could not be saved: " + e.Message); }
        }
    }

    private string ReportText() => BugReport.Write(new BugReport.Input(_game!.GameSeed, _deck, SeatsFor(_deck), _game.SeatHandle(HumanSeat),
        _log!, _answers, _lastRejection, _problem, _result?.EndedBy, _opponents, _opponentVersion));

    /// <summary>
    /// Plays a bug report's game again: the same deck, seed, computer players and answers, through the same calls the
    /// page makes. Returns the report as it reads at that point, or why it cannot be replayed. No port is opened.
    /// </summary>
    public (string? Report, string? Error) Replay(string report)
    {
        var lines = report.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        // The last marker: an engine's error message above it cannot put one after the real one.
        int at = lines.LastIndexOf(BugReport.ReplayMarker);
        if (at < 0 || at + 1 >= lines.Count) return (null, "this is not a bug report: it has no replay data");
        try
        {
            using var doc = JsonDocument.Parse(lines[at + 1]);
            var data = doc.RootElement;
            string play = data.GetProperty("play").GetString()!, engine = data.GetProperty("engine").GetString()!;
            if (play != PlayVersion.Current || engine != EngineVersion.Current)
                return (null, $"this report was saved by play {play} (engine {engine}); this copy is play {PlayVersion.Current} " +
                    $"(engine {EngineVersion.Current}). Check out play {play} (git log --oneline --grep \"play {play}:\") and replay it there.");
            lock (_lock)
            {
                var started = NewGame(Element(new { deck = data.GetProperty("deck").GetString(), seed = data.GetProperty("seed").GetUInt64(),
                    opponents = data.GetProperty("opponents").GetString() }));
                if (_game == null) return (null, "the game could not be started: " + started);
                if (data.GetProperty("opponentVersion").GetString() != _opponentVersion)
                    return (null, "the computer players are another version than in this report");
                int n = 0;
                foreach (var a in data.GetProperty("answers").EnumerateArray())
                {
                    int before = _answers.Count;
                    string said = a.GetProperty("concede").GetBoolean() ? Concede() : AnswerReq(a);
                    n++;
                    // A refused answer or an engine error is part of the game; an answer that was not taken is not.
                    if (_answers.Count != before + 1) return (null, $"the replay went a different way at answer {n}: {said}");
                }
                return (ReportText(), null);
            }
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return (null, "the replay data could not be read: " + e.Message);
        }
    }

    private static JsonElement Element<T>(T value) => JsonSerializer.SerializeToElement(value);

    private string ArtStatus() => Write(w =>
    {
        w.WriteBoolean("ok", Art != null);
        Art?.WriteStatus(w);
    });

    private string Missing() => Write(w =>
    {
        w.WriteStartArray("decks");
        foreach (var d in NotWorking.Read(_o.DecksDir, DeckOrder))
        {
            w.WriteStartObject();
            w.WriteString("deck", d.Name);
            w.WriteNumber("lines", d.Lines);
            w.WriteStartArray("cards");
            foreach (var c in d.Cards)
            {
                w.WriteStartObject();
                w.WriteString("name", c.Name);
                w.WriteNumber("count", c.Count);
                w.WriteString("why", c.Why);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
    });

    // The page's word that it will show the computer players' moves; it changes nothing the game does.
    private static bool Watching(JsonElement body) => body.TryGetProperty("watch", out var w) && w.ValueKind == JsonValueKind.True;

    /// <summary>The game log reads the human seat's view after every engine step (§2; P2: that seat's handle only).</summary>
    private void Observe(Runner.Session game, GameLog log)
    {
        // A repeating (§4zh) is one step of the engine: the log names its start and end around what it changed.
        var marks = game.LoopMarks();
        var ended = new List<LoopEndedEvent>();
        bool repeating = false;
        for (; _marksSeen < marks.Count; _marksSeen++)
        {
            if (marks[_marksSeen] is LoopProposedEvent p) { _proposed = p; log.LoopStarted(p); }
            else if (marks[_marksSeen] is LoopEndedEvent e)
            {
                ended.Add(e);
                repeating = true;
                _repeated = new Repeated(e.PlayerIndex, e.Rounds, _proposed?.Times ?? e.Rounds, e.Reason, e.StoppedBy);
            }
        }
        log.Observe(game.SeatHandle(HumanSeat), quietChoices: repeating);
        foreach (var e in ended) log.LoopEnded(e, _repeated!.Times);
        _moves.Observe(game.SeatHandle(HumanSeat), log.Lines.Count);
        if (_o.DebugLogLine?.Invoke(game) is string raw) log.AddRaw(raw);
    }

    /// <summary>Bots answer until seat 0 is asked something or the game ends; at the end, P4 and the record.</summary>
    private void Advance()
    {
        var g = _game!;
        try
        {
            int? seat = g.Advance();
            if (seat == HumanSeat) return;
            if (seat != null) throw new InvalidOperationException($"seat {seat} is external");
        }
        finally { _thinking = -1; }
        _result = g.Finish(keepLog: false);
        if (_o.RecordsPath != null)
        {
            try
            {
                var dir = Path.GetDirectoryName(Path.GetFullPath(_o.RecordsPath));
                if (dir != null) Directory.CreateDirectory(dir);
                File.AppendAllText(_o.RecordsPath, _result.RecordLine + "\n", new UTF8Encoding(false));
            }
            catch (Exception e) { _recordError = e.Message; }
        }
    }

    /// <summary>The game's finished record line (tests).</summary>
    public string? LastRecordLine { get { lock (_lock) return _result?.RecordLine; } }
    /// <summary>The game log (tests).</summary>
    public GameLog? Log { get { lock (_lock) return _log; } }
    private readonly Moves _moves = new();
    /// <summary>How often the moves read the seat's view (tests).</summary>
    public int MoveReads => _moves.Reads;
    /// <summary>The running game (tests, runner side).</summary>
    public Runner.Session? Game { get { lock (_lock) return _game; } }

    private string State()
    {
        lock (_lock)
        {
            return Write(w =>
            {
                w.WriteString("play", PlayVersion.Current);
                w.WriteString("engine", EngineVersion.Current);   // shown on the page, so the user can tell which build runs
                w.WriteStartArray("decks");
                foreach (var d in DeckOrder) w.WriteStringValue(d);
                w.WriteEndArray();
                w.WriteString("defaultDeck", DefaultDeck);
                Art?.WritePictures(w, _log?.Facts ?? Enumerable.Empty<KeyValuePair<string, CardFactsView>>());
                w.WriteStartArray("opponentChoices");
                foreach (var a in OpponentChoices) w.WriteStringValue(a);
                w.WriteEndArray();
                if (_game == null) { w.WriteNull("game"); return; }
                w.WriteStartObject("game");
                w.WriteNumber("id", _gameId);
                w.WriteNumber("seed", _game.GameSeed);   // the user's own choice, shown to reproduce a game
                w.WriteString("deck", _deck);
                w.WriteStartArray("seatDecks");
                foreach (var d in SeatsFor(_deck)) w.WriteStringValue(d);
                w.WriteEndArray();
                w.WriteString("opponents", _opponents);
                w.WriteNumber("rejections", _game.Rejections[HumanSeat]);
                w.WriteString("lastRejection", _lastRejection);
                if (_result == null) w.WriteNull("end");
                else
                {
                    w.WriteStartObject("end");
                    w.WriteString("endedBy", _result.EndedBy);
                    w.WriteBoolean("replayOk", _result.ReplayOk);
                    w.WriteString("replayDifference", _result.ReplayDifference);
                    w.WriteString("agentError", _result.AgentError);
                    w.WriteString("recordsPath", _o.RecordsPath);
                    w.WriteString("recordError", _recordError);
                    w.WriteEndObject();
                }
                w.WriteEndObject();
                w.WriteStartObject("view");
                HumanSeatView.Write(w, _game.SeatHandle(HumanSeat));
                HumanSeatView.WriteTypeChoice(w, _game.SeatHandle(HumanSeat), _ownDeck);
                w.WriteEndObject();
                if (_result == null && _problem == null) WriteResolve(w, _game.SeatHandle(HumanSeat));
                WriteRepeated(w);
                _log!.Write(w);
                _moves.Write(w);
                if (_o.DebugExtra != null)
                {
                    w.WritePropertyName("debug");
                    JsonSerializer.Serialize(w, _o.DebugExtra(_game));
                }
            });
        }
    }

    private static string Ok() => Write(w => w.WriteBoolean("ok", true));
    private static string Rejected(string reason) => Write(w => { w.WriteBoolean("ok", false); w.WriteString("rejected", reason); });
    private static string Error(string message) => Write(w => { w.WriteBoolean("ok", false); w.WriteString("error", message); });

    private static string Write(Action<Utf8JsonWriter> body)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            body(w);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }
}
