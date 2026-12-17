using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text.Json;
using MtgEngine;
using MtgPlay;

namespace MtgPlay.Tests;

/// <summary>
/// bot v1 step 2a (ruling PLAY-2026-12-17-bot-v1-step2a; docs/BOT_V1.md §9 tests 1-9 and 16-23, the review ruling's
/// role-coverage check, mulligan-after-bottoming test and profile hash pin). Decision tests hand-build a PlayerView and
/// a request and call the pure core with the pinned decks' real card facts; the in-game checks watch bot v1 in every
/// seat over seeded games (combat stand-in) and replay each from its log (P4). Tests 10-15 wait for step 2b.
/// </summary>
public static partial class Program
{
    /// <summary>SHA-256 of profiles/default.json as committed for default@1.0.0 (test 22).</summary>
    public const string DefaultProfileSha256 = "b8524af89765c63cb15fe5e45ec79866083cd5f17b55f41e55c55064a8d2b24c";
    private const int BotGamesPerSeat = 6;

    private static void BotV1Tests()
    {
        Test("bot-v1 §9.1 mulligan: 7 lands sent back, 4 lands and 3 spells kept, at 5 cards anything kept", BotMulligan);
        Test("bot-v1 review (d): mulligan counts are taken on the hand as kept, after its own bottoming (CR 103.5, 103.5c)", BotMulliganAfterBottom);
        Test("bot-v1 §9.2 bottom: 5 lands and 2 spells, two to bottom: two lands go", BotBottom);
        Test("bot-v1 §9.3 land first: main 1 with a land and an affordable spell plays the land", BotLandFirst);
        Test("bot-v1 §9.4 tapped land when idle: The Hunter Maze over a Forest when no card needs the mana; the Forest when one does", BotTappedLand);
        Test("bot-v1 §9.5 ramp first: own turn 2, Sol Ring over Devoted Retainer; after rampTurns, the bigger spell", BotRampFirst);
        Test("bot-v1 §9.6 biggest spell: Samurai Enforcers (6) over Kitsune Blademaster (3)", BotBiggestSpell);
        Test("bot-v1 §9.7 commander: Dáin from the command zone over Twinscroll Shaman; yes to the command zone", BotCommander);
        Test("bot-v1 §9.8 equip: Boots to Frodo in main 1, the chosen creature is the target; without Frodo, the flier", BotEquip);
        Test("bot-v1 §9.9 Frodo's trigger: yes, and the Equipment not yet on Frodo with the highest mana value", BotFrodoTrigger);
        Test("bot-v1 §9.16 removal: the opposing commander over an equal-power creature, never a ward permanent", BotRemoval);
        Test("bot-v1 §9.17 Easy Pickings: the Adventure when it kills creatures worth >= 3, else Glóin", BotEasyPickings);
        Test("bot-v1 §9.18 Vrondiss: yes to the Dragon Spirit; an unknown \"you may\" gets the default", BotVrondiss);
        Test("bot-v1 §9.19 search: Cultivate with a red spell in hand puts a Mountain onto the battlefield", BotSearch);
        Test("bot-v1 §9.20 discard: with 9 cards including 6 lands, a land goes", BotDiscard);
        Test("bot-v1 stand-in: attacks with all but its commander at the opponent with most power, never blocks", BotStandIn);
        Test("bot-v1 equip loop guard: an Equipment whose chosen creature is not offered is equipped once that turn (game seed 10)", BotEquipOnce);
        Test("bot-v1 follow-up: a refused target tries the others (no-ward first), then cancels; not cancelable: none", BotFollowUp);
        Test("bot-v1 in-game: every scenario rule holds in seeded games, every game replays, 0 rejections (§9.1-9.9, 9.16-9.20, P4, P5)", BotInGameRules);
        Test("bot-v1 §9.23 every request kind that occurs is answered, rejections 0 (P5)", BotEveryKind);
        Test("bot-v1 review (a): role coverage over the games: every offered ability has a role or is an equip; 0 target requests for default-role cards", BotCoverage);
        Test("bot-v1 §9.21 determinism: the same seeds give byte-identical records; bot v1 never reads its stream", BotDeterminism);
        Test("bot-v1 §9.22 profile pinned: hash, every role key names a pinned-deck card, the \"you may\" rows match the engine's sentences", BotProfilePinned);
        Test("bot-v1 game summaries: from the log, stand-in labelled, byte-stable", BotGameSummaries);
        foreach (var n in new[] { 10, 11, 12, 13, 14, 15 }) Console.WriteLine($"PENDING bot-v1 §9.{n} (combat, step 2b: needs the engine's combat preview)");
    }

    // ---------------------------------------------------------------- hand-built views over the real card facts

    private static Func<string, CardFactsView?>? _botFacts;
    private static readonly object BotGate = new();

    private static Func<string, CardFactsView?> BotFacts()
    {
        lock (BotGate)
        {
            if (_botFacts != null) return _botFacts;
            var setup = Runner.Prepare(DecksDir, Decks.DefaultSeats);
            var s = new Runner.Session(setup, Enumerable.Range(0, 4).Select(_ => (IAgent)new RandomAgent()).ToArray(), 0, new RunOptions());
            // A seat's facts cover the cards it can know of (its own deck, the commanders): ask each seat in turn.
            var seats = Enumerable.Range(0, 4).Select(s.SeatHandle).ToArray();
            return _botFacts = d => seats.Select(x => x.CardFacts(d)).FirstOrDefault(f => f != null);
        }
    }

    private sealed class Board
    {
        public int Seat;
        public int Active;
        public TurnStep Step = TurnStep.Main1;
        public int Turn = 5;
        public List<CardView> Hand = new();
        public List<PermanentView> Field = new();
        public int[] Life = { 40, 40, 40, 40 };
        public List<CardView>[] Command = { new(), new(), new(), new() };
        public List<StackItemView> Stack = new();
        private int _next = 100;

        public int AddHand(string def) { var id = _next++; Hand.Add(new CardView(id, def)); return id; }

        public PermanentView Add(string def, int controller, int? power = null, int? toughness = null, bool commander = false,
            ManaCost? ward = null, bool tapped = false, int? attachedTo = null)
        {
            var f = BotFacts()(def) ?? throw new Exception($"no facts for {def}");
            var p = new PermanentView(_next++, def, controller, controller, tapped, false, 0, false, 0, attachedTo, null,
                ImmutableArray<int>.Empty, f.Types, f.Subtypes, f.Colors, power ?? f.Power, toughness ?? f.Toughness,
                f.Keywords.IsDefault ? ImmutableArray<string>.Empty : f.Keywords, ward!, commander ? controller + 1 : null, null,
                ImmutableArray<int>.Empty, null!, false);
            Field.Add(p);
            if (attachedTo is int host)
            {
                int i = Field.FindIndex(x => x.ObjectId == host);
                Field[i] = Field[i] with { AttachedHere = Field[i].AttachedHere.Add(p.ObjectId) };
            }
            return p;
        }

        public int AddCommand(string def, int seat) { var id = _next++; Command[seat].Add(new CardView(id, def)); return id; }

        public PlayerView View() => new(Seat, Turn, Active, Step, Seat,
            new GameStatusView(Turn, Active, Step, false, false, null, null!),
            new SelfView(Hand.ToImmutableArray(), new ManaPool(0, 0, 0, 0, 0, 0, ImmutableArray<ManaPile>.Empty), 60, 0, true),
            Enumerable.Range(0, 4).Select(i => new SeatView(i, $"p{i}", Life[i], 7, 60, false, false, 0, ImmutableArray<CardView>.Empty,
                Command[i].ToImmutableArray(), ImmutableArray<CommanderDamageView>.Empty, ImmutableArray<CommanderCastView>.Empty)).ToImmutableArray(),
            Field.ToImmutableArray(), Stack.ToImmutableArray(), ImmutableArray<CardView>.Empty);
    }

    private static AvailableAction Act(PriorityActionType t, int oid, string def, int idx = 0, bool affordable = true) =>
        new(t, oid, def, idx) { Payable = affordable, Affordable = affordable, ManaPlan = ImmutableArray<ManaStep>.Empty, Sentence = def };

    private static PriorityActionRequest Prio(Board b, params AvailableAction[] acts) =>
        new(1, b.Seat, b.Step, true, acts.Prepend(Act(PriorityActionType.Pass, 0, "")).ToImmutableArray());

    private static BotV1Core NewBot() => new(BotProfile.Default, NoCombatPreview.Instance);

    private static T Ask<T>(BotV1Core bot, Board b, DecisionRequest r) where T : DecisionResponse
    {
        var a = bot.Decide(r, b.Seat, b.View(), BotFacts());
        return a as T ?? throw new Exception($"expected {typeof(T).Name}, got {a.GetType().Name}");
    }

    private static TargetOption Opt(PermanentView p) => new(TargetType.Permanent, p.ObjectId, p.DefinitionId, p.WardCost);

    // ---------------------------------------------------------------- §9 decision tests

    private static void BotMulligan()
    {
        var b = new Board();
        var sevenPlains = Enumerable.Range(0, 7).Select(_ => b.AddHand("plains")).ToImmutableArray();
        Assert(!Ask<MulliganResponse>(NewBot(), b, new MulliganRequest(1, 0, sevenPlains, 0)).Keep, "7 Plains kept");
        var b2 = new Board();
        var ok = new[] { "plains", "plains", "plains", "plains", "swiftfoot_boots", "vulshok_morningstar", "open_the_armory" }
            .Select(b2.AddHand).ToImmutableArray();
        Assert(Ask<MulliganResponse>(NewBot(), b2, new MulliganRequest(1, 0, ok, 0)).Keep, "4 lands + 3 spells sent back");
        // At 5 cards kept (three mulligans: two to the bottom), even 7 Plains is kept.
        Assert(Ask<MulliganResponse>(NewBot(), b, new MulliganRequest(1, 0, sevenPlains, 3)).Keep, "5 kept cards sent back");
    }

    private static void BotMulliganAfterBottom()
    {
        // The rule reads the hand as kept: at mulligansTaken m the bot bottoms max(0, m - 1) cards first (the first
        // mulligan is free, CR 103.5c). 7 Plains at m=2: one land goes, 6 lands at 6 cards is over keep6MaxLands 5:
        // mulligan. At m=3: two go, 5 cards kept is at alwaysKeepAtOrBelow: keep (a count before bottoming, 7 lands and
        // no spell, would send it back). 6 Plains and Boots at m=2: a land goes, 5 lands and Boots at 6 cards: keep.
        var b = new Board();
        var sevenPlains = Enumerable.Range(0, 7).Select(_ => b.AddHand("plains")).ToImmutableArray();
        Assert(!Ask<MulliganResponse>(NewBot(), b, new MulliganRequest(1, 0, sevenPlains, 2)).Keep, "7 lands at mulligansTaken 2 kept");
        Assert(Ask<MulliganResponse>(NewBot(), b, new MulliganRequest(1, 0, sevenPlains, 3)).Keep, "7 lands at mulligansTaken 3 sent back: counted before bottoming");
        var b2 = new Board();
        var hand = new[] { "plains", "plains", "plains", "plains", "plains", "plains", "swiftfoot_boots" }.Select(b2.AddHand).ToImmutableArray();
        Assert(Ask<MulliganResponse>(NewBot(), b2, new MulliganRequest(1, 0, hand, 2)).Keep, "6 lands and Boots at mulligansTaken 2 sent back");
        var bot = NewBot();
        Ask<MulliganResponse>(bot, b2, new MulliganRequest(1, 0, hand, 2));
        var gone = bot.BottomOrder(hand, 1);
        Assert(gone.Count == 1 && b2.Hand.First(c => c.ObjectId == gone[0]).DefinitionId == "plains", "the card bottomed before counting is not a land");
    }

    private static void BotBottom()
    {
        var b = new Board();
        var hand = new[] { "plains", "plains", "plains", "plains", "plains", "swiftfoot_boots", "open_the_armory" }.Select(b.AddHand).ToImmutableArray();
        var r = Ask<BottomCardsResponse>(NewBot(), b, new BottomCardsRequest(1, 0, 2, hand));
        Assert(r.CardObjectIdsToBottom.Length == 2 && r.CardObjectIdsToBottom.All(id => b.Hand.First(c => c.ObjectId == id).DefinitionId == "plains"),
            $"bottomed {string.Join(",", r.CardObjectIdsToBottom.Select(id => b.Hand.First(c => c.ObjectId == id).DefinitionId))}");
        var b2 = new Board();
        var spells = new[] { "plains", "plains", "plains", "swiftfoot_boots", "open_the_armory", "darksteel_plate", "vulshok_morningstar" }.Select(b2.AddHand).ToImmutableArray();
        var r2 = Ask<BottomCardsResponse>(NewBot(), b2, new BottomCardsRequest(1, 0, 1, spells));
        Assert(b2.Hand.First(c => c.ObjectId == r2.CardObjectIdsToBottom[0]).DefinitionId == "darksteel_plate", "3 lands: the highest mana value spell goes");
    }

    private static void BotLandFirst()
    {
        var b = new Board { Seat = 1, Active = 1 };
        var plains = b.AddHand("plains");
        var boots = b.AddHand("swiftfoot_boots");
        var r = Ask<PriorityActionResponse>(NewBot(), b, Prio(b, Act(PriorityActionType.PlayLand, plains, "plains"), Act(PriorityActionType.CastSpell, boots, "swiftfoot_boots")));
        Assert(r.Action == PriorityActionType.PlayLand && r.CardObjectId == plains, $"{r.Action} {r.CardObjectId}");
        b.Step = TurnStep.BeginningOfCombat;
        var r2 = Ask<PriorityActionResponse>(NewBot(), b, Prio(b, Act(PriorityActionType.CastSpell, boots, "swiftfoot_boots")));
        Assert(r2.Action == PriorityActionType.Pass, "cast outside a main phase");
        b.Active = 0; b.Step = TurnStep.Main1;
        var r3 = Ask<PriorityActionResponse>(NewBot(), b, Prio(b, Act(PriorityActionType.CastSpell, boots, "swiftfoot_boots")));
        Assert(r3.Action == PriorityActionType.Pass, "acted on another seat's turn");
    }

    private static void BotTappedLand()
    {
        var b = new Board { Seat = 3, Active = 3 };
        var maze = b.AddHand("the_hunter_maze");
        var forest = b.AddHand("forest");
        b.Add("forest", 3);
        var acts = new[] { Act(PriorityActionType.PlayLand, maze, "the_hunter_maze"), Act(PriorityActionType.PlayLand, forest, "forest") };
        var r = Ask<PriorityActionResponse>(NewBot(), b, Prio(b, acts));
        Assert(r.CardObjectId == maze, "the Forest when nothing needs the mana");
        // Swiftfoot Boots (2) needs one more mana than the one untapped Forest: play the untapped Forest.
        var boots = b.AddHand("swiftfoot_boots");
        var r2 = Ask<PriorityActionResponse>(NewBot(), b, Prio(b, acts.Append(Act(PriorityActionType.CastSpell, boots, "swiftfoot_boots", affordable: false)).ToArray()));
        Assert(r2.CardObjectId == forest, "The Hunter Maze while Boots wants the mana this turn");
    }

    private static void BotRampFirst()
    {
        var b = new Board { Seat = 2, Active = 2, Turn = 6 };
        var ring = b.AddHand("sol_ring");
        var retainer = b.AddHand("devoted_retainer");
        var enforcers = b.AddHand("samurai_enforcers");
        var bot = NewBot();
        var acts = new[] { Act(PriorityActionType.CastSpell, ring, "sol_ring"), Act(PriorityActionType.CastSpell, retainer, "devoted_retainer"), Act(PriorityActionType.CastSpell, enforcers, "samurai_enforcers") };
        b.Turn = 2;
        Ask<PriorityActionResponse>(bot, b, Prio(b));   // own turn 1 seen at turn 2? (the turn count is per own turn seen)
        b.Turn = 6;
        var r = Ask<PriorityActionResponse>(bot, b, Prio(b, acts));
        Assert(bot.OwnTurns == 2 && r.CardObjectId == ring, $"own turn {bot.OwnTurns}: cast {r.CardObjectId}");
        foreach (var t in new[] { 10, 14, 18 }) { b.Turn = t; Ask<PriorityActionResponse>(bot, b, Prio(b)); }
        b.Turn = 22;
        var r2 = Ask<PriorityActionResponse>(bot, b, Prio(b, acts));
        Assert(bot.OwnTurns == 6 && r2.CardObjectId == enforcers, $"own turn {bot.OwnTurns} (past rampTurns 4): cast {r2.CardObjectId}");
    }

    private static void BotBiggestSpell()
    {
        var b = new Board { Seat = 2, Active = 2, Turn = 30 };
        var enforcers = b.AddHand("samurai_enforcers");
        var kitsune = b.AddHand("kitsune_blademaster");
        var r = Ask<PriorityActionResponse>(NewBot(), b, Prio(b, Act(PriorityActionType.CastSpell, kitsune, "kitsune_blademaster"), Act(PriorityActionType.CastSpell, enforcers, "samurai_enforcers")));
        Assert(r.CardObjectId == enforcers, $"cast {r.CardObjectId}");
        var r2 = Ask<PriorityActionResponse>(NewBot(), b, Prio(b, Act(PriorityActionType.CastSpell, kitsune, "kitsune_blademaster"), Act(PriorityActionType.CastSpell, enforcers, "samurai_enforcers", affordable: false)));
        Assert(r2.CardObjectId == kitsune, "an unaffordable spell chosen");
    }

    private static void BotCommander()
    {
        var b = new Board { Seat = 0, Active = 0, Turn = 30 };
        var dain = b.AddCommand("dain_of_the_ancient_halls", 0);
        var shaman = b.AddHand("twinscroll_shaman");
        var r = Ask<PriorityActionResponse>(NewBot(), b, Prio(b, Act(PriorityActionType.CastSpell, shaman, "twinscroll_shaman"), Act(PriorityActionType.CastSpell, dain, "dain_of_the_ancient_halls")));
        Assert(r.CardObjectId == dain, $"cast {r.CardObjectId}");
        b.Stack.Add(new StackItemView(9, StackItemKind.Spell, "x", 1, null, ImmutableArray<Target>.Empty, false, false, ""));
        Assert(Ask<CommanderZoneChoiceResponse>(NewBot(), b, new CommanderZoneChoiceRequest(1, 0, dain, "903.9a", "Dáin")).ToCommandZone, "no to the command zone");
    }

    private static void BotEquip()
    {
        var b = new Board { Seat = 1, Active = 1 };
        var frodo = b.Add("frodo_determined_hero", 1, commander: true);
        var ground = b.Add("samurai_enforcers", 1, power: 4);
        var boots = b.Add("swiftfoot_boots", 1);
        var bot = NewBot();
        var r = Ask<PriorityActionResponse>(bot, b, Prio(b, Act(PriorityActionType.ActivateAbility, boots.ObjectId, "swiftfoot_boots", 0)));
        Assert(r.Action == PriorityActionType.ActivateAbility && r.CardObjectId == boots.ObjectId, $"equip not chosen: {r.Action}");
        var t = Ask<AbilityTargetsResponse>(bot, b, new AbilityTargetsRequest(2, 1, boots.ObjectId, 0, "", ImmutableArray.Create(Opt(ground), Opt(frodo)), null));
        Assert(t.Targets[0].Id == frodo.ObjectId, "Boots not on Frodo");
        b.Step = TurnStep.Main2;
        var r2 = Ask<PriorityActionResponse>(NewBot(), b, Prio(b, Act(PriorityActionType.ActivateAbility, boots.ObjectId, "swiftfoot_boots", 0)));
        Assert(r2.Action == PriorityActionType.Pass, "equipped in main 2");

        var b2 = new Board { Seat = 2, Active = 2 };
        var flier = b2.Add("mothrider_samurai", 2);
        var big = b2.Add("samurai_enforcers", 2, power: 4);
        var boots2 = b2.Add("swiftfoot_boots", 2);
        var bot2 = NewBot();
        Ask<PriorityActionResponse>(bot2, b2, Prio(b2, Act(PriorityActionType.ActivateAbility, boots2.ObjectId, "swiftfoot_boots", 0)));
        var t2 = Ask<AbilityTargetsResponse>(bot2, b2, new AbilityTargetsRequest(2, 2, boots2.ObjectId, 0, "", ImmutableArray.Create(Opt(big), Opt(flier)), null));
        Assert(t2.Targets[0].Id == flier.ObjectId, "the 4-power ground creature over the flier");
        // Already on the best creature: not offered again (no loop).
        var b3 = new Board { Seat = 1, Active = 1 };
        var f3 = b3.Add("frodo_determined_hero", 1, commander: true);
        var boots3 = b3.Add("swiftfoot_boots", 1, attachedTo: f3.ObjectId);
        var r3 = Ask<PriorityActionResponse>(NewBot(), b3, Prio(b3, Act(PriorityActionType.ActivateAbility, boots3.ObjectId, "swiftfoot_boots", 0)));
        Assert(r3.Action == PriorityActionType.Pass, "re-equipped to the creature that carries it");
    }

    private static void BotEquipOnce()
    {
        // Seed 10 of the 100-game run: Tarrian's Soulcleaver on Dwarven Mauler, Dáin (the commander) out; the engine
        // offered the equip again and again with Dáin left out of the options, and each answer re-equipped the Mauler.
        var b = new Board { Seat = 0, Active = 0, Turn = 17 };
        var mauler = b.Add("dwarven_mauler", 0);
        b.Add("dain_of_the_ancient_halls", 0, commander: true);
        var cleaver = b.Add("tarrian_s_soulcleaver", 0, attachedTo: mauler.ObjectId);
        var bot = NewBot();
        var equip = Act(PriorityActionType.ActivateAbility, cleaver.ObjectId, "tarrian_s_soulcleaver", 0);
        var r = Ask<PriorityActionResponse>(bot, b, Prio(b, equip));
        Assert(r.Action == PriorityActionType.ActivateAbility, "the move to the commander not tried");
        var t = Ask<AbilityTargetsResponse>(bot, b, new AbilityTargetsRequest(2, 0, cleaver.ObjectId, 0, "", ImmutableArray.Create(Opt(mauler)), null));
        Assert(t.Targets[0].Id == mauler.ObjectId, "not the one option");
        var r2 = Ask<PriorityActionResponse>(bot, b, Prio(b, equip));
        Assert(r2.Action == PriorityActionType.Pass, "equipped again the same turn");
        b.Turn = 21;
        var r3 = Ask<PriorityActionResponse>(bot, b, Prio(b, equip));
        Assert(r3.Action == PriorityActionType.ActivateAbility, "not tried again on its next turn");
    }

    private static void BotFrodoTrigger()
    {
        var b = new Board { Seat = 1, Active = 1, Step = TurnStep.DeclareAttackers };
        var frodo = b.Add("frodo_determined_hero", 1, commander: true);
        var morning = b.Add("vulshok_morningstar", 1);
        var boots = b.Add("swiftfoot_boots", 1);
        b.Stack.Add(new StackItemView(50, StackItemKind.TriggeredAbility, "frodo_determined_hero", 1, frodo.ObjectId, ImmutableArray<Target>.Empty, false, false, ""));
        var bot = NewBot();
        Assert(Ask<OptionalEffectResponse>(bot, b, new OptionalEffectRequest(1, 1, 50, 0, "Frodo, Determined Hero attacks: you may (603.5).")).Use, "no to Frodo's trigger");
        var t = Ask<AbilityTargetsResponse>(bot, b, new AbilityTargetsRequest(2, 1, frodo.ObjectId, -1, "", ImmutableArray.Create(Opt(boots), Opt(morning)), 7));
        Assert(t.Targets[0].Id == morning.ObjectId, "not the Morningstar (mana value 3 over the Boots' 2)");
        var b2 = new Board { Seat = 1, Active = 1, Step = TurnStep.DeclareAttackers };
        var f2 = b2.Add("frodo_determined_hero", 1, commander: true);
        var m2 = b2.Add("vulshok_morningstar", 1, attachedTo: f2.ObjectId);
        var bo2 = b2.Add("swiftfoot_boots", 1);
        var t2 = Ask<AbilityTargetsResponse>(NewBot(), b2, new AbilityTargetsRequest(2, 1, f2.ObjectId, -1, "", ImmutableArray.Create(Opt(m2), Opt(bo2)), 7));
        Assert(t2.Targets[0].Id == bo2.ObjectId, "re-attached the Morningstar Frodo already carries");
    }

    private static void BotRemoval()
    {
        // Wrathful Red Dragon's trigger is the decks' removal-style target (role removal on its #trigger key).
        var b = new Board { Seat = 3, Active = 0, Step = TurnStep.CombatDamage };
        var dragon = b.Add("wrathful_red_dragon", 3);
        var cmd = b.Add("frodo_determined_hero", 1, power: 4, commander: true);
        var other = b.Add("samurai_enforcers", 2, power: 4);
        var warded = b.Add("gloin_the_mighty", 0, power: 9, ward: new ManaCost(0, 0, 0, 0, 0, 0, 2, null!));
        var opts = ImmutableArray.Create(Opt(other), Opt(warded), Opt(cmd), new TargetOption(TargetType.Player, 0, "p0", null!), new TargetOption(TargetType.Player, 3, "p3", null!));
        var bot = NewBot();
        var t = Ask<AbilityTargetsResponse>(bot, b, new AbilityTargetsRequest(1, 3, dragon.ObjectId, -1, "", opts, 4));
        // Frodo (2 + commanderValue 4 = 6) is worth more than the Enforcers' 6? Enforcers mana value is 6: tie, commander first.
        Assert(t.Targets[0].Id == cmd.ObjectId, $"target {t.Targets[0].Id}, not the opposing commander");
        var t2 = Ask<AbilityTargetsResponse>(bot, b, new AbilityTargetsRequest(2, 3, dragon.ObjectId, -1, "", ImmutableArray.Create(Opt(warded), new TargetOption(TargetType.Player, 3, "p3", null!), new TargetOption(TargetType.Player, 2, "p2", null!)), 4));
        Assert(t2.Targets[0].Type == TargetType.Player && t2.Targets[0].Id == 2, "the ward permanent or itself over an opponent");
        Assert(bot.Coverage.SpellTargetRequests == 0, "counted as a default-role target");
    }

    private static void BotEasyPickings()
    {
        var b = new Board { Seat = 0, Active = 0, Turn = 30 };
        var gloin = b.AddHand("gloin_the_mighty");
        var acts = new[] { Act(PriorityActionType.CastSpell, gloin, "gloin_the_mighty"), Act(PriorityActionType.CastAdventure, gloin, "gloin_the_mighty") };
        var r = Ask<PriorityActionResponse>(NewBot(), b, Prio(b, acts));
        Assert(r.Action == PriorityActionType.CastSpell, "the Adventure with nothing to kill");
        b.Add("devoted_retainer", 1, toughness: 1);
        b.Add("kitsune_blademaster", 2, toughness: 1);
        var r2 = Ask<PriorityActionResponse>(NewBot(), b, Prio(b, acts));
        Assert(r2.Action == PriorityActionType.CastAdventure, "Glóin while the Adventure kills creatures worth >= 3");
    }

    private static void BotVrondiss()
    {
        var b = new Board { Seat = 3, Active = 0 };
        var v = b.Add("vrondiss_rage_of_ancients", 3, commander: true);
        b.Stack.Add(new StackItemView(60, StackItemKind.TriggeredAbility, "vrondiss_rage_of_ancients", 3, v.ObjectId, ImmutableArray<Target>.Empty, false, false, ""));
        Assert(Ask<OptionalEffectResponse>(NewBot(), b, new OptionalEffectRequest(1, 3, 60, 0, "Vrondiss, Rage of Ancients is dealt damage: you may (603.5).")).Use, "no to the Dragon Spirit");
        Assert(Ask<OptionalEffectResponse>(NewBot(), b, new OptionalEffectRequest(1, 3, 60, 1, "Something new: you may (603.5).")).Use == BotProfile.Default.OptionalDefault, "the default not used");
    }

    private static void BotSearch()
    {
        var b = new Board { Seat = 3, Active = 3 };
        b.AddHand("wrathful_red_dragon");
        b.Add("forest", 3);
        var cards = ImmutableArray.Create(500, 501, 502, 503);
        var defs = ImmutableArray.Create("forest", "mountain", "forest", "mountain");
        var r = Ask<SearchLibraryResponse>(NewBot(), b, new SearchLibraryRequest(1, 3, 70, 3, cards, cards, 0, 2, "find") { CardDefinitions = defs });
        Assert(r.Found.Length == 2, "did not take the most allowed");
        var a = Ask<AssignFoundCardsResponse>(NewBot(), b, new AssignFoundCardsRequest(2, 3, 70, ImmutableArray.Create(500, 501), ImmutableArray.Create("battlefieldTapped", "hand")) { CardDefinitions = ImmutableArray.Create("forest", "mountain") });
        Assert(a.CardForSlot[0] == 501, "the Mountain did not go to the battlefield slot");
    }

    private static void BotDiscard()
    {
        var b = new Board { Seat = 1, Active = 1 };
        var hand = new[] { "plains", "plains", "plains", "plains", "plains", "plains", "swiftfoot_boots", "darksteel_plate", "open_the_armory" }.Select(b.AddHand).ToImmutableArray();
        var r = Ask<DiscardResponse>(NewBot(), b, new DiscardRequest(1, 1, 1, hand));
        Assert(b.Hand.First(c => c.ObjectId == r.CardObjectIdsToDiscard[0]).DefinitionId == "plains", "a spell discarded over a spare land");
    }

    private static void BotStandIn()
    {
        var b = new Board { Seat = 1, Active = 1, Step = TurnStep.DeclareAttackers };
        var frodo = b.Add("frodo_determined_hero", 1, commander: true);
        var a1 = b.Add("samurai_enforcers", 1);
        b.Add("gloin_the_mighty", 2, power: 9);
        b.Add("devoted_retainer", 3, power: 1);
        var req = new DeclareAttackersRequest(1, 1, ImmutableArray.Create(
            new AttackerOption(frodo.ObjectId, "", ImmutableArray.Create(0, 2, 3)), new AttackerOption(a1.ObjectId, "", ImmutableArray.Create(0, 2, 3))));
        var r = Ask<DeclareAttackersResponse>(NewBot(), b, req);
        Assert(r.Assignments.Length == 1 && r.Assignments[0].AttackerId == a1.ObjectId && r.Assignments[0].DefenderPlayerIndex == 2, "not all but the commander at the 9-power seat");
        var blk = Ask<DeclareBlockersResponse>(NewBot(), b, new DeclareBlockersRequest(2, 1, ImmutableArray<AttackerInfo>.Empty, ImmutableArray<BlockerOption>.Empty));
        Assert(blk.Assignments.IsEmpty, "blocked");
    }

    private static void BotFollowUp()
    {
        var bot = NewBot();
        var ward = new ManaCost(0, 0, 0, 0, 0, 0, 2, null!);
        var opts = ImmutableArray.Create(new TargetOption(TargetType.Permanent, 1, "a", null!), new TargetOption(TargetType.Permanent, 2, "b", ward), new TargetOption(TargetType.Permanent, 3, "c", null!));
        var req = new AbilityTargetsRequest(9, 0, 5, 0, "", opts, null) { Cancelable = true };
        var first = new AbilityTargetsResponse(9, 0, ImmutableArray.Create(new Target(TargetType.Permanent, 1)));
        var f1 = bot.FollowUp(req, first, 1) as AbilityTargetsResponse;
        var f2 = bot.FollowUp(req, f1!, 2) as AbilityTargetsResponse;
        var f3 = bot.FollowUp(req, f2!, 3);
        Assert(f1!.Targets[0].Id == 3 && f2!.Targets[0].Id == 2 && f3 is CancelResponse, "not no-ward first, then the ward option, then Cancel");
        var notCancel = new AbilityTargetsRequest(10, 0, 5, 0, "", ImmutableArray.Create(opts[0]), null);
        Assert(bot.FollowUp(notCancel, new AbilityTargetsResponse(10, 0, ImmutableArray.Create(new Target(TargetType.Permanent, 1))), 1) == null, "a follow-up where none is allowed");
        Assert(bot.FollowUp(new MulliganRequest(11, 0, ImmutableArray<int>.Empty, 0), new MulliganResponse(11, 0, true), 1) == null, "a follow-up to a refused mulligan");
    }

    // ---------------------------------------------------------------- in-game checks (bot v1 in every seat)

    private sealed class BotSpy : IAgent, ICoverageReporter
    {
        public readonly BotV1Agent Inner = new(BotProfile.Default);
        public readonly ConcurrentQueue<string> Violations;
        public readonly ConcurrentDictionary<string, int> Seen;
        public BotSpy(ConcurrentQueue<string> v, ConcurrentDictionary<string, int> s) { Violations = v; Seen = s; }
        public string Name => Inner.Name;
        public string Version => Inner.Version;
        public string? Profile => Inner.Profile;
        public RoleCoverage Coverage => Inner.Coverage;
        private void Count(string k) => Seen.AddOrUpdate(k, 1, (_, n) => n + 1);
        private void Fail(string m) => Violations.Enqueue(m);

        public DecisionResponse? FollowUp(DecisionRequest r, DecisionResponse rej, string reason, int attempt, AgentContext ctx) =>
            Inner.FollowUp(r, rej, reason, attempt, ctx);

        public DecisionResponse Decide(DecisionRequest req, AgentContext ctx)
        {
            var v = ctx.Me.View();
            bool planning = Inner.Core.FollowingPlan;
            var ans = Inner.Decide(req, ctx);
            Count("kind:" + req.GetType().Name);
            var core = Inner.Core;
            var p = BotProfile.Default;
            Func<string, CardFactsView?> facts = ctx.Me.CardFacts;
            bool Land(string d) => facts(d)?.Types.Contains("Land") ?? false;
            switch (req, ans)
            {
                case (MulliganRequest m, MulliganResponse a):
                {
                    Count("9.1 mulligan");
                    int kept = m.HandCardIds.Length - Math.Max(0, m.MulligansTaken - 1);
                    if (kept <= p.AlwaysKeepAtOrBelow && !a.Keep) Fail($"9.1: {kept} kept cards sent back");
                    if (m.MulligansTaken <= 1 && m.HandCardIds.All(id => Land(v.Self.Hand.First(c => c.ObjectId == id).DefinitionId)) && a.Keep) Fail("9.1: 7 lands kept");
                    break;
                }
                case (BottomCardsRequest bq, BottomCardsResponse ba):
                {
                    Count("9.2 bottom");
                    int lands = bq.HandCardIds.Count(id => Land(v.Self.Hand.First(c => c.ObjectId == id).DefinitionId));
                    int landsBottomed = ba.CardObjectIdsToBottom.Count(id => Land(v.Self.Hand.First(c => c.ObjectId == id).DefinitionId));
                    if (lands - landsBottomed > p.BottomTargetLands && landsBottomed < ba.CardObjectIdsToBottom.Length) Fail("9.2: a spell bottomed with too many lands kept");
                    break;
                }
                case (PriorityActionRequest pr, PriorityActionResponse sent) when !planning && v.ActivePlayer == ctx.Seat:
                {
                    // A choice that needs mana first is sent as its plan's first mana step: check the chosen action.
                    var pa = sent.Action == PriorityActionType.ActivateManaAbility && core.Chosen is { } ch
                        ? new PriorityActionResponse(sent.RequestId, sent.PlayerIndex, ch.Type, ch.CardObjectId, ch.AbilityIndex) : sent;
                    bool main = pr.Step is TurnStep.Main1 or TurnStep.Main2;
                    if (main && pr.Available.Any(x => x.Type == PriorityActionType.PlayLand))
                    {
                        Count("9.3 land first");
                        if (pa.Action != PriorityActionType.PlayLand) Fail($"9.3: {pa.Action} with a land offered");
                        if (pa.Action == PriorityActionType.PlayLand && p.CastRole(pr.Available.First(x => x.CardObjectId == pa.CardObjectId && x.Type == PriorityActionType.PlayLand).DefinitionId, false) == "tapLand")
                            Count("9.4 tapped land played");
                        break;
                    }
                    if (!main) { if (pa.Action is PriorityActionType.CastSpell or PriorityActionType.CastAdventure) Fail("cast outside a main phase"); break; }
                    var casts = pr.Available.Where(x => x.Affordable && x.Type is PriorityActionType.CastSpell or PriorityActionType.CastAdventure).ToList();
                    bool fetch = pr.Available.Any(x => x.Affordable && p.AbilityRole(x.DefinitionId, x.AbilityIndex) == "fetchLand" && pr.Step == TurnStep.Main1);
                    bool rampNow = core.OwnTurns <= p.RampTurns && casts.Any(x => x.Type == PriorityActionType.CastSpell && p.CastRole(x.DefinitionId, false) == "ramp");
                    if (rampNow && !fetch)
                    {
                        Count("9.5 ramp first");
                        if (!(pa.Action == PriorityActionType.CastSpell && p.CastRole(pa.DefinitionIdOf(pr), false) == "ramp")) Fail($"9.5: {pa.Action} {pa.DefinitionIdOf(pr)} with ramp affordable on own turn {core.OwnTurns}");
                        break;
                    }
                    var cmd = casts.FirstOrDefault(x => x.Type == PriorityActionType.CastSpell && v.Seats[ctx.Seat].CommandZone.Any(c => c.ObjectId == x.CardObjectId));
                    if (cmd != null && !fetch && !rampNow)
                    {
                        Count("9.7 commander cast");
                        if (pa.CardObjectId != cmd.CardObjectId) Fail($"9.7: {pa.DefinitionIdOf(pr)} over the commander");
                        break;
                    }
                    if (pa.Action == PriorityActionType.CastSpell && (p.CastRole(pa.DefinitionIdOf(pr), false) ?? "spell") == "spell" && cmd == null && !fetch)
                    {
                        Count("9.6 biggest spell");
                        int mv = facts(pa.DefinitionIdOf(pr))?.ManaValue ?? 0;
                        if (casts.Any(x => x.Type == PriorityActionType.CastSpell && (p.CastRole(x.DefinitionId, false) ?? "spell") is "spell" or "tapLand" or "ramp" && (facts(x.DefinitionId)?.ManaValue ?? 0) > mv))
                            Fail($"9.6: {pa.DefinitionIdOf(pr)} with a bigger spell affordable");
                    }
                    if (pa.Action == PriorityActionType.ActivateAbility && p.AbilityRole(pa.DefinitionIdOf(pr), pa.AbilityIndex) == null) Count("9.8 equip activated");
                    break;
                }
                case (PriorityActionRequest, PriorityActionResponse pa2) when !planning && v.ActivePlayer != ctx.Seat:
                    if (pa2.Action != PriorityActionType.Pass) Fail($"acted on another seat's turn: {pa2.Action}");
                    break;
                case (AbilityTargetsRequest at, AbilityTargetsResponse ar):
                {
                    WardCheck(at.Options, ar.Targets[0], "ability");
                    var src = v.Battlefield.FirstOrDefault(x => x.ObjectId == at.SourceObjectId);
                    if (src == null) break;
                    bool equipment = facts(src.DefinitionId)?.Subtypes.Contains("Equipment") ?? false;
                    if (at.TriggerId == null && equipment && p.AbilityRole(src.DefinitionId, at.AbilityIndex) == null)
                    {
                        Count("9.8 equip target");
                        var own = v.Battlefield.FirstOrDefault(x => x.CommanderKey != null && x.Owner == ctx.Seat && at.Options.Any(o => o.Id == x.ObjectId));
                        if (own != null && ar.Targets[0].Id != own.ObjectId) Fail("9.8: equip not on the own commander");
                    }
                    if (at.TriggerId != null && src.DefinitionId == "frodo_determined_hero")
                    {
                        Count("9.9 Frodo trigger target");
                        var picked = v.Battlefield.First(x => x.ObjectId == ar.Targets[0].Id);
                        if (picked.AttachedToObjectId == src.ObjectId && at.Options.Any(o => v.Battlefield.First(x => x.ObjectId == o.Id).AttachedToObjectId != src.ObjectId))
                            Fail("9.9: Frodo re-attached what he carries");
                    }
                    if (at.TriggerId != null && p.TriggerRole(src.DefinitionId) == "removal")
                    {
                        Count("9.16 removal target");
                        if (ar.Targets[0].Type == TargetType.Player && ar.Targets[0].Id == ctx.Seat) Fail("9.16: removal at itself");
                        if (ar.Targets[0].Type == TargetType.Permanent && v.Battlefield.First(x => x.ObjectId == ar.Targets[0].Id).Controller == ctx.Seat
                            && at.Options.Any(o => o.Type == TargetType.Player && o.Id != ctx.Seat)) Fail("9.16: removal at its own permanent");
                    }
                    break;
                }
                case (TargetSelectionRequest ts, TargetSelectionResponse tr):
                    WardCheck(ts.Options, tr.Targets[0], "cast");
                    if (p.CastRole(ts.DefinitionId, ts.DefinitionId.EndsWith("::adventure", StringComparison.Ordinal)) == "protect")
                    {
                        Count("protect target");
                        if (ts.Options.Any(o => o.Type == TargetType.Permanent && v.Battlefield.FirstOrDefault(x => x.ObjectId == o.Id)?.Controller == ctx.Seat)
                            && v.Battlefield.FirstOrDefault(x => x.ObjectId == tr.Targets[0].Id)?.Controller != ctx.Seat) Fail("protect: not an own creature");
                    }
                    break;
                case (OptionalEffectRequest oq, OptionalEffectResponse oa):
                {
                    var src = v.Stack.FirstOrDefault(s => s.StackId == oq.SourceStackId)?.DefinitionId;
                    Count("optional:" + src + " :: " + oq.Description);
                    if (src is "frodo_determined_hero" or "vrondiss_rage_of_ancients" && !oa.Use) Fail($"9.9/9.18: no to {src}");
                    break;
                }
                case (CommanderZoneChoiceRequest, CommanderZoneChoiceResponse cz):
                    Count("9.7 command zone");
                    if (!cz.ToCommandZone) Fail("9.7: commander left out of the command zone");
                    break;
                case (SearchLibraryRequest, SearchLibraryResponse):
                    Count("9.19 search");
                    break;
                case (AssignFoundCardsRequest, AssignFoundCardsResponse):
                    Count("9.19 assign");
                    break;
                case (DiscardRequest dq, DiscardResponse da):
                {
                    Count("9.20 discard");
                    int worst = da.CardObjectIdsToDiscard.Max(core.HandValue);
                    if (dq.HandCardIds.Except(da.CardObjectIdsToDiscard).Any(id => core.HandValue(id) < worst)) Fail("9.20: a more valuable card discarded");
                    break;
                }
                case (DeclareAttackersRequest dr, DeclareAttackersResponse dres):
                {
                    Count("stand-in attack");
                    int want = dr.LegalAttackers.Count(o => !o.CanAttackPlayerIndices.IsDefaultOrEmpty && !OwnCommander(o.CreatureId));
                    if (dres.Assignments.Length != want) Fail($"stand-in: {dres.Assignments.Length} attackers of {want}");
                    if (dres.Assignments.Any(x => OwnCommander(x.AttackerId))) Fail("stand-in: the commander attacked");
                    break;
                }
                case (DeclareBlockersRequest, DeclareBlockersResponse bres):
                    Count("stand-in block");
                    if (!bres.Assignments.IsEmpty) Fail("stand-in: blocked");
                    break;
            }
            return ans;

            bool OwnCommander(int id) => v.Battlefield.FirstOrDefault(x => x.ObjectId == id) is { CommanderKey: not null } c && c.Owner == ctx.Seat;

            void WardCheck(ImmutableArray<TargetOption> opts, Target t, string what)
            {
                var o = opts.FirstOrDefault(x => x.Type == t.Type && x.Id == t.Id);
                if (o?.WardCost != null && opts.Any(x => x.WardCost == null)) Fail($"{what}: a ward target with a no-ward one offered");
            }
        }
    }

    /// <summary>Wraps another seat's agent unchanged (same name, version, answers) to note the "you may" sentences the
    /// engine words at any seat, so the profile's rows can be checked against them (test 22).</summary>
    private sealed class SentenceSpy : IAgent
    {
        private readonly IAgent _inner;
        private readonly ConcurrentDictionary<string, int> _seen;
        public SentenceSpy(IAgent inner, ConcurrentDictionary<string, int> seen) { _inner = inner; _seen = seen; }
        public string Name => _inner.Name;
        public string Version => _inner.Version;
        public string? Profile => _inner.Profile;
        public DecisionResponse? FollowUp(DecisionRequest r, DecisionResponse rej, string reason, int attempt, AgentContext ctx) => _inner.FollowUp(r, rej, reason, attempt, ctx);
        public DecisionResponse Decide(DecisionRequest req, AgentContext ctx)
        {
            if (req is OptionalEffectRequest o)
            {
                var src = ctx.Me.View().Stack.FirstOrDefault(s => s.StackId == o.SourceStackId)?.DefinitionId;
                _seen.AddOrUpdate("optional:" + src + " :: " + o.Description, 1, (_, n) => n + 1);
            }
            return _inner.Decide(req, ctx);
        }
    }

    private sealed class BotRun
    {
        public required GameResult[] Results;
        public required List<string> Violations;
        public required SortedDictionary<string, int> Seen;
        public required RoleCoverage Coverage;
    }

    private static BotRun? _botRun;

    private static BotRun BotGames()
    {
        lock (BotGate)
        {
            if (_botRun != null) return _botRun;
            var setup = Runner.Prepare(DecksDir, Decks.DefaultSeats);
            var o = new RunOptions { Agents = new[] { BotV1Agent.AgentName, Random2Agent.AgentName, Random2Agent.AgentName, Random2Agent.AgentName } };
            var violations = new ConcurrentQueue<string>();
            var seen = new ConcurrentDictionary<string, int>();
            var jobs = Enumerable.Range(0, 4).SelectMany(seat => Enumerable.Range(0, BotGamesPerSeat).Select(g => (seat, g))).ToArray();
            var results = new GameResult[jobs.Length];
            System.Threading.Tasks.Parallel.For(0, jobs.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount) }, i =>
            {
                var (seat, g) = jobs[i];
                var agents = Enumerable.Range(0, 4).Select(s => s == seat ? (IAgent)new BotSpy(violations, seen) : new SentenceSpy(new Random2Agent(), seen)).ToArray();
                results[i] = Runner.PlayGame(setup, agents, (ulong)(100 + g), o, keepLog: false);
            });
            var cov = new RoleCoverage();
            foreach (var r in results) if (r.Coverage != null) cov.Add(r.Coverage);
            return _botRun = new BotRun
            {
                Results = results, Violations = violations.Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList(),
                Seen = new SortedDictionary<string, int>(seen, StringComparer.Ordinal), Coverage = cov,
            };
        }
    }

    private static void BotInGameRules()
    {
        var run = BotGames();
        Assert(run.Violations.Count == 0, "rules broken in game: " + string.Join(" | ", run.Violations.Take(8)));
        Assert(run.Results.All(r => r.ReplayOk), "a game did not replay: " + run.Results.FirstOrDefault(r => !r.ReplayOk)?.ReplayDifference);
        Assert(run.Results.All(r => r.AgentError == null), "agent error: " + run.Results.FirstOrDefault(r => r.AgentError != null)?.AgentError);
        Console.WriteLine("    seen: " + string.Join("; ", run.Seen.Where(x => !x.Key.StartsWith("kind:", StringComparison.Ordinal) && !x.Key.StartsWith("optional:", StringComparison.Ordinal)).Select(x => $"{x.Key} {x.Value}")));
        // Frodo's trigger target (9.9) needs Frodo to attack or enter with an Equipment out (the stand-in keeps the
        // commander home), and Wrathful Red Dragon's trigger (9.16) is rare in 24 games: both are checked whenever they
        // occur and pinned by their hand-built tests, not required here.
        foreach (var k in new[] { "9.1 mulligan", "9.3 land first", "9.5 ramp first", "9.6 biggest spell", "9.7 commander cast", "9.8 equip target", "9.19 search", "9.20 discard", "stand-in attack", "stand-in block" })
            Assert(run.Seen.ContainsKey(k), $"scenario never met in {run.Results.Length} games: {k}");
    }

    private static void BotEveryKind()
    {
        var run = BotGames();
        int bot = 0;
        foreach (var r in run.Results)
            for (int s = 0; s < r.SeatAgents.Length; s++) if (r.SeatAgents[s] == BotV1Agent.AgentName) bot += r.Rejections[s];
        Assert(bot == 0, $"bot-v1 rejections {bot}");
        Console.WriteLine("    kinds: " + string.Join(" ", run.Seen.Where(x => x.Key.StartsWith("kind:", StringComparison.Ordinal)).Select(x => $"{x.Key[5..]} {x.Value}")));
    }

    private static void BotCoverage()
    {
        var c = BotGames().Coverage;
        Assert(c.ActivationsOffered > 0, "no ability offered in the games");
        Assert(c.ActivationsWithoutRole == 0, $"abilities without a role: {string.Join(" ", c.MissingKeys)}");
        Assert(c.SpellTargetRequests == 0, $"target requests for default-role cards: {string.Join(" ", c.SpellTargetKeys)}");
        Console.WriteLine($"    coverage: abilities offered {c.ActivationsOffered}, without a role 0, default-role target requests 0");
    }

    private static void BotDeterminism()
    {
        var setup = Runner.Prepare(DecksDir, Decks.DefaultSeats);
        var o = new RunOptions { Games = 2, Seed = 200, Agents = new[] { BotV1Agent.AgentName, Random2Agent.AgentName, BotV1Agent.AgentName, Random2Agent.AgentName }, Parallel = 2 };
        var a = Record.FileBytes(Runner.RunAll(setup, o));
        var b = Record.FileBytes(Runner.RunAll(setup, new RunOptions { Games = 2, Seed = 200, Agents = o.Agents, Parallel = 1 }));
        Assert(a.AsSpan().SequenceEqual(b), "two runs of the same seeds differ");
        var src = string.Join("\n", File.ReadAllLines(Path.Combine(Root, "src/MtgPlay/BotV1Agent.cs")).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));
        Assert(!src.Contains(".Rng", StringComparison.Ordinal) && !src.Contains("SplitMix64", StringComparison.Ordinal), "bot v1's source reads a random stream");
    }

    private static void BotProfilePinned()
    {
        var path = Path.Combine(Root, BotProfile.DefaultPath);
        var p = BotProfile.Load(path);
        Assert(p.Id == "default@1.0.0", p.Id);
        Assert(p.Sha256 == DefaultProfileSha256, $"profiles/default.json sha256 {p.Sha256}, pinned {DefaultProfileSha256}");
        var setup = Runner.Prepare(DecksDir, Decks.DefaultSeats);
        foreach (var key in p.Roles.Keys)
        {
            var def = BotProfile.KeyDefinition(key);
            int tok = def.IndexOf("::token::", StringComparison.Ordinal);
            var card = tok < 0 ? def : def[..tok];
            Assert(setup.Cards.TryGet(card, out _), $"role key {key} names no card of the pinned decks");
        }
        foreach (var row in p.Optional) Assert(setup.Cards.TryGet(row.Source, out _), $"optional row source {row.Source} not in the decks");
        // The sentences as the pinned engine words them (seen in the in-game run): each row matches one.
        var seen = BotGames().Seen.Keys.Where(k => k.StartsWith("optional:", StringComparison.Ordinal))
            .Select(k => k["optional:".Length..].Split(" :: ", 2)).ToList();
        foreach (var row in p.Optional)
            Assert(seen.Any(s => row.Matches(s[0], s[1])), $"optional row never matched the engine's sentence: {row.Source} \"{row.Description}\"");
        // A strict loader: an unknown key or role word is refused.
        var bad = File.ReadAllText(path).Replace("\"never\"", "\"sometimes\"");
        bool threw = false;
        try { BotProfile.Parse(System.Text.Encoding.UTF8.GetBytes(bad)); } catch (FormatException) { threw = true; }
        Assert(threw, "a role word outside the list was accepted");
    }

    private static void BotGameSummaries()
    {
        var setup = Runner.Prepare(DecksDir, Decks.DefaultSeats);
        var o = new RunOptions { Games = 1, Seed = 0, Agents = new[] { BotV1Agent.AgentName, Random2Agent.AgentName, Random2Agent.AgentName, Random2Agent.AgentName }, GameSummaries = true };
        var a = Runner.RunAll(setup, o)[0].Summary!;
        var b = Runner.RunAll(setup, o)[0].Summary!;
        Assert(a == b, "summary not byte-stable");
        Assert(a.Contains(CombatStandIn.Note, StringComparison.Ordinal), "stand-in not labelled");
        Assert(a.Contains("cast ", StringComparison.Ordinal) && a.Contains("final life:", StringComparison.Ordinal) && !a.Contains('\r'), "summary shape");
        var plain = Runner.RunAll(setup, new RunOptions { Games = 1, Seed = 0, Agents = o.Agents })[0];
        Assert(plain.Summary == null && plain.RecordLine == Runner.RunAll(setup, o)[0].RecordLine, "summaries changed the record");
    }
}

internal static class BotTestExt
{
    public static string DefinitionIdOf(this PriorityActionResponse a, PriorityActionRequest r) =>
        r.Available.FirstOrDefault(x => x.Type == a.Action && x.CardObjectId == a.CardObjectId && x.AbilityIndex == a.AbilityIndex)?.DefinitionId ?? "";
}
