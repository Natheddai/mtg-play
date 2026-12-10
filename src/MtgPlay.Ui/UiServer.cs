using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MtgEngine;

namespace MtgPlay.Ui;

public sealed class UiOptions
{
    /// <summary>0 = any free port (tests).</summary>
    public int Port { get; init; } = 5170;
    public required string DecksDir { get; init; }
    /// <summary>Where finished games are appended (play-record/2, one line per game). Null = not written (tests).</summary>
    public string? RecordsPath { get; init; }
    /// <summary>Test only, runner side: changes the setup before a game starts (the non-interference test).</summary>
    public Func<Runner.Setup, Runner.Setup>? SetupTransform { get; init; }
    /// <summary>Test only, runner side: a value added to /api/state under "debug" (the ablation of the P2 test).</summary>
    public Func<Runner.Session, object?>? DebugExtra { get; init; }
}

/// <summary>
/// The human seat's host (ruling PLAY-2026-12-05-ui-slice1 §1-2). Owns one game at a time: a <see cref="Runner.Session"/>
/// with seat 0 the <see cref="HumanAgent"/> and seats 1-3 random-2, answering as in the runner. Listens on 127.0.0.1
/// only. The page reads only GET /api/state (seat 0's <see cref="HumanSeatView"/> plus the game's id and seed) and
/// writes only POST /api/answer and POST /api/concede (and POST /api/new to start a game from the start page).
/// </summary>
public sealed class UiServer : IAsyncDisposable
{
    public const int HumanSeat = 0;
    public const string OpponentAgent = "random-2";
    public static readonly string[] DeckOrder = Decks.DefaultSeats;   // dain, frodo, slow_samurai, vrondiss
    public const string DefaultDeck = "frodo";

    private readonly UiOptions _o;
    private readonly object _lock = new();
    private WebApplication? _app;
    private Runner.Session? _game;
    private string _deck = DefaultDeck;
    private int _gameId;
    private string? _lastRejection;
    private GameResult? _result;
    private string? _recordError;

    public UiServer(UiOptions o) { _o = o; }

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

        app.MapGet("/", () => Asset("index.html", "text/html; charset=utf-8"));
        app.MapGet("/app.css", () => Asset("app.css", "text/css; charset=utf-8"));
        app.MapGet("/app.js", () => Asset("app.js", "text/javascript; charset=utf-8"));
        app.MapGet("/api/state", () => Json(State()));
        app.MapPost("/api/new", async (HttpRequest rq) => Json(NewGame(await ReadBody(rq))));
        app.MapPost("/api/answer", async (HttpRequest rq) => Json(AnswerReq(await ReadBody(rq))));
        app.MapPost("/api/concede", () => Json(Concede()));

        await app.StartAsync();
        _app = app;
        Addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.ToList();
    }

    public Task WaitForShutdownAsync() => _app!.WaitForShutdownAsync();

    public async ValueTask DisposeAsync()
    {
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
        ulong seed = body.TryGetProperty("seed", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetUInt64() : 0;
        if (!DeckOrder.Contains(deck)) return Error($"unknown deck '{deck}'");
        lock (_lock)
        {
            var setup = Runner.Prepare(_o.DecksDir, SeatsFor(deck));
            if (_o.SetupTransform != null) setup = _o.SetupTransform(setup);
            var agents = new IAgent[] { new HumanAgent() }.Concat(Enumerable.Range(1, 3).Select(_ => AgentRegistry.Create(OpponentAgent))).ToArray();
            _game = new Runner.Session(setup, agents, seed, new RunOptions());
            _deck = deck;
            _gameId++;
            _lastRejection = null;
            _result = null;
            _recordError = null;
            Advance();
            return Ok();
        }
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
            var resp = Prompts.Answer(req, requestId, pick, pairs, out var err);
            if (resp == null) return Error(err!);
            var result = _game.SubmitExternal(HumanSeat, resp);
            if (!result.Ok)
            {
                // P5, human seat: the engine's reason is shown and the request asked again; counted in the record.
                _lastRejection = result.Rejection?.Reason ?? "(no reason)";
                return Rejected(_lastRejection);
            }
            _lastRejection = null;
            Advance();
            return Ok();
        }
    }

    private string Concede()
    {
        lock (_lock)
        {
            if (_game == null || _game.EndedBy != null) return Error("no game in progress");
            _game.Leave(HumanSeat);   // 104.3a
            _lastRejection = null;
            Advance();
            return Ok();
        }
    }

    /// <summary>Bots answer until seat 0 is asked something or the game ends; at the end, P4 and the record.</summary>
    private void Advance()
    {
        var g = _game!;
        while (true)
        {
            int? seat = g.Advance();
            if (seat == HumanSeat) return;
            if (seat == null) break;
            throw new InvalidOperationException($"seat {seat} is external");
        }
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
                if (_game == null) { w.WriteNull("game"); return; }
                w.WriteStartObject("game");
                w.WriteNumber("id", _gameId);
                w.WriteNumber("seed", _game.GameSeed);   // the user's own choice, shown to reproduce a game
                w.WriteString("deck", _deck);
                w.WriteStartArray("seatDecks");
                foreach (var d in SeatsFor(_deck)) w.WriteStringValue(d);
                w.WriteEndArray();
                w.WriteString("opponents", OpponentAgent);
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
                w.WriteEndObject();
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
