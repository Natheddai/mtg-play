using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using MtgEngine;
using MtgPlay;

namespace MtgPlay.Tests;

/// <summary>bot-hard (ruling PLAY-2027-01-01-hard-bot).</summary>
public static partial class Program
{
    /// <summary>SHA-256 of the record of the short game in <see cref="HardDeterminism"/>; CI runs it on Windows and
    /// Linux, so one value is the same game on both. A change of bot-hard's or bot-v1's choices changes it.</summary>
    private const string HardGameSha256 = "ad79fb042ebf8e1c64c682cfc111aa8db76ceac29b8ddb800e6fee30d11e60be";

    private static void BotHardTests()
    {
        Test("bot-hard: Sir's turn 18 case: a 2/2 stays home while a 1/3 is untapped and an 8/7 and a 6/5 can hit back", HardStaysHome);
        Test("bot-hard: guesses and choices do not change when the hidden cards change (P2, engine I26)", HardSeesNothingHidden);
        Test("bot-hard: its guess of its own library is the same whatever order the library really has (P2)", HardDoesNotKnowItsOrder);
        Test("bot-hard: the same seed gives the same record on one thread or many, on Windows and Linux, and replays (P3, P4)", HardDeterminism);
    }

    private static string Body(string id, int n, int power, int toughness) =>
        TestCard(id, n, "Creature", "", $"\"power\": {power}, \"toughness\": {toughness}, \"abilities\": []");

    /// <summary>Two seats: 99 cards each, the creatures in turn with a filler land. Seat 0: the big side.</summary>
    private static Runner.Setup HardBoard(string filler)
    {
        var s = Runner.Prepare(DecksDir, Decks.DefaultSeats);
        string[][] cards = { new[] { Body("test_87", 20, 8, 7), Body("test_65", 21, 6, 5), Body("test_13", 22, 1, 3) }, new[] { Body("test_22", 23, 2, 2) } };
        var decks = new List<Deck>();
        for (int i = 0; i < 2; i++)
        {
            var d = s.SeatDecks[i];
            var ids = cards[i].Select(c => JsonDocument.Parse(c).RootElement.GetProperty("id").GetString()!).ToList();
            // One copy of each creature in eight cards: the rest is the filler, which nobody ever plays.
            var library = Enumerable.Range(0, 99).Select(k => k % 8 < ids.Count ? ids[k % 8] : i == 0 ? filler : "mountain").ToList();
            // The filler is a land of no cost and no colour, in two names.
            var pads = i == 0 ? new[] { TestCard("test_pad_a", 24, "Land", "", "\"abilities\": []"), TestCard("test_pad_b", 25, "Land", "", "\"abilities\": []") } : Array.Empty<string>();
            string json = d.CardsJson.TrimEnd()[..^1] + "," + string.Join(",", cards[i].Concat(pads)) + "]";
            decks.Add(new Deck
            {
                Name = d.Name, Sha256 = d.Sha256, CommanderName = d.CommanderName, CommanderId = d.CommanderId, ColorIdentity = d.ColorIdentity,
                Library = library, StandIns = d.StandIns,
                Cards = DslLoader.LoadFromJson("{\"schemaVersion\":" + JsonSerializer.Serialize(d.Dsl) + ",\"cards\":" + json + "}"),
                CardsJson = json, Dsl = d.Dsl,
            });
        }
        return new Runner.Setup { SeatDecks = decks, Decks = s.Decks, Cards = Decks.Merge(decks) };
    }

    /// <summary>Casts its test creatures and passes; never attacks or blocks. Seat 1 casts only its first 2/2.</summary>
    private sealed class Puppet : IAgent, IDeckAware
    {
        private readonly BotHardAgent? _hard;
        private bool _cast;
        /// <summary>Each time the big side had all three creatures and the 2/2 could attack: who attacked, and the guess.</summary>
        public readonly List<(int Attackers, string Guess)> Asked = new();
        private Deck? _deck;
        /// <summary>At the first of those times: all this seat has seen of its own cards (and every zone's size), and
        /// its guess of its own library.</summary>
        public (string Seen, string Library)? Own;

        public Puppet(bool hard) { if (hard) _hard = new BotHardAgent(BotProfile.Default); }
        public string Name => "puppet";
        public string Version => "1";
        public string? Profile => null;
        public void SetDeck(Deck deck) { _deck = deck; _hard?.SetDeck(deck); }
        public DecisionResponse? FollowUp(DecisionRequest request, DecisionResponse rejected, string rejection, int attempt, AgentContext ctx) => null;

        public DecisionResponse Decide(DecisionRequest request, AgentContext ctx)
        {
            switch (request)
            {
                case MulliganRequest r: return new MulliganResponse(r.RequestId, r.PlayerIndex, true);
                case PriorityActionRequest r:
                {
                    var view = ctx.Me.View();
                    var cast = r.Available.FirstOrDefault(a => a.Type == PriorityActionType.CastSpell && a.DefinitionId.StartsWith("test_", StringComparison.Ordinal));
                    if (cast != null && !(_hard != null && _cast))
                    {
                        _cast = true;
                        return new PriorityActionResponse(r.RequestId, r.PlayerIndex, cast.Type, cast.CardObjectId, cast.AbilityIndex);
                    }
                    return new PriorityActionResponse(r.RequestId, r.PlayerIndex, PriorityActionType.Pass, 0, 0);
                }
                case DeclareAttackersRequest r:
                {
                    var view = ctx.Me.View();
                    var big = view.Battlefield.Where(p => p.Controller != r.PlayerIndex).Select(p => p.DefinitionId).ToList();
                    if (_hard != null && r.LegalAttackers.Length > 0 && big.Contains("test_87") && big.Contains("test_65")
                        && view.Battlefield.Any(p => p.DefinitionId == "test_13" && !p.Tapped))
                    {
                        var guess = BotHardGuess.Make(view, d => ctx.Me.CardFacts(d), _deck!, 7);
                        var me = view.Seats[r.PlayerIndex];
                        string Sorted(IEnumerable<string> ids) => string.Join(",", ids.OrderBy(x => x, StringComparer.Ordinal));
                        Own ??= (string.Join(";", view.Seats.Select(x => $"{x.HandSize}/{x.LibrarySize}"))
                            + ";" + Sorted(view.Self.Hand.Select(c => c.DefinitionId))
                            + ";" + Sorted(view.Battlefield.Where(p => p.Owner == r.PlayerIndex).Select(p => p.DefinitionId))
                            + ";" + Sorted(me.Graveyard.Select(c => c.DefinitionId))
                            + ";" + Sorted(view.Exile.Where(c => c.Owner == r.PlayerIndex).Select(c => c.DefinitionId)),
                            string.Join(",", guess.Seats.Single(g => g.Seat == r.PlayerIndex).Library));
                        var answer = (DeclareAttackersResponse)_hard.Decide(r, ctx);
                        Asked.Add((answer.Assignments.Length, string.Join(" ", guess.Seats.Select(g =>
                            $"{g.Seat}:{string.Join(",", g.Hand.IsDefault ? ImmutableArray<string?>.Empty : g.Hand)}|{string.Join(",", g.Library.IsDefault ? ImmutableArray<string?>.Empty : g.Library)}"))));
                        return answer;
                    }
                    return new DeclareAttackersResponse(r.RequestId, r.PlayerIndex, ImmutableArray<AttackAssignment>.Empty);
                }
                case DeclareBlockersRequest r: return new DeclareBlockersResponse(r.RequestId, r.PlayerIndex, ImmutableArray<BlockAssignment>.Empty);
                default: return new RandomAgent().Decide(request, ctx);
            }
        }
    }

    private static Puppet HardPosition(string filler)
    {
        var puppets = new[] { new Puppet(false), new Puppet(true) };
        for (ulong seed = 0; seed < 20 && puppets[1].Asked.Count == 0; seed++)
        {
            puppets = new[] { new Puppet(false), new Puppet(true) };
            var session = new Runner.Session(HardBoard(filler), puppets, seed, new RunOptions { MaxTurnsPerSeat = 5 });
            session.Advance();
            Eq(session.Rejections.Sum(), 0, "rejections");
        }
        Assert(puppets[1].Asked.Count > 0, "the position never came up");
        return puppets[1];
    }

    private static void HardStaysHome()
    {
        var asked = HardPosition("test_pad_a").Asked;
        Assert(asked.All(a => a.Attackers == 0), $"the 2/2 attacked ({asked.Count(a => a.Attackers > 0)} of {asked.Count} times)");
    }

    private static void HardSeesNothingHidden()
    {
        // The big side's unseen cards are lands of one name or the other; all that is public stays the same.
        var one = HardPosition("test_pad_a").Asked;
        var two = HardPosition("test_pad_b").Asked;
        Assert(one.SequenceEqual(two), "the guesses or the choices changed with the hidden cards");
    }

    private static void HardDoesNotKnowItsOrder()
    {
        // Each seed shuffles another way. Where two games have shown this seat the same, its guess must be the same.
        var guesses = new Dictionary<string, string>(StringComparer.Ordinal);
        int pairs = 0;
        for (ulong seed = 0; seed < 60 && pairs < 3; seed++)
        {
            var puppets = new[] { new Puppet(false), new Puppet(true) };
            new Runner.Session(HardBoard("test_pad_a"), puppets, seed, new RunOptions { MaxTurnsPerSeat = 5 }).Advance();
            if (puppets[1].Own is not { } own) continue;
            if (guesses.TryGetValue(own.Seen, out var before)) { Eq(own.Library, before, "the guess of its own library"); pairs++; }
            else guesses[own.Seen] = own.Library;
        }
        Assert(pairs > 0, "no two games showed the same");
    }

    private static void HardDeterminism()
    {
        var setup = Runner.Prepare(DecksDir, Decks.DefaultSeats);
        var agents = new[] { BotHardAgent.AgentName, BotV1Agent.AgentName, BotV1Agent.AgentName, BotV1Agent.AgentName };
        byte[] Play() => Record.FileBytes(Runner.RunAll(setup, new RunOptions { Games = 1, Seed = 2004, Agents = agents, MaxTurnsPerSeat = 7 }));
        var a = Play();
        try
        {
            BotHardAgent.Threads = 1;
            Assert(a.AsSpan().SequenceEqual(Play()), "one thread and many gave different games");
        }
        finally { BotHardAgent.Threads = -1; }
        using var record = JsonDocument.Parse(a);
        Assert(record.RootElement.GetProperty("replayOk").GetBoolean(), "replayOk");
        var seat = record.RootElement.GetProperty("seats").EnumerateArray().First();
        Eq(seat.GetProperty("agent").GetString(), "bot-hard", "agent");
        Eq(seat.GetProperty("agentVersion").GetString(), "1.1.0", "version");
        Eq(seat.GetProperty("tries").GetInt32(), BotHardAgent.Tries, "tries");
        string sha = Convert.ToHexString(SHA256.HashData(a)).ToLowerInvariant();
        Assert(sha == HardGameSha256, $"bot-hard's short game record sha256 {sha}, pinned {HardGameSha256}");
    }
}
