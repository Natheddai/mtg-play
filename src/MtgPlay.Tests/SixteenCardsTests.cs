using System.Collections.Immutable;
using MtgEngine;

namespace MtgPlay.Tests;

/// <summary>Play 0.8.0: the requests and answers of PlayerApi 1.26.0-1.31.0 (engine 0.3.76+). One test each, on constructed requests.</summary>
public static partial class Program
{
    private static void SixteenCardsTests()
    {
        Test("0.8.0 goad: every agent attacks with a creature that must, also when another attack would cost mana", Goaded);
        Test("0.8.0 goad together: every agent sends at least as many as asked", GoadedTogether);
        Test("0.8.0 planeswalkers: agents answer legally and the bot blocks an attack on one", PlaneswalkerAttacks);
        Test("0.8.0 planeswalkers: no more attack one than it allows", PlaneswalkerRoom);
        Test("0.8.0 choose what a player keeps: the best for itself, the weakest for an opponent, and none is a choice", KeepOrChoose);
        Test("0.8.0 look face down: exactly the number asked is taken", FaceDownLook);
    }

    private static DecisionResponse[] EveryAgent(Board b, DecisionRequest r, ulong seed) => new DecisionResponse[]
    {
        P6Random(r, seed),
        new Random2Agent().Decide(r, new AgentContext(0, new SplitMix64(seed), null!)),
        Ask<DecisionResponse>(NewBot(), b, r, r is DeclareAttackersRequest ? new StubPreview(b) : null),
    };

    private static DeclareAttackersRequest Goad(Board b, out int goaded, out int free)
    {
        var mine = b.Add("devoted_retainer", 0);
        var other = b.Add("devoted_retainer", 0);
        goaded = mine.ObjectId;
        free = other.ObjectId;
        var one = ImmutableArray.Create(ManaCost.Parse("{2}"), ManaCost.Parse("{0}"));
        return new DeclareAttackersRequest(1, 0, ImmutableArray.Create(
            new AttackerOption(goaded, "devoted_retainer", ImmutableArray.Create(1, 2)) { MustAttack = ImmutableArray.Create(2) },
            new AttackerOption(free, "devoted_retainer", ImmutableArray.Create(1, 2)) { AttackCosts = one }))
        { Suggested = ImmutableArray.Create(new AttackAssignment(goaded, 2)) };
    }

    private static void Goaded()
    {
        var b = new Board();
        var r = Goad(b, out int goaded, out _);
        // The random agents price an attack through their seat, which this test has not got: they see no costs.
        var uncosted = r with { LegalAttackers = r.LegalAttackers.Select(o => o with { AttackCosts = null }).ToImmutableArray() };
        static bool Obeyed(DecisionResponse a, int id) =>
            ((DeclareAttackersResponse)a).Assignments.Count(x => x.AttackerId == id && x.DefenderPlayerIndex == 2) == 1;
        for (ulong seed = 0; seed < 30; seed++)
        {
            Assert(Obeyed(P6Random(uncosted, seed), goaded), "random-1: the goaded creature attacks the player it must");
            Assert(Obeyed(new Random2Agent().Decide(uncosted, new AgentContext(0, new SplitMix64(seed), null!)), goaded), "random-2");
        }
        var bot = Ask<DeclareAttackersResponse>(NewBot(), b, r, new StubPreview(b));
        Assert(Obeyed(bot, goaded), "bot: with a cost on the other attack");
    }

    private static void GoadedTogether()
    {
        var b = new Board();
        var x = b.Add("devoted_retainer", 0).ObjectId;
        var y = b.Add("devoted_retainer", 0).ObjectId;
        var r = new DeclareAttackersRequest(1, 0, ImmutableArray.Create(
            new AttackerOption(x, "devoted_retainer", ImmutableArray.Create(1)),
            new AttackerOption(y, "devoted_retainer", ImmutableArray.Create(1))))
        {
            MustAttackTogether = new AttackersNeeded(1, ImmutableArray.Create(x, y)),
            Suggested = ImmutableArray.Create(new AttackAssignment(x, 1)),
        };
        for (ulong seed = 0; seed < 30; seed++)
            foreach (var a in EveryAgent(b, r, seed))
                Assert(((DeclareAttackersResponse)a).Assignments.Any(k => k.AttackerId == x || k.AttackerId == y), "at least one");
    }

    private static void PlaneswalkerAttacks()
    {
        var b = new Board();
        var mine = b.Add("devoted_retainer", 0).ObjectId;
        var walker = b.Add("devoted_retainer", 1).ObjectId;   // stands for the planeswalker: the request names it
        var r = new DeclareAttackersRequest(1, 0, ImmutableArray.Create(
            new AttackerOption(mine, "devoted_retainer", ImmutableArray.Create(1, 2))
            { Planeswalkers = ImmutableArray.Create(new AttackablePlaneswalker(walker, 1, null!)) }));
        bool atWalker = false;
        for (ulong seed = 0; seed < 40; seed++)
            foreach (var a in EveryAgent(b, r, seed))
                foreach (var k in ((DeclareAttackersResponse)a).Assignments)
                {
                    Assert(k.PlaneswalkerId is null || (k.PlaneswalkerId == walker && k.DefenderPlayerIndex == 1), "its controller");
                    atWalker |= k.PlaneswalkerId == walker;
                }
        Assert(atWalker, "some agent attacks the planeswalker");

        var d = new Board();
        var blocker = d.Add("devoted_retainer", 0).ObjectId;
        var attacker = d.Add("devoted_retainer", 1, power: 2, toughness: 2, attacking: 0).ObjectId;
        d.Active = 1;
        d.Step = TurnStep.DeclareBlockers;
        d.Life[0] = 1;   // it must block
        var block = new DeclareBlockersRequest(2, 0, ImmutableArray.Create(new AttackerInfo(attacker, "a", 0)),
            ImmutableArray.Create(new BlockerOption(blocker, "devoted_retainer", ImmutableArray.Create(attacker))));
        Assert(Ask<DeclareBlockersResponse>(NewBot(), d, block, new StubPreview(d)).Assignments.Single().BlockerId == blocker, "bot blocks");
    }

    private static void PlaneswalkerRoom()
    {
        var b = new Board();
        var x = b.Add("devoted_retainer", 0).ObjectId;
        var y = b.Add("devoted_retainer", 0).ObjectId;
        var walkers = ImmutableArray.Create(new AttackablePlaneswalker(900, 1, null!) { MaxAttackers = 1 });
        var r = new DeclareAttackersRequest(1, 0, ImmutableArray.Create(
            new AttackerOption(x, "devoted_retainer", ImmutableArray.Create(1)) { Planeswalkers = walkers },
            new AttackerOption(y, "devoted_retainer", ImmutableArray.Create(1)) { Planeswalkers = walkers }));
        for (ulong seed = 0; seed < 40; seed++)
            foreach (var a in EveryAgent(b, r, seed))
                Assert(((DeclareAttackersResponse)a).Assignments.Count(k => k.PlaneswalkerId == 900) <= 1, "one at most");
    }

    private static void KeepOrChoose()
    {
        var b = new Board();
        var small = b.Add("devoted_retainer", 0, power: 1, toughness: 1, token: true).ObjectId;
        var big = b.Add("devoted_retainer", 0, power: 6, toughness: 6, token: true).ObjectId;
        var theirSmall = b.Add("devoted_retainer", 1, power: 1, toughness: 1, token: true).ObjectId;
        var theirBig = b.Add("devoted_retainer", 1, power: 6, toughness: 6, token: true).ObjectId;
        var own = new ChooseObjectsRequest(1, 0, 5, 1, ImmutableArray.Create(small, big), "keep") { ForPlayer = 0 };
        var theirs = new ChooseObjectsRequest(2, 0, 5, 1, ImmutableArray.Create(theirBig, theirSmall), "keep") { ForPlayer = 1 };
        Eq(Ask<ChooseObjectsResponse>(NewBot(), b, own).Chosen.Single(), big, "keeps its best");
        Eq(Ask<ChooseObjectsResponse>(NewBot(), b, theirs).Chosen.Single(), theirSmall, "leaves an opponent the weakest");
        var may = new ChooseObjectsRequest(3, 0, 5, 1, ImmutableArray.Create(small, theirBig), "may") { Min = 0 };
        Assert(Ask<ChooseObjectsResponse>(NewBot(), b, may).Chosen.SequenceEqual(new[] { theirBig }), "takes theirs, not its own");
        bool none = false, one = false;
        for (ulong seed = 0; seed < 30; seed++)
        {
            int n = ((ChooseObjectsResponse)P6Random(may, seed)).Chosen.Length;
            Assert(n is 0 or 1, "within the bounds");
            none |= n == 0;
            one |= n == 1;
            Eq(((ChooseObjectsResponse)P6Random(own, seed)).Chosen.Length, 1, "exactly one");
        }
        Assert(none && one, "both happen");
    }

    private static void FaceDownLook()
    {
        var r = new LibraryLookRequest(1, 0, 5, 2, ImmutableArray.Create(901, 902), ImmutableArray.Create(901, 902), 1, false, "Look")
        { CardDefinitions = ImmutableArray.Create("plains", "plains"), Least = 1, FaceDown = true };
        for (ulong seed = 0; seed < 20; seed++)
            foreach (var a in EveryAgent(new Board(), r, seed))
                Eq(((LibraryLookResponse)a).Take.Length, 1, "one card");
    }
}
