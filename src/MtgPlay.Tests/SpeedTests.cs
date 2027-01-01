using System.Collections.Immutable;
using System.Text.Json;
using MtgEngine;
using MtgPlay.Ui;

namespace MtgPlay.Tests;

/// <summary>Play speed (ruling PLAY-2027-01-01-play-speed): speed is what the page shows, never the game.</summary>
public static partial class Program
{
    private static void SpeedTests()
    {
        Test("speed ui: one seed and one set of answers give the same record watching, not watching and switching mid-game; moves queued show no hidden card", SpeedSameRecord);
        Test("speed: passes and step changes add no move", SpeedPassesAddNothing);
        Test("speed: identical triggers and identical tokens count as one move", SpeedIdenticalCountOnce);
        Test("speed: paying for a commander names the card", SpeedCommanderNamed);
        Test("speed: identical triggers with other targets are two moves with two keys", SpeedOtherTargets);
        Test("speed ui: not watching reads no view for the moves; switching back shows the next ones", SpeedInstantReadsNothing);
    }

    private sealed class Watched
    {
        public string Record = "";
        public readonly SortedSet<string> Kinds = new(StringComparer.Ordinal);
        public int Moves;
    }

    private static Watched PlayWatching(int seed, Func<int, bool> watch)
    {
        var path = Path.Combine(Path.GetTempPath(), $"mtgplay-speed-{Guid.NewGuid():N}.jsonl");
        var seen = new Watched();
        using var ui = new Ui(UiOpts(records: path));
        ui.Post("/api/new", new { deck = "frodo", seed, watch = watch(0) });
        long last = 0;
        for (int n = 0; n < 50000; n++)
        {
            var body = ui.State();
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("moves", out var moves) && doc.RootElement.GetProperty("game").GetProperty("end").ValueKind == JsonValueKind.Null)
            {
                var hidden = new HashSet<int>();
                for (int s = 1; s < 4; s++) foreach (var c in ui.Server.Game!.Engine.ViewFor(s).Self.Hand) hidden.Add(c.ObjectId);
                foreach (var m in moves.EnumerateArray())
                {
                    var seq = m.GetProperty("seq").GetInt64();
                    if (seq <= last) continue;
                    last = seq;
                    seen.Moves++;
                    var kind = m.GetProperty("kind").GetString()!;
                    seen.Kinds.Add(kind);
                    Assert(m.GetProperty("seat").GetInt32() != 0, "a move of the human seat was queued");
                    Assert(m.GetProperty("items").GetArrayLength() > 0, "a move with nothing in it");
                    var ids = new List<int>();
                    CollectOids(m, ids);
                    if (kind is "land" or "attack" or "block")
                        ids.AddRange(m.GetProperty("items").EnumerateArray().SelectMany(i => i.GetProperty("oids").EnumerateArray()).Select(x => x.GetInt32()));
                    Assert(!ids.Any(hidden.Contains), "a queued move holds a card in a computer player's hand: " + m.GetRawText());
                    if (m.TryGetProperty("view", out var view))
                        foreach (var s in view.GetProperty("seats").EnumerateArray())
                            Assert(!s.TryGetProperty("hand", out _), "a queued move shows another seat's hand");
                }
            }
            if (doc.RootElement.GetProperty("game").GetProperty("end").ValueKind != JsonValueKind.Null) break;
            var prompt = doc.RootElement.GetProperty("view").GetProperty("prompt");
            var (pick, pairs) = Prompts.FirstOption(prompt);
            // A land when one is offered, so that the game is not only passes on this seat.
            if (prompt.GetProperty("kind").GetString() == nameof(PriorityActionRequest))
                foreach (var o in prompt.GetProperty("options").EnumerateArray())
                    if (o.TryGetProperty("action", out var a) && a.GetString() == "PlayLand") { pick = new List<int> { o.GetProperty("i").GetInt32() }.ToArray(); break; }
            var res = ui.Post("/api/answer", new { requestId = prompt.GetProperty("requestId").GetInt32(), pick, pairs, watch = watch(n + 1) });
            Assert(res.GetProperty("ok").GetBoolean(), "answer refused: " + res);
        }
        seen.Record = File.ReadAllText(path);
        File.Delete(path);
        return seen;
    }

    private static void SpeedSameRecord()
    {
        foreach (int seed in new[] { 0, 1 })
        {
            var slow = PlayWatching(seed, _ => true);
            var instant = PlayWatching(seed, _ => false);
            var mixed = PlayWatching(seed, n => n / 20 % 2 == 0);
            Assert(instant.Record.Length > 0, "no record written");
            Eq(slow.Record, instant.Record, $"seed {seed}: record watching and not watching");
            Eq(mixed.Record, instant.Record, $"seed {seed}: record switching mid-game");
            Eq(instant.Moves, 0, "not watching queues nothing");
            foreach (var kind in new[] { "land", "spell", "attack", "trigger" })
                Assert(slow.Kinds.Contains(kind), $"seed {seed}: no {kind} move in a whole game, only {string.Join(",", slow.Kinds)}");
            Console.WriteLine($"  seed {seed}: {slow.Moves} moves ({string.Join(",", slow.Kinds)}), records identical");
        }
    }

    private static Board SpeedBoard() => new() { Seat = 0 };

    private static void SpeedPassesAddNothing()
    {
        var b = SpeedBoard();
        b.Add("forest", 1);
        var before = b.View();
        b.Step = TurnStep.End;
        var moves = new Moves();
        Eq(moves.Add(before, before).Count, 0, "nothing changed");
        Eq(moves.Add(before, b.View()).Count, 0, "only the step changed");
        Eq(moves.LastSeq, 0L, "no move numbered");
    }

    private static void SpeedIdenticalCountOnce()
    {
        var b = SpeedBoard();
        for (int i = 0; i < 3; i++)
            b.Stack.Add(new StackItemView(50 + i, StackItemKind.TriggeredAbility, "samurai_enforcers", 1, null, ImmutableArray<Target>.Empty, false, false, "same words"));
        var tokens = Enumerable.Range(0, 3).Select(_ => b.Add("samurai_enforcers", 1, token: true)).ToList();
        var before = b.View();
        b.Stack.Clear();
        for (int i = 0; i < b.Field.Count; i++) b.Field[i] = b.Field[i] with { AttackingPlayer = 0 };
        var moves = new Moves();
        var made = moves.Add(before, b.View());
        Eq(string.Join(",", moves.List.Select(m => m.Kind)), "trigger,attack", "one move for the triggers, one for the attack");
        Eq(moves.List[0].Items.Single().N, 3, "three identical triggers");
        Eq(moves.List[1].Items.Single().N, 3, "three identical tokens");
    }

    private static void SpeedOtherTargets()
    {
        var b = SpeedBoard();
        void Trigger(int sid, int player) => b.Stack.Add(new StackItemView(sid, StackItemKind.TriggeredAbility, "samurai_enforcers", 1, null,
            ImmutableArray.Create(new Target(TargetType.Player, player)), false, false, "same words"));
        Trigger(50, 0); Trigger(51, 2);
        var before = b.View();
        b.Stack.Clear();
        var moves = new Moves();
        moves.Add(before, b.View());
        Eq(moves.List.Count, 2, "two targets, two moves");
        Assert(moves.List[0].Key != moves.List[1].Key, "and the page does not take one for the other");
    }

    private static void SpeedInstantReadsNothing()
    {
        using var ui = new Ui(UiOpts());
        ui.Post("/api/new", new { deck = "dain", seed = 3, watch = false });
        var prompt = JsonDocument.Parse(ui.State()).RootElement.GetProperty("view").GetProperty("prompt");
        ClickFirst(ui, prompt);
        Eq(ui.Server.MoveReads, 0, "no view read for the moves at Instant");
        int moves = 0;
        for (int n = 0; n < 200 && moves == 0; n++)
        {
            var state = JsonDocument.Parse(ui.State()).RootElement;
            if (!state.GetProperty("view").TryGetProperty("prompt", out var p) || p.ValueKind != JsonValueKind.Object) break;
            var (pick, pairs) = Prompts.FirstOption(p);
            ui.Post("/api/answer", new { requestId = p.GetProperty("requestId").GetInt32(), pick, pairs, watch = true });
            moves = JsonDocument.Parse(ui.State()).RootElement.GetProperty("moves").GetArrayLength();
        }
        Assert(moves > 0 && ui.Server.MoveReads > 0, "watching again queues the moves");
    }

    private static void SpeedCommanderNamed()
    {
        using var ui = new Ui(UiOpts());
        for (int seed = 0; seed < 8; seed++)
        {
            ui.Post("/api/new", new { deck = "frodo", seed });
            int commander = -1;
            for (int n = 0; n < 600; n++)
            {
                using var doc = JsonDocument.Parse(ui.State());
                if (doc.RootElement.GetProperty("game").GetProperty("end").ValueKind != JsonValueKind.Null) break;
                var view = doc.RootElement.GetProperty("view");
                var prompt = view.GetProperty("prompt");
                var kind = prompt.GetProperty("kind").GetString();
                if (commander >= 0 && kind is nameof(ManaSourcesRequest) or nameof(ManaPaymentRequest))
                {
                    Assert(prompt.TryGetProperty("def", out var def) && def.GetString()!.Length > 0, "the commander payment does not name the card: " + prompt.GetRawText());
                    return;
                }
                commander = -1;
                var (pick, pairs) = Prompts.FirstOption(prompt);
                if (kind == nameof(PriorityActionRequest))
                {
                    var zone = view.GetProperty("seats")[0].GetProperty("commandZone").EnumerateArray().Select(c => c.GetProperty("oid").GetInt32()).ToHashSet();
                    var options = prompt.GetProperty("options").EnumerateArray().ToList();
                    var chosen = options.FirstOrDefault(o => o.TryGetProperty("oid", out var id) && zone.Contains(id.GetInt32())
                        && o.GetProperty("affordable").GetBoolean());
                    if (chosen.ValueKind == JsonValueKind.Object) commander = chosen.GetProperty("oid").GetInt32();
                    else chosen = options.FirstOrDefault(o => o.TryGetProperty("action", out var a) && a.GetString() == "PlayLand");
                    if (chosen.ValueKind == JsonValueKind.Object) pick = new[] { chosen.GetProperty("i").GetInt32() };
                }
                ui.Post("/api/answer", new { requestId = prompt.GetProperty("requestId").GetInt32(), pick, pairs });
            }
        }
        throw new Exception("no commander was cast with a payment question in eight games");
    }
}
