using System.Collections.Immutable;
using MtgEngine;
using MtgPlay;

namespace MtgPlay.Tests;

/// <summary>Bot v1 and commander damage (CR 903.10a; docs/BOT_V1.md §20).</summary>
public static partial class Program
{
    private static void BotCommanderDamageTests()
    {
        Test("bot-v1 §21: asked for a creature type as a permanent enters, it names one it has", OwnCreatureType);
        Test("bot-v1 §20 commander damage: two commanders are counted apart: 10 and 10 taken is no lethal, no chump; 18 from the smaller one is chumped before the bigger attacker (903.10a)", CommanderChump);
        Test("bot-v1 §20 commander damage: a blocker is given up to a commander that nears 21, not to one that has dealt nothing", CommanderGiveUp);
        Test("bot-v1 §20 commander damage: removal takes the commander near 21 over a dearer creature; its own commander attacks the player it can finish", CommanderRemovalAndFinish);
    }

    private static void OwnCreatureType()
    {
        var b = new Board { Seat = 3, Active = 3 };
        b.Add("wrathful_red_dragon", 3);
        b.AddHand("wrathful_red_dragon");
        var r = Ask<EntryChoiceResponse>(NewBot(), b, new EntryChoiceRequest(1, 3, 7003, "heralds_horn", "creatureType",
            ImmutableArray.Create("Advisor", "Dragon", "Dwarf"), false, "Choose a creature type."));
        Assert(r.Choice == "Dragon", "named " + r.Choice);
    }

    private static void CommanderChump()
    {
        var b = new Board { Active = 1 };
        var one = b.Add("devoted_retainer", 1, power: 3, toughness: 9, key: 2, attacking: 0);
        var two = b.Add("devoted_retainer", 1, power: 3, toughness: 9, key: 9, attacking: 0);
        var mine = b.Add("devoted_retainer", 0, power: 1, toughness: 1);
        b.Taken[(0, 2)] = 10;
        b.Taken[(0, 9)] = 10;
        var bot = NewBot();
        var r = Ask<DeclareBlockersResponse>(bot, b, Blockers(b, 1, new[] { one, two }, mine), new StubPreview(b));
        Assert(!bot.LastCombat.LethalWithoutBlocks, "10 and 10 were added together");
        Assert(bot.LastCombat.Chumps.Count == 0, "chumped though neither commander reaches 21");

        var b2 = new Board { Active = 1 };
        var small = b2.Add("devoted_retainer", 1, power: 3, toughness: 9, key: 2, attacking: 0);
        var big = b2.Add("samurai_enforcers", 1, power: 8, toughness: 8, attacking: 0);
        var chump = b2.Add("devoted_retainer", 0, power: 1, toughness: 1);
        b2.Taken[(0, 2)] = 18;
        var bot2 = NewBot();
        var r2 = Ask<DeclareBlockersResponse>(bot2, b2, Blockers(b2, 1, new[] { small, big }, chump), new StubPreview(b2));
        Assert(bot2.LastCombat.LethalWithoutBlocks, "21 from one commander is not seen as a loss");
        Assert(r2.Assignments.Length == 1 && r2.Assignments[0].AttackerId == small.ObjectId, "the commander that reaches 21 is not chumped");
    }

    private static void CommanderGiveUp()
    {
        ImmutableArray<BlockAssignment> Blocks(int taken)
        {
            var b = new Board { Active = 1 };
            var cmd = b.Add("devoted_retainer", 1, power: 4, toughness: 6, key: 2, attacking: 0);
            var mine = b.Add("devoted_retainer", 0, power: 1, toughness: 1);
            if (taken > 0) b.Taken[(0, 2)] = taken;
            return Ask<DeclareBlockersResponse>(NewBot(), b, Blockers(b, 1, new[] { cmd }, mine), new StubPreview(b)).Assignments;
        }
        Assert(Blocks(0).Length == 0, "a blocker given up to a commander that has dealt nothing");
        Assert(Blocks(12).Length == 1, "no blocker for a commander going to 16");
    }

    private static void CommanderRemovalAndFinish()
    {
        int Removed(int taken)
        {
            var b = new Board { Seat = 3, Active = 0, Step = TurnStep.CombatDamage };
            var dragon = b.Add("wrathful_red_dragon", 3);
            var cmd = b.Add("frodo_determined_hero", 1, power: 4, commander: true);
            var dear = b.Add("samurai_enforcers", 2, power: 4);
            b.Add("swiftfoot_boots", 2, attachedTo: dear.ObjectId);
            if (taken > 0) b.Taken[(3, 2)] = taken;
            var t = Ask<AbilityTargetsResponse>(NewBot(), b, new AbilityTargetsRequest(1, 3, dragon.ObjectId, -1, "",
                ImmutableArray.Create(Opt(dear), Opt(cmd)), 4));
            return t.Targets[0].Id == cmd.ObjectId ? 1 : t.Targets[0].Id == dear.ObjectId ? 2 : 0;
        }
        Assert(Removed(0) == 2, "the dearer creature is the bigger threat while the commander has dealt nothing");
        Assert(Removed(15) == 1, "the commander going to 19 does not rank higher");

        var a = new Board();
        var mine = a.Add("devoted_retainer", 0, power: 3, toughness: 3, key: 1);
        a.Add("samurai_enforcers", 1, power: 2, toughness: 2, tapped: true);   // seat 1 is first: the most power
        a.Taken[(2, 1)] = 19;
        a.Taken[(3, 7)] = 20;   // another commander's damage does not help bot v1's finish seat 3
        var r = Ask<DeclareAttackersResponse>(NewBot(), a, Attackers(a, mine), new StubPreview(a));
        Assert(r.Assignments.Length == 1 && r.Assignments[0].DefenderPlayerIndex == 2, "not the player the commander can finish");
    }
}

public static partial class Program
{
    /// <summary>The attacker is a commander whose hit would take that defender to 21 (§20).</summary>
    private static bool CommanderFinishes(PlayerView v, AttackAssignment x)
    {
        var p = v.Battlefield.First(b => b.ObjectId == x.AttackerId);
        if (p.CommanderKey is not int key) return false;
        int hit = Math.Max(0, p.Power ?? 0) * (p.Keywords.Contains("double_strike") ? 2 : 1);
        return v.Seats[x.DefenderPlayerIndex].CommanderDamageTaken.Where(d => d.CommanderKey == key).Sum(d => d.Amount) + hit >= 21;
    }
}
