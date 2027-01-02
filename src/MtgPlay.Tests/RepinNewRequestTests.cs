using System.Collections.Immutable;
using System.Text.Json;
using MtgEngine;
using MtgPlay.Ui;

namespace MtgPlay.Tests;

/// <summary>Play 0.5.0 and 0.6.0: the requests of PlayerApi 1.10.0-1.22.0 (engines 0.3.60 and 0.3.66). One test each, on constructed requests.</summary>
public static partial class Program
{
    private static void RepinNewRequestTests()
    {
        Test("0.20.0 a proposed loop: agents accept; the page accepts or names a stop before the end", LoopAnswers);
        Test("0.6.0 look with a least number: the page is told how many must be taken", LookLeast);
        Test("0.6.0 look with two destinations: the page can put the cards in the hand or onto the battlefield", LookDestinations);
        Test("0.5.0 look at the top cards: agents take at most the maximum from the eligible, the page takes and discards", LibraryLook);
        Test("0.5.0 choose a colour or type: agents choose a listed word, the page offers each", ChooseWords);
        Test("0.5.0 alternative cost: agents pay an affordable one, the page marks the other", AlternativeCosts);
        Test("0.5.0 proliferate: agents choose from those listed, the page answers permanents and players", Proliferates);
        Test("0.6.0 attack cost: a payment that would take the last life is cancelled", AttackCostLastLife);
        Test("0.6.0 modes, gift and X: agents answer within the bounds, the page offers each", ModesGiftX);
        Test("0.6.0 mana mix: agents answer the exact amount, the page sends one pair for each colour", ManaMix);
        Test("0.6.0 ordering: the page names each trigger and replacement, with its text and cause", OrderingNames);
        Test("0.6.0 free cast: agents try each card once, then nothing; the page offers each and nothing", FreeCasts);
        Test("0.6.0 convoke: agents send the engine's creatures, the page taps them", Convoke);
        Test("0.6.0 look groups: the bot takes at most one card for each group", LookGroups);
    }

    private static void LoopAnswers()
    {
        var r = new LoopAnswerRequest(1, 0, 2, 5, ImmutableArray.Create("Tap for {G}.", "Untap it."), ImmutableArray<LoopSeatChange>.Empty,
            ImmutableArray.Create(new LoopPlace(0, "Before the untap")), null!);
        var a = (LoopAnswerResponse)P6Random(r, 0);
        Assert(a.Round is null && a.Place is null, "random accepts");
        a = Ask<LoopAnswerResponse>(NewBot(), new Board(), r);
        Assert(a.Round is null && a.Place is null, "bot accepts");
        var p = P6Prompt(r, new Board().View());
        Eq(p.GetProperty("mode").GetString(), "loop", "mode");
        Eq(p.GetProperty("times").GetInt32(), 5, "times");
        Eq(p.GetProperty("options")[0].GetProperty("label").GetString(), "Before the untap", "place");
        a = P6Answer<LoopAnswerResponse>(r, Array.Empty<int>(), Array.Empty<int[]>());
        Assert(a.Round is null && a.Place is null, "the page accepts");
        a = P6Answer<LoopAnswerResponse>(r, Array.Empty<int>(), new[] { new[] { 2, 0 } });
        Assert(a.Round == 2 && a.Place == 0, "the page stops at a time and place");
        Assert(Prompts.Answer(r, 1, Array.Empty<int>(), new[] { new[] { 6, 0 } }, out _) is null, "past the last time is refused");
        // 0.22.0: proposing one's own, and the priority after stopping another's (733.2b).
        var mine = new PriorityActionRequest(2, 0, TurnStep.Main1, true, ImmutableArray.Create(new AvailableAction(PriorityActionType.Pass, 0, null!, 0))) { MustAct = true };
        Assert(P6Prompt(mine, new Board().View()).GetProperty("mustAct").GetBoolean(), "the page is told it must act");
        Assert(!P6Prompt(mine with { MustAct = false }, new Board().View()).TryGetProperty("mustAct", out _), "and not otherwise");
        var proposed = P6Answer<PriorityActionResponse>(mine, Array.Empty<int>(), new[] { new[] { 3, 50 } });
        Assert(proposed.Action == PriorityActionType.ProposeLoop && proposed.Loop == 3 && proposed.Times == 50, "a proposal names the round and the times");
    }

    private static void ManaMix()
    {
        var r = new ChooseManaMixRequest(1, 0, 5, 9, 3, ImmutableArray.Create(ManaColor.Red, ManaColor.Green), "Add three mana");
        for (ulong seed = 0; seed < 20; seed++)
        {
            var a = (ChooseManaMixResponse)P6Random(r, seed);
            Assert(a.Mana.Sum(m => m.Count) == 3 && a.Mana.All(m => m.Count > 0 && r.Colors.Contains(m.Color)), "random");
        }
        Eq(Ask<ChooseManaMixResponse>(NewBot(), new Board(), r).Mana.Sum(m => m.Count), 3, "bot");
        var p = P6Prompt(r, new Board().View());
        Eq(p.GetProperty("mode").GetString(), "mix", "mode");
        Eq(p.GetProperty("amount").GetInt32(), 3, "amount");
        var page = P6Answer<ChooseManaMixResponse>(r, Array.Empty<int>(), new[] { new[] { 0, 1 }, new[] { 1, 2 } });
        Assert(page.Mana.SequenceEqual(new[] { new ManaAmount(ManaColor.Red, 1), new ManaAmount(ManaColor.Green, 2) }), "page");
        Assert(Prompts.Answer(r, 1, Array.Empty<int>(), new[] { new[] { 0, 2 } }, out _) is null, "too little is refused");
    }

    private static void OrderingNames()
    {
        var v = new Board().View();
        var items = ImmutableArray.Create(new OrderItem(7, "Bear", "Draw a card.", "Bear died"), new OrderItem(8, "Elk", "Gain 1 life.", null));
        var t = new TriggerOrderRequest(1, 0, ImmutableArray.Create(7, 8), "Order your triggers") { Items = items };
        var o = P6Prompt(t, v).GetProperty("options");
        Eq(o[0].GetProperty("label").GetString(), "Bear", "name");
        Eq(o[0].GetProperty("text").GetString(), "Draw a card.", "text");
        Eq(o[0].GetProperty("cause").GetString(), "Bear died", "cause");
        Assert(!o[1].TryGetProperty("cause", out _), "no cause, no line");
        Eq(P6Prompt(t with { Items = null }, v).GetProperty("options")[1].GetProperty("label").GetString(), "Trigger 2", "older log");
    }

    private static void LibraryLook()
    {
        var b = new Board();
        var r = new LibraryLookRequest(1, 0, 5, 3, ImmutableArray.Create(901, 902, 903), ImmutableArray.Create(901, 903), 1, true,
            "Look") { CardDefinitions = ImmutableArray.Create("plains", "plains", "plains") };
        for (ulong seed = 0; seed < 20; seed++)
        {
            var a = (LibraryLookResponse)P6Random(r, seed);
            Assert(a.Take.Length <= 1 && a.Take.All(r.Eligible.Contains) && !a.ToGraveyard.Intersect(a.Take).Any(), "random");
        }
        var bot = Ask<LibraryLookResponse>(NewBot(), b, r);
        Assert(bot.Take.SequenceEqual(new[] { 901 }) && bot.ToGraveyard.IsEmpty, "bot");
        var p = P6Prompt(r, b.View());
        Eq(p.GetProperty("mode").GetString(), "look", "mode");
        Eq(p.GetProperty("eligible").GetArrayLength(), 2, "eligible");
        var page = P6Answer<LibraryLookResponse>(r, new[] { 2 }, new[] { new[] { 1 } });
        Assert(page.Take.SequenceEqual(new[] { 903 }) && page.ToGraveyard.SequenceEqual(new[] { 902 }), "page");
    }

    private static void ChooseWords()
    {
        var b = new Board();
        b.Add("devoted_retainer", 0);
        var r = new ChooseWordRequest(1, 0, 1, "creatureType", ImmutableArray.Create("Advisor", "Human", "Zombie"), "Choose a type");
        for (ulong seed = 0; seed < 20; seed++) Assert(r.Options.Contains(((ChooseWordResponse)P6Random(r, seed)).Choice), "random");
        Eq(Ask<ChooseWordResponse>(NewBot(), b, r).Choice, "Human", "bot takes its own creatures' type");
        Eq(P6Prompt(r, b.View()).GetProperty("options").GetArrayLength(), 3, "page options");
        Eq(P6Answer<ChooseWordResponse>(r, new[] { 2 }).Choice, "Zombie", "page");
    }

    private static void AlternativeCosts()
    {
        var b = new Board();
        var two = ManaCost.Parse("{2}");
        var r = new AlternativeCostRequest(1, 0, 5, 0, ImmutableArray.Create(
            new AlternativeCostOption("free", ManaCost.Parse("{0}"), true, null), new AlternativeCostOption("printed", two, false, null)));
        for (ulong seed = 0; seed < 10; seed++) Eq(((AlternativeCostResponse)P6Random(r, seed)).OptionIndex, 0, "random");
        Eq(Ask<AlternativeCostResponse>(NewBot(), b, r).OptionIndex, 0, "bot");
        var options = P6Prompt(r, b.View()).GetProperty("options");
        Eq(options[0].GetProperty("label").GetString(), "Pay nothing", "label");
        Assert(!options[1].GetProperty("affordable").GetBoolean(), "marked");
        Eq(P6Answer<AlternativeCostResponse>(r, new[] { 0 }).OptionIndex, 0, "page");
    }

    private static void Proliferates()
    {
        var b = new Board();
        var mine = b.Add("devoted_retainer", 0).ObjectId;
        var theirs = b.Add("devoted_retainer", 1).ObjectId;
        var r = new ProliferateRequest(1, 0, 5, ImmutableArray.Create(mine, theirs), ImmutableArray.Create(0, 2), "Proliferate");
        var bot = Ask<ProliferateResponse>(NewBot(), b, r);
        Assert(bot.Permanents.SequenceEqual(new[] { mine }) && bot.Players.SequenceEqual(new[] { 2 }), "bot");
        var random = (ProliferateResponse)P6Random(r);
        Assert(random.Permanents.All(r.Permanents.Contains) && random.Players.All(r.Players.Contains), "random");
        var p = P6Prompt(r, b.View());
        Eq(p.GetProperty("options").GetArrayLength(), 4, "page options");
        var page = P6Answer<ProliferateResponse>(r, new[] { 1, 3 });
        Assert(page.Permanents.SequenceEqual(new[] { theirs }) && page.Players.SequenceEqual(new[] { 2 }), "page");
    }

    private static void AttackCostLastLife()
    {
        ManaPool none = P6Pool, white = new(1, 0, 0, 0, 0, 0, ImmutableArray<ManaPile>.Empty);
        AttackCostRequest Cost(int life, int sources) => new(1, 0, ImmutableArray<AttackAssignment>.Empty,
            new ManaCost(0, 0, 0, 0, 0, 0, 0, "{W/P}{W/P}{W/P}"), none, life,
            Enumerable.Range(0, sources).Select(i => new ManaSourceOption(5 + i, PriorityActionType.ActivateManaAbility, 0, null, white)).ToImmutableArray(),
            Enumerable.Range(0, sources).ToImmutableArray()) { Cancelable = true };

        Eq(AttackCosts.LifeCost(Cost(6, 2)), 2, "two symbols with mana, one with life");
        Eq(AttackCosts.LifeCost(Cost(6, 3)), 0, "all mana");
        Assert(AttackCosts.Answer(Cost(6, 0)) is CancelResponse, "6 life for 6: cancel");
        Assert(P6Random(Cost(6, 0)) is CancelResponse, "random");
        Assert(Ask<CancelResponse>(NewBot(), new Board(), Cost(6, 0)) != null, "bot");
        Assert(((AttackCostResponse)P6Random(Cost(7, 0))).Sources.IsEmpty, "7 life: paid as suggested");
    }

    private static void ModesGiftX()
    {
        var b = new Board();
        var modes = new ChooseModesRequest(1, 0, 5, -1, 1, 2, ImmutableArray.Create(
            new ModeOption(0, "a", false, "no target"), new ModeOption(1, "b", true, null), new ModeOption(2, "c", true, null))) { SpellObjectId = 5 };
        var gift = new GiftRequest(1, 0, 5, "card", ImmutableArray.Create(1, 3));
        var x = new ChooseXRequest(1, 0, 5, -1, 0, 3, new ManaCost(0, 0, 0, 0, 0, 0, 1), "Choose X") { SpellObjectId = 5 };
        for (ulong seed = 0; seed < 20; seed++)
        {
            var m = ((ChooseModesResponse)P6Random(modes, seed)).Modes;
            Assert(m.Length is 1 or 2 && m.All(i => i != 0) && m.Distinct().Count() == m.Length, "random modes");
            Assert(((GiftResponse)P6Random(gift, seed)).Opponent is null or 1 or 3, "random gift");
            Assert(((ChooseXResponse)P6Random(x, seed)).X is >= 0 and <= 3, "random X");
        }
        Assert(Ask<ChooseModesResponse>(NewBot(), b, modes).Modes.SequenceEqual(new[] { 1 }), "bot modes");
        Assert(Ask<GiftResponse>(NewBot(), b, gift).Opponent == null, "bot gift");
        Eq(Ask<ChooseXResponse>(NewBot(), b, x).X, 3, "bot X");
        Eq(P6Prompt(modes, b.View()).GetProperty("options").GetArrayLength(), 2, "page lists legal modes");
        Assert(P6Answer<ChooseModesResponse>(modes, new[] { 2 }).Modes.SequenceEqual(new[] { 2 }), "page mode");
        Assert(P6Answer<GiftResponse>(gift, new[] { 1 }).Opponent == 3 && P6Answer<GiftResponse>(gift, new[] { 2 }).Opponent == null, "page gift");
        Eq(P6Answer<ChooseXResponse>(x, new[] { 2 }).X, 2, "page X");
    }

    private static void FreeCasts()
    {
        var b = new Board();
        var r = new FreeCastRequest(1, 0, 7, ImmutableArray.Create(new FreeCastOption(901, "plains", 1), new FreeCastOption(902, "plains", 4)));
        var bot = NewBot();
        Eq(Ask<FreeCastResponse>(bot, b, r).OptionIndex, 1, "highest mana value first");
        Eq(Ask<FreeCastResponse>(bot, b, r).OptionIndex, 0, "after a cancel, the other");
        Assert(Ask<FreeCastResponse>(bot, b, r).OptionIndex == null, "then nothing");
        for (ulong seed = 0; seed < 20; seed++) Assert(((FreeCastResponse)P6Random(r, seed)).OptionIndex is null or 0 or 1, "random");
        Eq(P6Prompt(r, b.View()).GetProperty("options").GetArrayLength(), 3, "page options");
        Assert(P6Answer<FreeCastResponse>(r, new[] { 0 }).OptionIndex == 0 && P6Answer<FreeCastResponse>(r, new[] { 2 }).OptionIndex == null, "page");
    }

    private static void Convoke()
    {
        var b = new Board();
        var creature = b.Add("devoted_retainer", 0).ObjectId;
        var r = new ManaSourcesRequest(1, 0, new ManaCost(0, 0, 0, 0, 0, 0, 1), P6Pool, ImmutableArray<ManaSourceOption>.Empty,
            ImmutableArray<int>.Empty, null, null, null)
        { Convoke = ImmutableArray.Create(new ConvokeOption(creature, null)), SuggestedConvoke = ImmutableArray.Create(0) };
        Assert(((ManaSourcesResponse)P6Random(r)).Convoke!.Value.SequenceEqual(new[] { 0 }), "random");
        Assert(Ask<ManaSourcesResponse>(NewBot(), b, r).Convoke!.Value.SequenceEqual(new[] { 0 }), "bot");
        var p = P6Prompt(r, b.View());
        Eq(p.GetProperty("options").GetArrayLength(), 1, "page option");
        Eq(p.GetProperty("suggested").GetArrayLength(), 1, "page's Tap for me");
        var page = P6Answer<ManaSourcesResponse>(r, new[] { 0 });
        Assert(page.Chosen.IsEmpty && page.Convoke!.Value.SequenceEqual(new[] { 0 }), "page");
    }

    private static void LookGroups()
    {
        // Card 1 fits both groups, card 2 only the first: both groups can still be filled.
        var groups = ImmutableArray.Create(ImmutableArray.Create(1, 2), ImmutableArray.Create(1));
        Assert(CastRequests.FromGroups(groups, 2).SequenceEqual(new[] { 2, 1 }), "one for each group");
        var r = new LibraryLookRequest(1, 0, 5, 2, ImmutableArray.Create(1, 2), ImmutableArray.Create(1, 2), 2, false, "Look")
        { CardDefinitions = ImmutableArray.Create("plains", "plains"), Groups = groups };
        Eq(Ask<LibraryLookResponse>(NewBot(), new Board(), r).Take.Length, 2, "bot");
    }

    private static LibraryLookRequest MustTake() => new(1, 0, 5, 1, ImmutableArray.Create(901, 902), ImmutableArray.Create(901), 1, false, "Look")
    { CardDefinitions = ImmutableArray.Create("plains", "plains"), Least = 1, Destinations = ImmutableArray.Create("hand", "battlefield") };

    private static void LookLeast()
    {
        var r = MustTake();
        Eq(P6Prompt(r, new Board().View()).GetProperty("least").GetInt32(), 1, "least");
        Eq(Ask<LibraryLookResponse>(NewBot(), new Board(), r).Take.Length, 1, "bot takes");
    }

    private static void LookDestinations()
    {
        var r = MustTake();
        Eq(P6Prompt(r, new Board().View()).GetProperty("destinations").GetArrayLength(), 2, "places offered");
        var hand = P6Answer<LibraryLookResponse>(r, new[] { 0, 2 }, Array.Empty<int[]>());
        Assert(hand.Take.SequenceEqual(new[] { 901 }) && hand.Destination == "hand", "into the hand");
        var field = P6Answer<LibraryLookResponse>(r, new[] { 0, 3 }, Array.Empty<int[]>());
        Assert(field.Take.SequenceEqual(new[] { 901 }) && field.Destination == "battlefield", "onto the battlefield");
    }
}
