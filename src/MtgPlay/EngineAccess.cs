using System.Collections.Immutable;
using MtgEngine;

namespace MtgPlay;

/// <summary>
/// P2: the ONLY file in mtg-play that touches GameState. An agent gets its pending request from the runner and,
/// through this adapter, a few reads of what its own seat could see at a real table. When the engine ships its
/// player surface (PlayerView), this file is what changes.
///
/// Reads it offers (all public information or the seat's own):
///  - the seat's own mana pool;
///  - the cost of a cast the seat is offered (Costs.CastTotal / Costs.SpellTotal), and whether that card needs targets;
///  - whether any permanent on the battlefield has ward (random-1's ward guard);
///  - how many targets a card definition requires (card text: random-1's ChooseCopyTargets);
///  - whether a creature on the battlefield has menace (random-1's menace retry on blocks).
/// </summary>
public sealed class EngineAccess
{
    private readonly GameEngine _engine;
    public int Seat { get; }

    public EngineAccess(GameEngine engine, int seat)
    {
        _engine = engine;
        Seat = seat;
    }

    private GameState State => _engine.State;

    private CardDefinition? Def(string? id) => id != null && Cards.TryGet(id, out var d) ? d : null;
    private CardDatabase Cards => _engine.Cards;

    public ManaPool OwnPool() => State.GetPlayer(Seat).Mana;

    private CardDefinition? CastDefinition(AvailableAction a)
    {
        var obj = State.TryGetObject(a.CardObjectId);
        string? defId = obj?.DefinitionId ?? a.DefinitionId;
        var def = Def(defId);
        if (def == null) return null;
        return a.Type == PriorityActionType.CastAdventure ? Def(def.AdventureId) : def;
    }

    /// <summary>The total cost of an offered cast, or null if this adapter cannot price it.</summary>
    public ManaCost? CastCost(AvailableAction a)
    {
        if (a.Type == PriorityActionType.CastSpell)
            return Costs.CastTotal(State, Cards, Seat, a.CardObjectId);
        if (a.Type == PriorityActionType.CastAdventure)
        {
            var adv = CastDefinition(a);
            if (adv == null) return null;
            return Costs.SpellTotal(State, Cards, Seat, adv, ImmutableArray<Target>.Empty, null);
        }
        return null;
    }

    /// <summary>Whether the seat's own pool pays the offered cast's total cost (unpriceable → false).</summary>
    public bool CanPay(AvailableAction a)
    {
        var cost = CastCost(a);
        return cost != null && OwnPool().CanPay(cost);
    }

    public bool CastNeedsTargets(AvailableAction a) => CastDefinition(a)?.NeedsTargets ?? false;

    private static bool HasKeyword(CardDefinition def, string kw) =>
        // Printed keywords only. GrantedKeywords is what a grant-keyword spell gives to OTHER creatures until end of turn,
        // not what this card has. Effective keywords come with PlayerView.Keywords in the 0.3.32 re-pin.
        def.Keywords?.Any(k => string.Equals(k, kw, StringComparison.OrdinalIgnoreCase)) ?? false;

    /// <summary>Any permanent on the battlefield whose definition carries a ward cost or the ward keyword.</summary>
    public bool AnyWardOnBattlefield()
    {
        foreach (int id in State.Battlefield)
        {
            var o = State.TryGetObject(id);
            var def = o == null ? null : Def(o.DefinitionId);
            if (def == null) continue;
            if ((def.WardCost != null && !def.WardCost.IsZero) || HasKeyword(def, Keywords.Ward)) return true;
        }
        return false;
    }

    /// <summary>Whether a battlefield creature's definition (printed or granted keywords) has menace.</summary>
    public bool HasMenace(int objectId)
    {
        var o = State.TryGetObject(objectId);
        var def = o == null ? null : Def(o.DefinitionId);
        return def != null && HasKeyword(def, Keywords.Menace);
    }

    public int TargetsRequired(string definitionId) =>
        Def(definitionId)?.TargetsRequired ?? 0;

    // ---- Runner-side reads (not agent-visible). Kept here so this stays the only file touching GameState. ----

    public static bool IsGameOver(GameEngine e) => e.State.IsGameOver;
    public static int TurnNumber(GameEngine e) => e.State.TurnNumber;

    /// <summary>The outcome of the single rebuild-from-log: P4's verdict and the seats' life totals.</summary>
    public readonly record struct ReplayOutcome(bool Ok, int[] Life);

    /// <summary>
    /// P4: rebuild the game from the log ONCE and compare it with the engine's final state. A rebuild that throws is a
    /// replay failure too (Ok false, which fails the run), never swallowed as a pass. Life is that of the rebuilt state
    /// (damage changes life without a LifeChangedEvent); when the rebuild throws it falls back to the engine's own
    /// final state, which only happens on a failing run.
    /// </summary>
    public static ReplayOutcome Replay(GameEngine e, IReadOnlyList<GameEvent> log)
    {
        GameState rebuilt;
        try { rebuilt = GameEngine.RebuildFromLog(log); }
        catch (Exception) { return new ReplayOutcome(false, e.State.Players.Select(p => p.Life).ToArray()); }
        return new ReplayOutcome(GameSerialization.StatesEqual(rebuilt, e.State), rebuilt.Players.Select(p => p.Life).ToArray());
    }

    /// <summary>For tests: per seat (life, hasLost or hasLeft) of the engine's final state.</summary>
    public static (int life, bool out_)[] FinalSeats(GameEngine e) =>
        e.State.Players.Select(p => (p.Life, p.HasLost || p.HasLeft)).ToArray();
}
