using System.Collections.Immutable;
using System.Net;
using System.Text;
using System.Text.Json;
using MtgEngine;
using MtgPlay;
using MtgPlay.Ui;

namespace MtgPlay.Tests;

/// <summary>
/// Interface slice 2 (ruling PLAY-2026-12-12-ui-slice2): the request checks (§1), the game log (§2, §6), commander damage
/// dealt (§4) and the search wording (§4b).
/// </summary>
public static partial class Program
{
    private static void Ui2Tests()
    {
        Test("§1 ui: a request with a foreign Host is refused 403 (ablation: without the check it is served)", UiForeignHost);
        Test("§1 ui: a POST with a foreign Origin is refused 403 (ablation: without the check it is accepted)", UiForeignOrigin);
        Test("§1 ui: a POST that is not application/json is refused 415 (ablation: without the check it is accepted)", UiPlainTextBody);
        Test("§2 log: each kind of line, from two views of the same seat, with its exact text", UiLogKinds);
        Test("§6 P2 log: the log is byte-identical when seat 1's library order differs, through turn 4, and names no object id (ablation)", UiLogNonInterference);
        Test("§6 log: which kinds of line the pinned decks reach in the scripted games", UiLogReached);
        Test("§3 ui: the combat panel's data (an attack and a block) and a graveyard card's text reach the page", UiCombatAndGraveyard);
        Test("§4 ui: commander damage your commander dealt shows on that opponent's panel (a game where it attacks)", UiCommanderDamageDealt);
        Test("§4b ui: the search heading, Take none, the read-back card labels and the hand label", UiSearchWording);
    }

    // ---------------------------------------------------------------- §1 request checks

    private static HttpStatusCode Send(Ui ui, HttpMethod m, string path, string? host = null, string? origin = null,
        string? body = null, string type = "application/json")
    {
        var rq = new HttpRequestMessage(m, path);
        if (host != null) rq.Headers.Host = host;
        if (origin != null) rq.Headers.Add("Origin", origin);
        if (body != null) rq.Content = new StringContent(body, Encoding.UTF8, type);
        using var r = ui.Http.Send(rq);
        return r.StatusCode;
    }

    private static int PortOf(Ui ui) => new Uri(ui.Server.Url).Port;

    private static void UiForeignHost()
    {
        using (var ui = new Ui(UiOpts()))
        {
            int port = PortOf(ui);
            Eq((int)Send(ui, HttpMethod.Get, "/api/state"), 200, "own Host");
            Eq((int)Send(ui, HttpMethod.Get, "/api/state", host: $"localhost:{port}"), 200, "localhost Host");
            Eq((int)Send(ui, HttpMethod.Get, "/api/state", host: $"evil.example:{port}"), 403, "foreign Host");
            Eq((int)Send(ui, HttpMethod.Get, "/", host: "evil.example"), 403, "foreign Host, page");
            Eq((int)Send(ui, HttpMethod.Get, "/api/state", host: $"127.0.0.1:{port + 1}"), 403, "other port");
        }
        using (var abl = new Ui(UiOpts() with { SkipCheck = RequestCheck.Host }))
            Eq((int)Send(abl, HttpMethod.Get, "/api/state", host: "evil.example"), 200, "ablation: Host check off");
    }

    private static string AnswerBody(Ui ui)
    {
        ui.Post("/api/new", new { deck = "frodo", seed = 0 });
        using var doc = JsonDocument.Parse(ui.State());
        var p = doc.RootElement.GetProperty("view").GetProperty("prompt");
        return JsonSerializer.Serialize(new { requestId = p.GetProperty("requestId").GetInt32(), pick = new[] { 0 }, pairs = Array.Empty<int[]>() });
    }

    private static void UiForeignOrigin()
    {
        using (var ui = new Ui(UiOpts()))
        {
            int port = PortOf(ui);
            string body = AnswerBody(ui);
            Eq((int)Send(ui, HttpMethod.Post, "/api/answer", origin: "https://evil.example", body: body), 403, "foreign Origin");
            Eq((int)Send(ui, HttpMethod.Post, "/api/answer", origin: $"http://127.0.0.1:{port + 1}", body: body), 403, "other port Origin");
            Eq((int)Send(ui, HttpMethod.Post, "/api/answer", origin: "null", body: body), 403, "null Origin");
            Eq((int)Send(ui, HttpMethod.Post, "/api/answer", origin: $"http://localhost:{port}", body: body), 200, "own Origin");
        }
        using (var abl = new Ui(UiOpts() with { SkipCheck = RequestCheck.Origin }))
            Eq((int)Send(abl, HttpMethod.Post, "/api/answer", origin: "https://evil.example", body: AnswerBody(abl)), 200, "ablation: Origin check off");
    }

    private static void UiPlainTextBody()
    {
        using (var ui = new Ui(UiOpts()))
        {
            string body = AnswerBody(ui);
            Eq((int)Send(ui, HttpMethod.Post, "/api/answer", body: body, type: "text/plain"), 415, "text/plain");
            Eq((int)Send(ui, HttpMethod.Post, "/api/new", body: "{}", type: "application/x-www-form-urlencoded"), 415, "form");
            Eq((int)Send(ui, HttpMethod.Post, "/api/answer", body: body), 200, "application/json");
        }
        using (var abl = new Ui(UiOpts() with { SkipCheck = RequestCheck.ContentType }))
            Eq((int)Send(abl, HttpMethod.Post, "/api/answer", body: AnswerBody(abl), type: "text/plain"), 200, "ablation: Content-Type check off");
    }

    // ---------------------------------------------------------------- §2 the log's lines

    /// <summary>A real view of seat 0 in its first main phase, the base the synthetic changes start from.</summary>
    private static PlayerView BaseView()
    {
        using var ui = new Ui(UiOpts());
        ui.Post("/api/new", new { deck = "frodo", seed = 0 });
        for (int n = 0; n < 500; n++)
        {
            var v = ui.Server.Game!.SeatHandle(0).View();
            if (!v.Status.IsPreGame && v.Step == TurnStep.Main1 && v.ActivePlayer == 0 && v.Stack.Length == 0) return v;
            using var doc = JsonDocument.Parse(ui.State());
            ClickFirst(ui, doc.RootElement.GetProperty("view").GetProperty("prompt"));
        }
        throw new Exception("no first main phase of seat 0");
    }

    private static string LogText(PlayerView a, PlayerView b, string? step = null)
    {
        var lines = GameLog.Diff(a, b, ref step);
        return string.Join("\n", lines.Select(l => l.ToText(d => d, b.Seat)));
    }

    private static PlayerView WithSeat(PlayerView v, int seat, Func<SeatView, SeatView> f) =>
        v with { Seats = v.Seats.Select(s => s.Seat == seat ? f(s) : s).ToImmutableArray() };

    private static PermanentView Perm(PlayerView v, int oid, string def, int controller, bool token = false) =>
        new(oid, def, controller, controller, false, false, 0, token, 0, null, null, ImmutableArray<int>.Empty,
            ImmutableArray.Create("Creature"), ImmutableArray<string>.Empty, ImmutableArray<string>.Empty, 2, 2,
            ImmutableArray<string>.Empty, null, null, null, ImmutableArray<int>.Empty);

    private static void UiLogKinds()
    {
        var a0 = BaseView();
        var a = a0 with { Battlefield = a0.Battlefield.Add(Perm(a0, 9100, "llanowar_elves", 1)) };
        string Expect(string kind, PlayerView b, string want, string? step = null)
        {
            string got = LogText(a, b, step);
            Eq(got, want, kind);
            Console.WriteLine($"  {kind}: {got.Replace("\n", " | ")}");
            return got;
        }
        var spell = new StackItemView(9001, StackItemKind.Spell, "lightning_bolt", 1, null,
            ImmutableArray.Create(new Target(TargetType.Player, 2)), false, false, null);
        var trig = new StackItemView(9002, StackItemKind.TriggeredAbility, "soul_warden", 2, 77, ImmutableArray<Target>.Empty, false, false, "When a creature enters, gain 1 life");
        var act = new StackItemView(9003, StackItemKind.ActivatedAbility, "basilisk_collar", 0, 78, ImmutableArray<Target>.Empty, false, false, "Equip {2}");

        // Turn and step (a step's name only before something that happened in it).
        Expect("turn", a with { TurnNumber = a.TurnNumber + 1, ActivePlayer = 1, Step = TurnStep.Untap },
            $"Turn {a.TurnNumber + 1}: Seat 2’s turn");
        Expect("step", WithSeat(a with { Step = TurnStep.Main2 }, 1, s => s with { Life = s.Life - 1 }),
            $"Second main phase\nSeat 2 lost 1 life ({a.Seats[1].Life} → {a.Seats[1].Life - 1})");
        Eq(LogText(a, a with { Step = TurnStep.Main2 }), "", "a quiet step has no line");

        // The stack.
        Expect("stack-put spell", a with { Stack = ImmutableArray.Create(spell) }, "Seat 2 cast lightning_bolt, targeting Seat 3");
        Expect("stack-put trigger", a with { Stack = ImmutableArray.Create(trig) }, "Soul_warden triggered: When a creature enters, gain 1 life");
        Expect("stack-put activated", a with { Stack = ImmutableArray.Create(act) }, "You activated basilisk_collar: Equip {2}");
        // Modes, X and as-enters choices (public): as the engine's description and X give them.
        var modal = spell with { DefinitionId = "klauths_will", Targets = ImmutableArray<Target>.Empty, Description = "Breathe Flame.\nX = 2.", X = 2 };
        Expect("stack-put modes", a with { Stack = ImmutableArray.Create(modal) }, "Seat 2 cast klauths_will: Breathe Flame. X = 2.");
        var xAbility = act with { X = 3 };
        Expect("stack-put X", a with { Stack = ImmutableArray.Create(xAbility) }, "You activated basilisk_collar with X = 3: Equip {2}");
        var horn = Perm(a, 9120, "heralds_horn", 1) with { Chosen = "Dragon" };
        Expect("chosen", a with { Battlefield = a.Battlefield.Add(horn) },
            "Heralds_horn entered the battlefield under Seat 2’s control");   // the choice comes from PublicChoices
        var held = a with { Battlefield = a.Battlefield.Add(horn) };
        Eq(LogText(held, held), "", "a choice is logged once");
        var withSpell = a with { Stack = ImmutableArray.Create(spell) };
        string got = LogText(withSpell, WithSeat(a, 1, s => s with { Graveyard = s.Graveyard.Add(new CardView(9101, "lightning_bolt")) }));
        Eq(got, "Lightning_bolt left the stack, to Seat 2’s graveyard", "stack-leave to graveyard");
        var creature = spell with { DefinitionId = "grizzly_bears", Targets = ImmutableArray<Target>.Empty };
        got = LogText(a with { Stack = ImmutableArray.Create(creature) }, a with { Battlefield = a.Battlefield.Add(Perm(a, 9102, "grizzly_bears", 1)) });
        Eq(got, "Grizzly_bears resolved and entered the battlefield under Seat 2’s control", "resolve-enter");
        Eq(LogText(a with { Stack = ImmutableArray.Create(trig) }, a), "The ability of soul_warden left the stack", "stack-leave ability");

        // The battlefield.
        var p0 = a.Battlefield[0];
        var gone = a with { Battlefield = a.Battlefield.RemoveAt(0) };
        Expect("bf-to-graveyard", WithSeat(gone, p0.Owner, s => s with { Graveyard = s.Graveyard.Add(new CardView(9103, p0.DefinitionId)) }),
            $"{Cap(p0.DefinitionId)} went to {(p0.Owner == 0 ? "your" : $"Seat {p0.Owner + 1}’s")} graveyard");
        Expect("bf-to-exile", gone with { Exile = a.Exile.Add(new CardView(9104, p0.DefinitionId)) }, $"{Cap(p0.DefinitionId)} was exiled");
        Expect("bf-to-command", WithSeat(gone, p0.Owner, s => s with { CommandZone = s.CommandZone.Add(new CardView(9105, p0.DefinitionId)) }),
            $"{Cap(p0.DefinitionId)} went to the command zone");
        Expect("bf-leave", gone, $"{Cap(p0.DefinitionId)} left the battlefield");
        Expect("bf-enter token", a with { Battlefield = a.Battlefield.Add(Perm(a, 9106, "soldier", 3, token: true)) },
            "A soldier token entered the battlefield under Seat 4’s control");

        // Public zones.
        Expect("graveyard-add", WithSeat(a, 2, s => s with { Graveyard = s.Graveyard.Add(new CardView(9107, "opt")) }), "Opt was put into Seat 3’s graveyard");
        Expect("exile-add", a with { Exile = a.Exile.Add(new CardView(9108, "opt")) }, "Opt was exiled");
        var inGy = WithSeat(a, 2, s => s with { Graveyard = s.Graveyard.Add(new CardView(9109, "opt")) });
        Eq(LogText(inGy, a), "Opt left Seat 3’s graveyard", "graveyard-leave");
        Eq(LogText(a with { Exile = a.Exile.Add(new CardView(9110, "opt")) }, a), "Opt left exile", "exile-leave");

        // Hands: another seat's by count only; your own by name.
        Expect("draw", WithSeat(a, 1, s => s with { HandSize = s.HandSize + 1, LibrarySize = s.LibrarySize - 1 }), "Seat 2 drew a card");
        Expect("draw 2", WithSeat(a, 3, s => s with { HandSize = s.HandSize + 2, LibrarySize = s.LibrarySize - 2 }), "Seat 4 drew 2 cards");
        Expect("hand-add", WithSeat(a, 1, s => s with { HandSize = s.HandSize + 1 }), "Seat 2 put a card into their hand");
        var drew = WithSeat(a, 0, s => s with { LibrarySize = s.LibrarySize - 1 }) with { Self = a.Self with { Hand = a.Self.Hand.Add(new CardView(9111, "opt")) } };
        Expect("draw-own", drew, "You drew opt");
        Expect("hand-add-own", a with { Self = a.Self with { Hand = a.Self.Hand.Add(new CardView(9114, "opt")) } }, "Opt was put into your hand");
        Expect("game-over", a with { Status = a.Status with { IsGameOver = true, Winner = 2 } }, "The game is over: Seat 3 won");

        // Combat.
        var atk = Perm(a, 9112, "grizzly_bears", 0) with { AttackingPlayer = 2 };
        var withAtk = a with { Battlefield = a.Battlefield.Add(atk) };
        got = LogText(a with { Battlefield = a.Battlefield.Add(atk with { AttackingPlayer = null }) }, withAtk);
        Eq(got, "You attacked with grizzly_bears → Seat 3", "attack");
        var blk = Perm(a, 9113, "wall_of_wood", 2);
        got = LogText(withAtk with { Battlefield = withAtk.Battlefield.Add(blk) },
            withAtk with { Battlefield = withAtk.Battlefield.Add(blk with { BlockingAttackers = ImmutableArray.Create(9112) }) });
        Eq(got, "Wall_of_wood blocks grizzly_bears", "block");

        // Life, poison, commander damage, leaving.
        Expect("life", WithSeat(a, 2, s => s with { Life = s.Life + 3 }), $"Seat 3 gained 3 life ({a.Seats[2].Life} → {a.Seats[2].Life + 3})");
        Expect("poison", WithSeat(a, 1, s => s with { PoisonCounters = 2 }), "Poison counters on Seat 2: 2");
        Expect("commander-damage", WithSeat(a, 1, s => s with { CommanderDamageTaken = ImmutableArray.Create(new CommanderDamageView(1, "frodo_cmdr", 4)) }),
            "Frodo_cmdr dealt 4 commander damage to Seat 2 (total 4)");
        Expect("lost", WithSeat(a, 3, s => s with { HasLost = true }), "Seat 4 lost the game");
        Expect("left", WithSeat(a, 0, s => s with { HasLeft = true }), "You left the game");
    }

    private static string Cap(string t) => t.Length > 0 ? char.ToUpperInvariant(t[0]) + t[1..] : t;

    // ---------------------------------------------------------------- §6 the log and P2

    /// <summary>The "log" property of each /api/state body in a window of one game, through <paramref name="maxTurn"/>.</summary>
    private static (List<string> Logs, List<string> Seat1Hands, string? Leak) LogWindow(int maxTurn,
        Func<Runner.Setup, Runner.Setup>? transform, Func<Runner.Session, string?>? debugLine = null)
    {
        using var ui = new Ui(UiOpts(transform: transform) with { DebugLogLine = debugLine });
        ui.Post("/api/new", new { deck = "frodo", seed = 0 });
        var logs = new List<string>();
        var hands = new List<string>();
        string? leak = null;
        for (int n = 0; n < 20000; n++)
        {
            string body = ui.State();
            using var doc = JsonDocument.Parse(body);
            var view = doc.RootElement.GetProperty("view");
            if (view.GetProperty("turn").GetInt32() > maxTurn || doc.RootElement.GetProperty("game").GetProperty("end").ValueKind != JsonValueKind.Null) break;
            var log = doc.RootElement.GetProperty("log");
            logs.Add(log.GetRawText());
            var engine = ui.Server.Game!.Engine;
            hands.Add(string.Join(",", engine.ViewFor(1).Self.Hand.Select(c => c.DefinitionId)));
            leak ??= HiddenIdIn(body, engine);
            var oids = new List<int>();
            CollectOids(log, oids);
            if (oids.Count > 0) leak ??= "the log carries an object id";
            ClickFirst(ui, view.GetProperty("prompt"));
        }
        return (logs, hands, leak);
    }

    private static void UiLogNonInterference()
    {
        const int maxTurn = 4;
        var a = LogWindow(maxTurn, null);
        Assert(a.Leak == null, a.Leak ?? "");
        string last = a.Logs[^1];
        Assert(last.Contains("drew a card"), "the window reaches another seat's draw");
        var setup = Runner.Prepare(DecksDir, UiServer.SeatsFor("frodo"));
        var lib = setup.SeatDecks[1].Library;
        int tried = 0;
        for (int i = lib.Count - 1; i > 0 && tried < 12; i--)
        {
            int j = Enumerable.Range(0, i).Reverse().FirstOrDefault(k => lib[k] != lib[i], -1);
            if (j < 0) continue;
            tried++;
            var b = LogWindow(maxTurn, s => SwapSeat1(s, i, j));
            if (!b.Seat1Hands.SequenceEqual(a.Seat1Hands)) continue;
            Eq(b.Logs.Count, a.Logs.Count, "seat-0 decisions in the window");
            for (int k = 0; k < a.Logs.Count; k++)
                Assert(a.Logs[k] == b.Logs[k], $"the log differs at seat-0 decision {k} after swapping seat 1's library cards {i} and {j}");
            Assert(b.Leak == null, b.Leak ?? "");
            Console.WriteLine($"  log non-interference: seat 1 decklist {i} ({lib[i]}) <-> {j} ({lib[j]}), {a.Logs.Count} logs identical through turn {maxTurn}");

            // Ablation: a test-only line made from seat 1's library order (runner side) must make the logs differ.
            string Digest(Runner.Setup s) => string.Join(",", s.SeatDecks[1].Library).GetHashCode(StringComparison.Ordinal).ToString("x");
            string? d1 = null, d2 = null;
            var x = LogWindow(maxTurn, s => { d1 = Digest(s); return s; }, _ => "seat 1 library " + d1);
            var y = LogWindow(maxTurn, s => { var t = SwapSeat1(s, i, j); d2 = Digest(t); return t; }, _ => "seat 1 library " + d2);
            Assert(!x.Logs.SequenceEqual(y.Logs), "ablation: a log line built from seat 1's library order must be caught");
            return;
        }
        throw new Exception("no swap of seat 1's library stayed below its hand in 12 tries");
    }

    /// <summary>Plays one game to the end with the clicker given, reading the log at the end.</summary>
    private static (JsonElement Final, int Rejections) PlayWith(Ui ui, string deck, ulong seed, Func<JsonElement, JsonElement, (int[] Pick, int[][] Pairs)> pick)
    {
        ui.Post("/api/new", new { deck, seed });
        int rejected = 0;
        for (int n = 0; n < 50000; n++)
        {
            using var doc = JsonDocument.Parse(ui.State());
            var root = doc.RootElement;
            if (root.GetProperty("game").GetProperty("end").ValueKind != JsonValueKind.Null) return (root.Clone(), rejected);
            var prompt = root.GetProperty("view").GetProperty("prompt");
            var (p, q) = pick(prompt, root.GetProperty("view"));
            var res = ui.Post("/api/answer", new { requestId = prompt.GetProperty("requestId").GetInt32(), pick = p, pairs = q });
            if (!res.GetProperty("ok").GetBoolean())
            {
                rejected++;
                var (p2, q2) = Prompts.FirstOption(prompt);
                var r2 = ui.Post("/api/answer", new { requestId = prompt.GetProperty("requestId").GetInt32(), pick = p2, pairs = q2 });
                Assert(r2.GetProperty("ok").GetBoolean(), "fallback answer refused: " + r2);
            }
        }
        throw new Exception("game did not end in 50,000 answers");
    }

    /// <summary>
    /// A bolder clicker (test only): plays a land, else casts its commander or another spell it can pay for (tapping mana
    /// by the engine's own plan, one step per answer), attacks with everything at the first player offered, never blocks;
    /// otherwise answers like the scripted clicker.
    /// </summary>
    private static (int[], int[][]) Bold(JsonElement prompt, JsonElement view)
    {
        string kind = prompt.GetProperty("kind").GetString()!;
        var opts = prompt.GetProperty("options").EnumerateArray().ToList();
        (int[], int[][]) One(int i) => (new[] { i }, Array.Empty<int[]>());
        if (kind == nameof(PriorityActionRequest))
        {
            var cmd = view.GetProperty("you").GetProperty("seat").GetInt32();
            var cmdZone = view.GetProperty("seats")[cmd].GetProperty("commandZone").EnumerateArray().Select(c => c.GetProperty("oid").GetInt32()).ToHashSet();
            bool Is(JsonElement o, string action) => o.GetProperty("action").GetString() == action;
            bool Flag(JsonElement o, string f) => o.TryGetProperty(f, out var x) && x.GetBoolean();
            var land = opts.FirstOrDefault(o => Is(o, "PlayLand") && Flag(o, "payable"));
            if (land.ValueKind != JsonValueKind.Undefined) return One(land.GetProperty("i").GetInt32());
            var casts = opts.Where(o => Is(o, "CastSpell") && (Flag(o, "payable") || Flag(o, "affordable")))
                .OrderBy(o => cmdZone.Contains(o.GetProperty("oid").GetInt32()) ? 0 : 1).ToList();
            foreach (var c in casts)
            {
                if (Flag(c, "payable")) { _boldChoice = null; return One(c.GetProperty("i").GetInt32()); }
                var plan = c.GetProperty("plan");
                if (plan.GetArrayLength() == 0) continue;
                var s0 = plan[0];
                var step = opts.FirstOrDefault(o => o.GetProperty("action").GetString() == s0.GetProperty("action").GetString()
                    && o.TryGetProperty("oid", out var oid) && oid.GetInt32() == s0.GetProperty("oid").GetInt32()
                    && o.GetProperty("ability").GetInt32() == s0.GetProperty("ability").GetInt32());
                if (step.ValueKind == JsonValueKind.Undefined) continue;
                _boldChoice = s0.GetProperty("choice").ValueKind == JsonValueKind.String ? s0.GetProperty("choice").GetString() : null;
                return One(step.GetProperty("i").GetInt32());
            }
            var pass = opts.FindIndex(o => Is(o, "Pass"));
            if (pass >= 0) return One(opts[pass].GetProperty("i").GetInt32());
        }
        if (kind == nameof(ManaChoiceRequest) && _boldChoice != null)
        {
            int k = opts.FindIndex(o => o.TryGetProperty("color", out var c) && c.GetString() == _boldChoice);
            if (k >= 0) return One(opts[k].GetProperty("i").GetInt32());
        }
        if (kind == nameof(DeclareAttackersRequest))
            return (Array.Empty<int>(), opts.Where(o => o.GetProperty("players").GetArrayLength() > 0).Select(o => new[] { o.GetProperty("i").GetInt32(), 0 }).ToArray());
        return Prompts.FirstOption(prompt);
    }
    private static string? _boldChoice;

    private static (int[], int[][]) First(JsonElement prompt, JsonElement view) => Prompts.FirstOption(prompt);

    private static readonly string[] LogTags =
    {
        "turn", "step", "stack-put", "stack-leave", "resolve-enter", "bf-to-graveyard", "bf-to-exile", "bf-to-command", "bf-leave", "bf-enter",
        "graveyard-add", "exile-add", "command-add", "graveyard-leave", "exile-leave", "draw-own", "hand-add-own", "draw", "hand-add",
        "attack", "block", "life", "poison", "commander-damage", "left", "lost", "game-over",
    };

    private static void UiLogReached()
    {
        var reached = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (deck, seed) in new[] { ("frodo", 0UL), ("dain", 0UL) })
        {
            using var ui = new Ui(UiOpts());
            // The scripted clicker in one game, the bolder one in the other; the server's log (test side) gives the tags.
            PlayWith(ui, deck, seed, deck == "frodo" ? First : Bold);
            var log = ui.Server.Log!;
            string Name(string d) => log.Facts.TryGetValue(d, out var f) ? f.Name : d;
            foreach (var l in log.Lines)
                if (!reached.ContainsKey(l.Tag)) reached[l.Tag] = $"{deck} seed {seed}: {l.ToText(Name, 0)}";
        }
        foreach (var t in LogTags)
            Console.WriteLine(reached.TryGetValue(t, out var ex) ? $"  reached {t}: {ex}" : $"  not reached {t}");
        foreach (var t in new[] { "turn", "step", "stack-put", "stack-leave", "draw", "draw-own", "life", "attack", "game-over" })
            Assert(reached.ContainsKey(t), $"the scripted games reach '{t}'");
    }

    // ---------------------------------------------------------------- §3 combat panel and graveyard text

    private static void UiCombatAndGraveyard()
    {
        // Frodo, seed 0, the scripted clicker: seats 1-3 attack and block each other (found by the log reach test).
        string[] combat = { "BeginningOfCombat", "DeclareAttackers", "DeclareBlockers", "FirstStrikeDamage", "CombatDamage", "EndOfCombat" };
        string? seen = null;
        using var ui = new Ui(UiOpts());
        var (final, rejected) = PlayWith(ui, "frodo", 0, (prompt, view) =>
        {
            if (seen == null && combat.Contains(view.GetProperty("step").GetString()))
            {
                var bf = view.GetProperty("battlefield").EnumerateArray().ToList();
                var cards = view.GetProperty("cards");
                foreach (var b in bf)
                    foreach (var x in b.GetProperty("blocking").EnumerateArray())
                    {
                        var a = bf.FirstOrDefault(p => p.GetProperty("oid").GetInt32() == x.GetProperty("oid").GetInt32());
                        if (a.ValueKind != JsonValueKind.Object || a.GetProperty("attacking").ValueKind != JsonValueKind.Number) continue;
                        string Name(JsonElement p) => cards.GetProperty(p.GetProperty("def").GetString()!).GetProperty("name").GetString()!;
                        seen = $"{Name(a)} attacks seat {a.GetProperty("attacking").GetInt32() + 1}: blocked by {Name(b)}";
                    }
            }
            return Prompts.FirstOption(prompt);
        });
        Assert(seen != null, "a combat step with an attacker and its blocker reaches the page's view");
        Console.WriteLine("  combat panel data, frodo seed 0: " + seen);
        var v = final.GetProperty("view");
        var facts = v.GetProperty("cards");
        var grave = v.GetProperty("seats").EnumerateArray().SelectMany(s => s.GetProperty("graveyard").EnumerateArray())
            .Select(c => c.GetProperty("def").GetString()!).Distinct().ToList();
        Assert(grave.Count > 0, "the game ends with cards in a graveyard");
        Assert(grave.All(d => facts.TryGetProperty(d, out var f) && f.GetProperty("name").GetString()!.Length > 0), "every graveyard card has its facts on the page");
        var withText = grave.FirstOrDefault(d => facts.GetProperty(d).GetProperty("text").GetString() is string t && t.Length > 0);
        Assert(withText != null, "a graveyard card with rules text");
        Console.WriteLine($"  graveyard card text, frodo seed 0: {facts.GetProperty(withText!).GetProperty("name").GetString()}: {facts.GetProperty(withText!).GetProperty("text").GetString()!.Split('\n')[0]}");
        Assert(rejected == 0 && final.GetProperty("game").GetProperty("end").GetProperty("replayOk").GetBoolean(), "the game replays from its log (P4), 0 rejections");
        var js = File.ReadAllText(Path.Combine(Root, "src", "MtgPlay.Ui", "wwwroot", "app.js"));
        Assert(js.Contains("\": blocked by \"") && js.Contains("\": not blocked\"") && js.Contains("\"Click a card to read it.\"") && js.Contains("showList(deckOf(s.seat)"),
            "app.js: the combat panel's blocked / not blocked lines and the clickable graveyard list");
    }

    // ---------------------------------------------------------------- §4 commander damage dealt

    private static void UiCommanderDamageDealt()
    {
        // Dain, seed 0, the bolder clicker: your commander attacks and deals combat damage (found by trying the decks).
        using var ui = new Ui(UiOpts());
        var (final, _) = PlayWith(ui, "dain", 0, Bold);
        var view = final.GetProperty("view");
        int me = view.GetProperty("you").GetProperty("seat").GetInt32();
        var dealt = view.GetProperty("seats").EnumerateArray().Where(s => s.GetProperty("seat").GetInt32() != me)
            .Select(s => (Seat: s.GetProperty("seat").GetInt32(), Amount: s.GetProperty("commanderDamageTaken").EnumerateArray()
                .Where(d => d.GetProperty("fromSeat").GetInt32() == me).Sum(d => d.GetProperty("amount").GetInt32()))).ToList();
        Assert(dealt.Any(d => d.Amount > 0), "your commander dealt combat damage to an opponent");
        var lines = ui.Server.Log!.Lines.Where(l => l.Tag == "commander-damage" && l.Parts.Any(p => p.Seat is int s && s != me)).Select(l => l.ToText(d => d, me)).ToList();
        Assert(lines.Count > 0, "a commander-damage line for an opponent in the log");
        Console.WriteLine($"  dain seed 0: dealt {string.Join(", ", dealt.Select(d => $"seat {d.Seat + 1}: {d.Amount}"))}; first line: {lines[0]}");
        var js = File.ReadAllText(Path.Combine(Root, "src", "MtgPlay.Ui", "wwwroot", "app.js"));
        Assert(js.Contains("\"Commander damage from you \"") && js.Contains("s.commanderDamageTaken.filter(d => d.fromSeat === v.you.seat)"),
            "app.js: each opponent's panel shows commander damage from you, from that seat's entries whose commander is yours");
    }

    // ---------------------------------------------------------------- §4b search wording

    private static void UiSearchWording()
    {
        Eq(Prompts.SearchHeading(0, 1), "Search your library: take up to 1 card. You may take none.", "min 0 max 1");
        Eq(Prompts.SearchHeading(0, 3), "Search your library: take up to 3 cards. You may take none.", "min 0 max 3");
        Eq(Prompts.SearchHeading(1, 1), "Search your library: take 1 card", "min = max = 1");
        Eq(Prompts.SearchHeading(2, 2), "Search your library: take 2 cards", "min = max = 2");
        Eq(Prompts.SearchHeading(1, 3), "Search your library: take 1 to 3 cards", "min 1 max 3");

        // The state the page reads: heading, mayTakeNone, labels; and the hand label for an ability from your own hand.
        var v = BaseView();
        var hand = v.Self.Hand[0];
        string Write(DecisionRequest r)
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms)) { w.WriteStartObject(); w.WritePropertyName("p"); Prompts.Write(w, r, v, new SortedSet<string>(StringComparer.Ordinal)); w.WriteEndObject(); }
            return Encoding.UTF8.GetString(ms.ToArray());
        }
        var search = new SearchLibraryRequest(7, 0, 3, 0, ImmutableArray.Create(5001, 5002, 5003), ImmutableArray.Create(5001, 5002), 0, 1, "a basic land");
        using (var doc = JsonDocument.Parse(Write(search)))
        {
            var p = doc.RootElement.GetProperty("p");
            Eq(p.GetProperty("heading").GetString(), "Search your library: take up to 1 card. You may take none.", "search heading in state");
            Assert(p.GetProperty("mayTakeNone").GetBoolean(), "mayTakeNone");
            Eq(p.GetProperty("options")[1].GetProperty("label").GetString(), "Card 2", "label with no card names (a request read back from a log; 0.1.11)");
            Eq(p.GetProperty("purpose").GetString(), "a basic land", "purpose kept");
        }
        var act = new AvailableAction(PriorityActionType.ActivateAbility, hand.ObjectId, hand.DefinitionId, 1) { Payable = true, Affordable = true };
        var bf = new AvailableAction(PriorityActionType.ActivateAbility, 999999, "basilisk_collar", 0) { Payable = true, Affordable = true };
        var pr = new PriorityActionRequest(8, 0, TurnStep.Main1, true, ImmutableArray.Create(new AvailableAction(PriorityActionType.Pass, 0, null!, 0), act, bf));
        using (var doc = JsonDocument.Parse(Write(pr)))
        {
            var o = doc.RootElement.GetProperty("p").GetProperty("options");
            Assert(o[1].GetProperty("fromHand").GetBoolean(), "an ability on a card in your hand is fromHand");
            Assert(!o[2].GetProperty("fromHand").GetBoolean(), "an ability on a permanent is not");
        }
        var js = File.ReadAllText(Path.Combine(Root, "src", "MtgPlay.Ui", "wwwroot", "app.js"));
        Assert(js.Contains("\"Use \" + n + \" from your hand\"") && js.Contains("(ability \" + (a.ability + 1)"), "app.js: Use <name> from your hand, keeping (ability n)");
        Assert(js.Contains("\"Take none\"") && js.Contains("\"Take no card from this search?\"") && js.Contains("\"Back\"") && js.Contains("\"Take these (\""),
            "app.js: Take none, its question with Yes / Back, and Take these (n) once a card is picked");
        Assert(js.Contains("ask = p.heading") && !js.Contains("the next engine update names them"), "app.js: heading; the numbered-labels hint is gone (0.1.11 names the cards)");
    }
}
