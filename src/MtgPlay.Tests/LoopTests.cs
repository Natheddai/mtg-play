using System.Text.Json;
using MtgEngine;
using MtgPlay.Ui;

namespace MtgPlay.Tests;

/// <summary>"Repeat" (ruling PLAY-2027-01-01-repeat-loop): preview, propose, early end, refusals, replay, P2.</summary>
public static partial class Program
{
    private static void LoopTests()
    {
        Test("repeat: nothing to repeat says why; 50 rounds of a free ability; board, log and replay match; nothing hidden", LoopFifty);
        Test("repeat: a round that ends early says why; a refused proposal shows the engine's words", LoopEarlyAndRefused);
    }

    private static string Fountain(string id, int n, string effect, string spell = "") => TestCard(id, n, "Artifact", "Does it again.",
        "\"abilities\": [{\"kind\": \"activated\", \"costs\": [{\"cost\": \"mana\", \"amount\": \"{0}\"}], \"effects\": [" + effect + "]}]" + spell);

    private static string Well() => Fountain("test_well", 5, Life);

    private static string Sting() => Fountain("test_sting", 6,
        """{"node": "loseLife", "target": {"controller": "opponent", "of": "player", "mode": "target"}, "amount": 1}""");

    /// <summary>Casts the card, uses its ability once by hand (a target: the first), and stops at an empty stack.</summary>
    private static JsonElement UsedOnce(Ui ui, string def)
    {
        Assert(ui.Post("/api/new", new { deck = "frodo", seed = 0 }).GetProperty("ok").GetBoolean(), "started");
        bool cast = false, used = false;
        for (int n = 0; n < 600; n++)
        {
            var state = Now(ui);
            var prompt = state.GetProperty("view").GetProperty("prompt");
            Assert(prompt.ValueKind == JsonValueKind.Object, "a question for you");
            if (prompt.GetProperty("kind").GetString() != nameof(PriorityActionRequest)) { ClickFirst(ui, prompt); continue; }
            var view = state.GetProperty("view");
            if (used && view.GetProperty("stack").GetArrayLength() == 0) return state;
            var opts = prompt.GetProperty("options").EnumerateArray().ToList();
            JsonElement? Find(string action, string? d) => opts.Where(o => o.GetProperty("action").GetString() == action
                    && (d == null || (o.TryGetProperty("def", out var x) && x.GetString() == d)))
                .Select(o => (JsonElement?)o).FirstOrDefault();
            JsonElement? act = null;
            if (!cast && (act = Find("CastSpell", def)) != null) cast = true;
            else if (cast && !used && (act = Find("ActivateAbility", def)) != null) used = true;
            act ??= Find("PlayLand", null) ?? Find("Pass", null);
            Assert(Answer(ui, prompt, act!.Value.GetProperty("i").GetInt32()), "answered");
        }
        throw new Exception("the ability was never used: " + Now(ui));
    }

    private static bool Answer(Ui ui, JsonElement prompt, int i) =>
        ui.Post("/api/answer", new { requestId = prompt.GetProperty("requestId").GetInt32(), pick = new[] { i } }).GetProperty("ok").GetBoolean();

    private static JsonElement Loops(Ui ui, JsonElement state) => ui.Post("/api/loops", new { requestId = RequestOf(state) });

    private static JsonElement Propose(Ui ui, JsonElement state, int loop, int times) =>
        ui.Post("/api/repeat", new { requestId = RequestOf(state), pick = Array.Empty<int>(), pairs = new[] { new[] { loop, times } } });

    private static int LifeIn(JsonElement state, int seat) =>
        state.GetProperty("view").GetProperty("seats").EnumerateArray().First(s => s.GetProperty("seat").GetInt32() == seat).GetProperty("life").GetInt32();

    private static string LogText(Ui ui) => string.Join("\n", ui.Server.Log!.Lines.Select(l => string.Concat(l.Parts.Select(p =>
        p.Text ?? p.Card ?? (p.Seat is int s ? "P" + s : "")))));

    private static void NothingHidden(Ui ui, string text)
    {
        var game = ui.Server.Game!.Engine;
        for (int seat = 1; seat < 4; seat++)
            foreach (var c in game.ViewFor(seat).Self.Hand)
                Assert(!text.Contains("\"oid\":" + c.ObjectId + ",") && !text.Contains("\"oid\":" + c.ObjectId + "}"), "a hidden card of seat " + seat);
    }

    private static void LoopFifty()
    {
        var o = UiOpts(transform: ResolveBoard(false, Well())) with { ReportDir = Path.Combine(Root, "out", "loop-reports") };
        using var ui = new Ui(o);
        Assert(ui.Post("/api/new", new { deck = "frodo", seed = 0 }).GetProperty("ok").GetBoolean(), "started");
        var first = Now(ui);
        while (first.GetProperty("view").GetProperty("prompt").GetProperty("kind").GetString() != nameof(PriorityActionRequest))
        {
            ClickFirst(ui, first.GetProperty("view").GetProperty("prompt"));
            first = Now(ui);
        }
        var none = Loops(ui, first);
        Eq(none.GetProperty("loops").GetArrayLength(), 0, "nothing yet: " + none);
        Assert(none.GetProperty("whyNone").GetProperty("t").GetString()!.Length > 0, "and why");

        var state = UsedOnce(ui, "test_well");
        var res = Loops(ui, state);
        var loop = res.GetProperty("loops")[0];
        Assert(loop.GetProperty("whyNot").ValueKind == JsonValueKind.Null && loop.GetProperty("steady").GetBoolean(), "can repeat: " + res);
        Assert(loop.GetProperty("steps").GetArrayLength() > 0, "the steps in words");
        var mine = loop.GetProperty("perRound").EnumerateArray().Single(c => c.GetProperty("seat").GetInt32() == 0);
        Eq(mine.GetProperty("life").GetInt32(), 1, "one round gains 1");
        NothingHidden(ui, res.GetRawText());
        int life = LifeIn(state, 0);
        var done = Propose(ui, state, loop.GetProperty("loop").GetInt32(), 50);
        Assert(done.GetProperty("ok").GetBoolean(), "taken: " + done);
        var after = Now(ui);
        Eq(LifeIn(after, 0), life + 50, "the board");
        var said = after.GetProperty("repeated");
        Eq((said.GetProperty("rounds").GetInt32(), said.GetProperty("times").GetInt32()), (50, 50), "how many");
        var log = LogText(ui);
        Assert(log.Contains("P0 proposed to repeat something 50 times.") && log.Contains("The repeating ended: done 50 times."), log);
        NothingHidden(ui, ui.State());

        var report = ui.Post("/api/report", new { });
        string text = File.ReadAllText(Path.Combine(o.ReportDir!, report.GetProperty("file").GetString()!));
        var (again, error) = new UiServer(o with { ReportDir = null }).Replay(text);
        Assert(error == null, "replays: " + error);
        Eq(again!.Replace("\r", ""), text.Replace("\r", ""), "the replay reads the same");
        Assert(ui.Post("/api/concede", new { }).GetProperty("ok").GetBoolean(), "concede");
        var end = Now(ui);
        Assert(end.GetProperty("game").GetProperty("end").GetProperty("replayOk").GetBoolean(), "the log replays");
        Assert(!end.TryGetProperty("repeated", out _), "a later act forgets it");
    }

    private static void LoopEarlyAndRefused()
    {
        using var ui = new Ui(UiOpts(transform: ResolveBoard(false, Sting())));
        var state = UsedOnce(ui, "test_sting");
        var loop = Loops(ui, state).GetProperty("loops")[0];
        int n = loop.GetProperty("loop").GetInt32();
        var target = loop.GetProperty("perRound").EnumerateArray().Single(c => c.GetProperty("life").GetInt32() == -1).GetProperty("seat").GetInt32();
        int life = LifeIn(state, target);

        var bad = Propose(ui, state, 99, 5);
        Assert(!bad.GetProperty("ok").GetBoolean() && bad.GetProperty("rejected").GetString()!.Length > 0, "refused in the engine's words: " + bad);
        state = Now(ui);
        Eq(state.GetProperty("game").GetProperty("lastRejection").GetString(), bad.GetProperty("rejected").GetString(), "shown");
        Eq(LifeIn(state, target), life, "nothing happened");

        var done = Propose(ui, state, n, life + 10);
        Assert(done.GetProperty("ok").GetBoolean(), "taken: " + done);
        var after = Now(ui);
        var said = after.GetProperty("repeated");
        int rounds = said.GetProperty("rounds").GetInt32();
        Assert(rounds < life + 10 && rounds >= life - 1, "ended early: " + rounds + " of " + (life + 10));
        string why = said.GetProperty("reason").GetProperty("t").GetString()!;
        Assert(why.Length > 0, "and says why");
        Assert(LogText(ui).Contains("of " + (life + 10)), "the log says how far it got: " + LogText(ui));
        Console.WriteLine($"        refused: {bad.GetProperty("rejected").GetString()} | ended after {rounds}: {why}");
    }
}
