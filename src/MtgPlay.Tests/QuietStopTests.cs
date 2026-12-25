using System.Collections.Immutable;
using MtgEngine;
using MtgPlay.Ui;

namespace MtgPlay.Tests;

/// <summary>"Only stop when something is happening" (play 0.6.0): which priorities the page stops at.</summary>
public static partial class Program
{
    private static void QuietStopTests()
    {
        Test("0.6.0 quiet: a castable instant alone (Flawless Maneuver) stops nowhere but an opponent's end step", QuietInstant);
        Test("0.6.0 quiet: each stop: opponent's spell or ability, combat after blocks, sorcery-speed main phase, mana floating", QuietStops);
        Test("0.6.0 quiet: the page only passes, the setting starts off and both settings are remembered", QuietPage);
    }

    private static CardFactsView QuietFacts(string def, string type, params string[] keywords) =>
        new(def, def, null, 3, ImmutableArray.Create(type), ImmutableArray<string>.Empty, ImmutableArray<string>.Empty, null, null,
            keywords.ToImmutableArray(), null, "");

    private static CardFactsView? Quiet(string def) => def switch
    {
        "maneuver" => QuietFacts(def, "Instant"),
        "ambusher" => QuietFacts(def, "Creature", "flash"),
        "bear" => QuietFacts(def, "Creature"),
        "walker" => QuietFacts(def, "Planeswalker"),
        _ => null,
    };

    private static bool Stops(Board b, params AvailableAction[] acts) => Prompts.SomethingHappening(Prio(b, acts), b.View(), Quiet);

    private static StackItemView OnStack(int controller) =>
        new(1, StackItemKind.Spell, "bear", controller, null, ImmutableArray<Target>.Empty, false, false, null);

    private static void QuietInstant()
    {
        var maneuver = Act(PriorityActionType.CastSpell, 900, "maneuver");
        var ambusher = Act(PriorityActionType.CastSpell, 901, "ambusher");
        foreach (var active in new[] { 0, 1 })
            foreach (var step in new[] { TurnStep.Upkeep, TurnStep.Draw, TurnStep.Main1, TurnStep.BeginningOfCombat,
                TurnStep.DeclareAttackers, TurnStep.DeclareBlockers, TurnStep.CombatDamage, TurnStep.EndOfCombat, TurnStep.Main2, TurnStep.End })
            {
                var b = new Board { Active = active, Step = step };
                bool want = active == 1 && step == TurnStep.End;
                Eq(Stops(b, maneuver, ambusher), want, $"player {active} {step}");
                Assert(!Stops(b), $"nothing offered: player {active} {step}");
            }
    }

    private static void QuietStops()
    {
        // An opponent's spell or ability on the stack; the seat's own is not a stop.
        var b = new Board { Active = 1, Step = TurnStep.Upkeep };
        b.Stack.Add(OnStack(0));
        Assert(!Stops(b), "own spell");
        b.Stack.Add(OnStack(2));
        Assert(Stops(b), "opponent's spell");

        // Own main phase, empty stack: a land, a creature, an equip, a planeswalker's ability; only if it can be paid.
        b = new Board { Active = 0, Step = TurnStep.Main2 };
        Assert(Stops(b, Act(PriorityActionType.PlayLand, 900, "plains")), "land drop");
        Assert(Stops(b, Act(PriorityActionType.CastSpell, 900, "bear")), "creature");
        Assert(Stops(b, Act(PriorityActionType.ActivateAbility, 900, "sword") with { Sentence = "Equip {2}" }), "equip");
        var walker = b.Add("devoted_retainer", 0).ObjectId;
        b.Field[0] = b.Field[0] with { Types = ImmutableArray.Create("Planeswalker") };
        Assert(Stops(b, Act(PriorityActionType.ActivateAbility, walker, "walker") with { Sentence = "+1: Draw a card." }), "planeswalker");
        Assert(!Stops(b, Act(PriorityActionType.ActivateAbility, 901, "bastion") with { Sentence = "{4}, {T}: Proliferate." }), "an instant-speed ability");
        Assert(!Stops(b, Act(PriorityActionType.CastSpell, 900, "bear", affordable: false)), "not affordable");
        b.Stack.Add(OnStack(0));
        Assert(!Stops(b, Act(PriorityActionType.CastSpell, 900, "bear")), "own spell still on the stack");

        // Combat, from the declare blockers step: attacked, attacking or blocking. Not before blocks.
        foreach (var (controller, attacking) in new[] { (1, (int?)0), (0, (int?)1) })
        {
            b = new Board { Active = controller, Step = TurnStep.DeclareBlockers };
            b.Add("devoted_retainer", controller, attacking: attacking);
            Assert(Stops(b), $"combat, attacker of player {controller}");
            b.Step = TurnStep.FirstStrikeDamage;
            Assert(Stops(b), "first strike");
            b.Step = TurnStep.DeclareAttackers;
            Assert(!Stops(b), "before blocks");
        }
        b = new Board { Active = 1, Step = TurnStep.DeclareBlockers };
        b.Add("devoted_retainer", 0);
        b.Field[0] = b.Field[0] with { BlockingAttackers = ImmutableArray.Create(77) };
        Assert(Stops(b), "blocking");
        b = new Board { Active = 1, Step = TurnStep.DeclareBlockers };
        b.Add("devoted_retainer", 1, attacking: 2);
        Assert(!Stops(b), "other players' combat");

        // Mana already tapped is not thrown away by passing.
        var v = new Board { Active = 1, Step = TurnStep.Upkeep }.View();
        v = v with { Self = v.Self with { ManaPool = new ManaPool(1, 0, 0, 0, 0, 0, ImmutableArray<ManaPile>.Empty) } };
        Assert(Prompts.SomethingHappening(Prio(new Board()), v, Quiet), "mana floating");
    }

    private static void QuietPage()
    {
        string js = File.ReadAllText(Path.Combine(Root, "src", "MtgPlay.Ui", "wwwroot", "app.js"));
        Assert(js.Contains("localStorage.getItem(\"onlyHappening\") === \"on\""), "starts off, remembered");
        Assert(js.Contains("localStorage.setItem(\"onlyHappening\""), "saved");
        Assert(js.Contains("(autoPass && p.nothingToDo) || (onlyHappening && p.quiet && !note)") && js.Contains("p.kind === \"PriorityActionRequest\" && (("),
            "only priority requests are passed");
        Assert(js.Contains("o.action === \"Pass\""), "and only with Pass");
        var p = P6Prompt(Prio(new Board { Active = 1, Step = TurnStep.Upkeep }), new Board { Active = 1, Step = TurnStep.Upkeep }.View());
        Assert(p.GetProperty("quiet").GetBoolean(), "the server says quiet");
    }
}
