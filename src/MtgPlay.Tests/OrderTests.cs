using System.Collections.Immutable;
using System.Text.Json;
using MtgEngine;
using MtgPlay.Ui;

namespace MtgPlay.Tests;

public static partial class Program
{
    /// <summary>Plays lands, casts one Imperial Oath, never attacks; answers scry and bottom through the page's server.</summary>
    private sealed class OrderAgent : IAgent
    {
        private readonly Random2Agent _inner = new();
        public Func<ScryRequest, (int[] Bottom, int[] Top)>? OnScry;
        public int Mulligans;                                        // to take before keeping
        public readonly List<string> Drawn = new();                  // every card that reached the hand, in order
        public readonly HashSet<int> Seen = new();
        public string[]? Scried;
        public int DrawnBeforeScry;
        public string[]? Bottomed;
        public string Name => _inner.Name;
        public string Version => _inner.Version;
        public string? Profile => null;

        public DecisionResponse Decide(DecisionRequest r, AgentContext ctx)
        {
            var view = ctx.Me.View();
            foreach (var c in view.Self.Hand)
                if (Seen.Add(c.ObjectId)) Drawn.Add(c.DefinitionId);
            string? error;
            switch (r)
            {
                case MulliganRequest m:
                    if (m.MulligansTaken < Mulligans) { Seen.Clear(); Drawn.Clear(); return new MulliganResponse(r.RequestId, r.PlayerIndex, false); }
                    return new MulliganResponse(r.RequestId, r.PlayerIndex, true);
                case BottomCardsRequest b:
                {
                    // The last two hand cards, the later one clicked first.
                    int n = b.HandCardIds.Length;
                    var picks = Enumerable.Range(0, b.CountToBottom).Select(k => n - 1 - k).ToArray();
                    Bottomed = picks.Select(i => view.Self.Hand.First(c => c.ObjectId == b.HandCardIds[i]).DefinitionId).ToArray();
                    return Prompts.Answer(r, r.RequestId, picks, Array.Empty<int[]>(), out error) ?? throw new Exception(error);
                }
                case ScryRequest sc when OnScry != null && sc.Cards.Length == 3:
                {
                    Scried = sc.CardDefinitions.ToArray();
                    DrawnBeforeScry = Drawn.Count;
                    var (bottom, top) = OnScry(sc);
                    return Prompts.Answer(r, r.RequestId, bottom, top.Select(i => new[] { i }).ToArray(), out error) ?? throw new Exception(error);
                }
                case ScryRequest other:   // a land's scry 1, or the other test: nothing moves
                    return new ScryResponse(r.RequestId, r.PlayerIndex, other.Cards, ImmutableArray<int>.Empty);
                case DeclareAttackersRequest: return new DeclareAttackersResponse(r.RequestId, r.PlayerIndex, ImmutableArray<AttackAssignment>.Empty);
                case DiscardRequest d:   // never the Oath
                    return new DiscardResponse(r.RequestId, r.PlayerIndex, d.HandCardIds
                        .OrderBy(id => view.Self.Hand.Any(c => c.ObjectId == id && c.DefinitionId == "imperial_oath")).Take(d.CountToDiscard).ToImmutableArray());
                case PriorityActionRequest pr:
                {
                    var a = pr.Available.FirstOrDefault(x => x.Type == PriorityActionType.PlayLand)
                        ?? (Scried == null ? pr.Available.FirstOrDefault(x => x.Type == PriorityActionType.CastSpell && (x.Payable || x.Affordable)
                            && view.Self.Hand.Any(c => c.ObjectId == x.CardObjectId && c.DefinitionId == "imperial_oath")) : null)
                        ?? pr.Available.First(x => x.Type == PriorityActionType.Pass);
                    return new PriorityActionResponse(r.RequestId, r.PlayerIndex, a.Type, a.CardObjectId, a.AbilityIndex);
                }
                default: return _inner.Decide(r, ctx);
            }
        }
        public DecisionResponse? FollowUp(DecisionRequest r, DecisionResponse x, string why, int attempt, AgentContext ctx) => null;
    }

    private static Runner.Setup OrderSetup()
    {
        var setup = Runner.Prepare(DecksDir, Decks.DefaultSeats);
        var samurai = setup.SeatDecks.First(d => d.Library.Contains("imperial_oath"));
        // Twelve Plains, one Oath and twenty-four cards that are all different, so a draw names its card.
        var others = samurai.Library.Where(c => c != "plains" && c != "imperial_oath").Distinct().Take(24);
        Deck With(IReadOnlyList<string> library) => new()
        {
            Name = samurai.Name, Sha256 = samurai.Sha256, CommanderName = samurai.CommanderName, CommanderId = samurai.CommanderId,
            ColorIdentity = samurai.ColorIdentity, Library = library, StandIns = samurai.StandIns, Cards = samurai.Cards,
            CardsJson = samurai.CardsJson, Dsl = samurai.Dsl,
        };
        var mine = With(Enumerable.Repeat("plains", 12).Append("imperial_oath").Concat(others).ToList());
        var theirs = With(Enumerable.Repeat("plains", 99).ToList());
        return new Runner.Setup { SeatDecks = new[] { mine, theirs }, Decks = setup.Decks, Cards = setup.Cards };
    }

    /// <summary>The first game seed whose scry 3 shows three different cards that aren't Plains, played on to the last card.</summary>
    private static OrderAgent OrderScryGame(Runner.Setup setup, Func<ScryRequest, (int[], int[])> answer)
    {
        for (ulong seed = 0; seed < 400; seed++)
        {
            bool usable = false;
            var me = new OrderAgent();
            me.OnScry = sc =>
            {
                usable = sc.Cards.Length == 3 && sc.CardDefinitions.Distinct().Count() == 3 && !sc.CardDefinitions.Contains("plains");
                return answer(sc);
            };
            var s = new Runner.Session(setup, new IAgent[] { me, new OrderAgent() }, seed, new RunOptions());
            s.Advance();
            if (usable && me.Drawn.Count >= me.DrawnBeforeScry + 3) return me;
        }
        throw new Exception("no seed in 0-399 scried three different cards");
    }

    private static void OrderScryTop()
    {
        var me = OrderScryGame(OrderSetup(), _ => (Array.Empty<int>(), new[] { 2, 0, 1 }));
        var want = new[] { me.Scried![2], me.Scried[0], me.Scried[1] };
        var got = me.Drawn.Skip(me.DrawnBeforeScry).Take(3).ToArray();
        Assert(got.SequenceEqual(want), $"top: drew {string.Join(", ", got)}, wanted {string.Join(", ", want)}");
    }

    private static void OrderScryBottom()
    {
        var me = OrderScryGame(OrderSetup(), _ => (new[] { 1, 2, 0 }, Array.Empty<int>()));
        var want = new[] { me.Scried![1], me.Scried[2], me.Scried[0] };
        // The last three cards of the library that were drawn: the game goes on until it is empty.
        var got = me.Drawn.TakeLast(3).ToArray();
        Assert(got.SequenceEqual(want), $"bottom: drew {string.Join(", ", got)}, wanted {string.Join(", ", want)}");
    }

    private static void OrderScryRefused()
    {
        var sc = new ScryRequest(1, 0, 1, 3, ImmutableArray.Create(901, 902, 903), "Scry 3");
        foreach (var (bottom, top) in new[] { (new[] { 1 }, new[] { 0 }), (new[] { 1 }, new[] { 1, 0, 2 }), (new[] { 1 }, new[] { 0, 0 }) })
            Assert(Prompts.Answer(sc, 1, bottom, top.Select(i => new[] { i }).ToArray(), out var e) == null && e != null, "a pile that drops or repeats a card");
    }

    private static void OrderBottomCards()
    {
        var setup = OrderSetup();
        for (ulong seed = 0; seed < 50; seed++)
        {
            var me = new OrderAgent { Mulligans = 2 };
            var s = new Runner.Session(setup, new IAgent[] { me, new OrderAgent() }, seed, new RunOptions());
            s.Advance();
            if (me.Bottomed == null || me.Bottomed.Contains("plains") || me.Bottomed.Length != 2) continue;
            // The one clicked last is the very bottom: the last card drawn.
            var got = me.Drawn.TakeLast(2).ToArray();
            Assert(got.SequenceEqual(me.Bottomed), $"drew {string.Join(", ", got)}, bottomed {string.Join(", ", me.Bottomed)}");
            return;
        }
        throw new Exception("no seed in 0-49 put two different cards on the bottom");
    }

    private static void OrderTests()
    {
        Test("ui 0.8.0 a search answered with no card writes its line in the game log (O-21)", UiEmptySearch);
        Test("ui 0.8.0 a reordered scry 3 is drawn in that order", OrderScryTop);
        Test("ui 0.8.0 a scry 3 to the bottom goes there in that order", OrderScryBottom);
        Test("ui 0.8.0 a scry answer that drops or repeats a card is refused", OrderScryRefused);
        Test("ui 0.8.0 the last card clicked for the bottom is the very bottom", OrderBottomCards);
    }

    /// <summary>Rampant Growth answered with no card (701.23b). With no eligible card at all the engine asks nothing, and
    /// Play cannot tell that the search happened (an engine ask).</summary>
    private static void UiEmptySearch()
    {
        Runner.Setup FewBasics(Runner.Setup setup)
        {
            var seats = Runner.Prepare(DecksDir, UiServer.SeatsFor("vrondiss")).SeatDecks.ToArray();
            var v = seats[0];
            seats[0] = new Deck
            {
                Name = v.Name, Sha256 = v.Sha256, CommanderName = v.CommanderName, CommanderId = v.CommanderId,
                ColorIdentity = v.ColorIdentity, StandIns = v.StandIns, Cards = v.Cards, CardsJson = v.CardsJson, Dsl = v.Dsl,
                Library = Enumerable.Repeat("rampant_growth", 40).Concat(Enumerable.Repeat("command_tower", 40)).Concat(Enumerable.Repeat("mountain", 19)).ToList(),
            };
            return new Runner.Setup { SeatDecks = seats, Decks = setup.Decks, Cards = setup.Cards };
        }
        using var ui = new Ui(UiOpts(transform: FewBasics));
        ui.Post("/api/new", new { deck = "vrondiss", seed = 1 });
        bool asked = false;
        for (int n = 0; n < 400; n++)
        {
            using var doc = JsonDocument.Parse(ui.State());
            if (doc.RootElement.GetProperty("game").GetProperty("end").ValueKind != JsonValueKind.Null) break;
            var p = doc.RootElement.GetProperty("view").GetProperty("prompt");
            string kind = p.GetProperty("kind").GetString()!;
            if (kind == nameof(SearchLibraryRequest))
            {
                asked = true;
                Assert(ui.Post("/api/answer", new { requestId = p.GetProperty("requestId").GetInt32(), pick = Array.Empty<int>() }).GetProperty("ok").GetBoolean(), "empty answer accepted");
                break;
            }
            if (kind == nameof(PriorityActionRequest))
            {
                var options = p.GetProperty("options").EnumerateArray().ToList();
                var act = options.FirstOrDefault(o => o.GetProperty("action").GetString() == "PlayLand");
                if (act.ValueKind == JsonValueKind.Undefined) act = options.FirstOrDefault(o => o.GetProperty("action").GetString() == "CastSpell"
                    && (o.GetProperty("payable").GetBoolean() || o.GetProperty("affordable").GetBoolean()));
                if (act.ValueKind != JsonValueKind.Undefined)
                {
                    ui.Post("/api/answer", new { requestId = p.GetProperty("requestId").GetInt32(), pick = new[] { act.GetProperty("i").GetInt32() } });
                    continue;
                }
            }
            ClickFirst(ui, p);
        }
        Assert(asked, "the engine never asked for a search");
        var lines = ui.Server.Log!.Lines.Where(l => l.Tag == "search").ToList();
        Eq(lines.Count, 1, "lines saying the search found nothing");
    }
}
