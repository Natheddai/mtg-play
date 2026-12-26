using System.Collections.Immutable;
using MtgEngine;
using MtgPlay.Ui;

namespace MtgPlay.Tests;

/// <summary>Play 0.9.0: the monarch, sneak and new targets (PlayerApi 1.32.0-1.33.0, engine 0.3.79). Constructed requests.</summary>
public static partial class Program
{
    private static void CrownStackTests()
    {
        Test("0.9.0 new targets: every agent answers legally, also with fewer options than targets", NewTargetsAgents);
        Test("0.9.0 new targets: bot v1 keeps them all unless a removal aims at its own things", NewTargetsBot);
        Test("0.9.0 new targets: the page shows the present targets, keeps them all or changes one", NewTargetsPage);
        Test("0.9.0 sneak: every agent answers the cost and the return questions, the bot returns the monarch's attacker", SneakQuestions);
    }

    private static ChooseCopyTargetsRequest Retarget(Board b, string def, out int mine, out int theirs, out int other)
    {
        mine = b.Add("devoted_retainer", 0).ObjectId;
        theirs = b.Add("devoted_retainer", 1).ObjectId;
        other = b.Add("devoted_retainer", 2).ObjectId;
        var options = ImmutableArray.Create(new TargetOption(TargetType.Permanent, theirs, "devoted_retainer", null));
        var now = ImmutableArray.Create(new Target(TargetType.Permanent, mine), new Target(TargetType.Permanent, other));
        return new ChooseCopyTargetsRequest(1, 0, 3, def, options) { Original = true, Current = now };
    }

    private static void NewTargetsAgents()
    {
        var b = new Board();
        var r = Retarget(b, "beast_within", out _, out int theirs, out _);
        bool changed = false;
        for (ulong seed = 0; seed < 60; seed++)
            foreach (var a in EveryAgent(b, r, seed))
            {
                var t = ((ChooseCopyTargetsResponse)a).Targets;
                if (t.IsEmpty) continue;
                Eq(t.Length, 2, "one for each present target");
                for (int i = 0; i < t.Length; i++)
                    Assert(t[i] == r.Current!.Value[i] || t[i] == new Target(TargetType.Permanent, theirs), "kept or an option");
                changed |= !t.SequenceEqual(r.Current!.Value);
            }
        Assert(changed, "some seed changes a target");
    }

    private static void NewTargetsBot()
    {
        var b = new Board();
        var r = Retarget(b, "beast_within", out int mine, out int theirs, out int other);
        var moved = Ask<ChooseCopyTargetsResponse>(NewBot(), b, r).Targets;
        Assert(moved.SequenceEqual(new[] { new Target(TargetType.Permanent, theirs), new Target(TargetType.Permanent, other) }),
            "its own creature (" + mine + ") is taken off the removal: " + string.Join(",", moved));
        var harmless = new Board();
        var keep = Retarget(harmless, "devoted_retainer", out _, out _, out _);
        Assert(Ask<ChooseCopyTargetsResponse>(NewBot(), harmless, keep).Targets.IsEmpty, "not removal: keeps all");
    }

    private static void NewTargetsPage()
    {
        var b = new Board();
        var r = Retarget(b, "beast_within", out _, out int theirs, out int other);
        var p = P6Prompt(r, b.View());
        Eq(p.GetProperty("mode").GetString(), "retarget", "mode");
        Assert(p.GetProperty("original").GetBoolean(), "asks for the thing itself");
        Eq(p.GetProperty("current").GetArrayLength(), 2, "present targets");
        Eq(p.GetProperty("options").GetArrayLength(), 1, "options");
        Assert(P6Answer<ChooseCopyTargetsResponse>(r, Array.Empty<int>()).Targets.IsEmpty, "keep them all");
        var one = P6Answer<ChooseCopyTargetsResponse>(r, Array.Empty<int>(), new[] { new[] { 1, 0 } }).Targets;
        Assert(one.SequenceEqual(new[] { r.Current!.Value[0], new Target(TargetType.Permanent, theirs) }), "one changed, one kept (" + other + ")");
        Assert(Prompts.Answer(r, 1, Array.Empty<int>(), new[] { new[] { 2, 0 } }, out _) == null, "no such place");
        Assert(Prompts.Answer(r, 1, Array.Empty<int>(), new[] { new[] { 0, 0 }, new[] { 1, 0 } }, out _) == null, "one option twice");
    }

    private static void SneakQuestions()
    {
        var b = new Board { Step = TurnStep.DeclareBlockers, Monarch = 2 };
        var a1 = b.Add("devoted_retainer", 0, attacking: 1).ObjectId;
        var a2 = b.Add("devoted_retainer", 0, attacking: 2).ObjectId;
        var back = new AbilityCostChoiceRequest(1, 0, 5, 0, "return", 1,
            ImmutableArray.Create(ImmutableArray.Create(a1), ImmutableArray.Create(a2)));
        var leo = b.AddHand("leonardo_sewer_samurai");
        var cost = new AlternativeCostRequest(1, 0, leo, 0, ImmutableArray.Create(
            new AlternativeCostOption("printed", ManaCost.Parse("{3}{W}{W}"), true, null),
            new AlternativeCostOption("sneak", ManaCost.Parse("{2}{W}{W}"), true, null)));
        for (ulong seed = 0; seed < 20; seed++)
        {
            foreach (var a in EveryAgent(b, back, seed))
                Assert(((AbilityCostChoiceResponse)a).OptionIndex is 0 or 1, "return");
            foreach (var a in EveryAgent(b, cost, seed))
                Assert(((AlternativeCostResponse)a).OptionIndex is 0 or 1, "cost");
        }
        Eq(Ask<AbilityCostChoiceResponse>(NewBot(), b, back).OptionIndex, 1, "the attacker on the monarch goes back");
        Eq(Ask<AlternativeCostResponse>(NewBot(), b, cost).OptionIndex, 1, "a small attacker: sneak");
        Eq(P6Prompt(cost, b.View()).GetProperty("options")[1].GetProperty("label").GetString(),
            "Sneak: pay {2}{W}{W} and return an unblocked attacker", "page label");
    }
}
