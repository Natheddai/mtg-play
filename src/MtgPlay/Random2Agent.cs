using MtgEngine;

namespace MtgPlay;

/// <summary>
/// random-2 (ruling PLAY-2026-12-05-slice3 §4): random-1's table, except for priority, where it taps lands for a spell
/// through the engine's mana plan instead of hoping mana is already floating. Bot v1's yardstick.
///
/// Priority candidates, in the engine's listed order:
///  - every CastSpell and CastAdventure with Affordable (which includes the payable ones), except, while any permanent
///    on the battlefield has a ward cost, casts (as random-1);
///  - every ActivateAbility with Affordable and not Payable (one that needs a mana plan);
///  - PlayLand;
///  - never ActivateManaAbility: random-2 taps mana only through a plan.
/// The engine also offers mana abilities as ActivateAbility (Sol Ring, Arcane Signet, Command Tower, Clifftop Retreat,
/// Hedron Archive, Commander's Sphere in the pinned decks), and player surface 1.0.0 has no flag that says which
/// ones are. A mana ability costs no mana, so it is always Payable: taking an ActivateAbility only when it needs a plan
/// keeps every mana ability out. The price: a free non-mana activation (Arid Mesa's fetch, Commander's Sphere's
/// sacrifice) and one the floating pool already pays are not candidates either. Finding for the engine (a flag on
/// AvailableAction); with it, those come back in a new version.
/// Draws: as random-1 (none when no non-Pass candidate; else Chance(35) → Pass; else NextInt(candidates)).
///
/// Following a plan: if the chosen action is Affordable and not Payable, it submits each ManaPlan step in order
/// (answering the step's ManaChoiceRequest with the step's Choice), then the action: no other choice and no draws in
/// between. The plan is dropped when any other request comes, or a priority request of another turn or step. A step or
/// action the engine rejects is a P5 rejection like any other (no follow-up).
/// 1.1.0 (ruling PLAY-2026-12-12-repin-0.3.39 §2): a ManaChoiceRequest that lists Combinations (PlayerApi 1.2.0) is not
/// answered from a plan step's colour: the table draws once over the combinations, as random-1; the rest of the plan is
/// kept. An EntryChoiceRequest is answered by the table (one draw over Options, plus "none" when AllowNone).
/// 1.2.0 (ruling PLAY-2026-12-12-repin-0.3.39 §6 item 4): as random-1 1.2.0, a refused target is followed by the other
/// options in random order, then a CancelResponse; a target without a ward cost is preferred. A plan can now include a
/// Treasure (PlayerApi 1.4.0: ManaStep.Sacrifices), followed like any other step. A step or the action that the next
/// priority request no longer offers (a step triggered something: a Treasure's sacrifice put a trigger on the stack, so a
/// sorcery-speed Equip is gone) is not submitted: the plan is dropped and the request answered fresh (found in
/// verification, random-2 seed 3; outside the ruling's text, for the build review).
/// </summary>
public sealed class Random2Agent : RandomTable
{
    public const string AgentName = "random-2";
    public override string Name => AgentName;
    public override string Version => "1.10.0";

    // The plan being followed: the remaining priority actions (steps, then the chosen action), the step whose mana
    // choice may come next, and the priority window (turn, step) it belongs to.
    private readonly Queue<(PriorityActionType Type, int ObjectId, int AbilityIndex, ManaColor? Choice)> _plan = new();
    private ManaColor? _pendingChoice;
    private bool _choicePending;
    private (int Turn, TurnStep Step) _window;

    /// <summary>For tests: whether a plan is being followed.</summary>
    public bool FollowingPlan => _plan.Count > 0 || _choicePending;

    private void Drop()
    {
        _plan.Clear();
        _choicePending = false;
        _pendingChoice = null;
    }

    protected override DecisionResponse? Intercept(DecisionRequest request, AgentContext ctx)
    {
        if (!FollowingPlan) return null;
        if (request is ManaChoiceRequest mc && _choicePending)
        {
            _choicePending = false;
            if (mc.Options.IsDefaultOrEmpty && mc.Combinations is { IsDefault: false })
            {
                // PlayerApi 1.2.0: a set of combinations. A plan step names one colour, never a combination, so the
                // table draws (as random-1); the rest of the plan is kept.
                _pendingChoice = null;
                return null;
            }
            if (_pendingChoice is not ManaColor c)
                throw new AgentFailure($"random-2: mana choice asked for plan step {mc.SourceObjectId}/{mc.AbilityIndex}, which names no colour");
            int idx = mc.Options.IndexOf(c);
            if (idx < 0)
                throw new AgentFailure($"random-2: plan colour {c} is not an option of the mana choice for {mc.SourceObjectId}/{mc.AbilityIndex}");
            _pendingChoice = null;
            return new ManaChoiceResponse(mc.RequestId, mc.PlayerIndex, idx);
        }
        _choicePending = false;
        _pendingChoice = null;
        if (request is PriorityActionRequest pr && _plan.Count > 0)
        {
            var v = ctx.Me.View();
            if ((v.TurnNumber, v.Step) == _window)
            {
                // 0.1.12: a step can trigger something (PlayerApi §4: a plan is not promised to stay valid), e.g. a
                // Treasure's sacrifice puts a trigger on the stack and a sorcery-speed Equip is no longer offered. The
                // next step or action is submitted only while the request still offers it; otherwise the plan is
                // dropped and this request is answered fresh by the table.
                var s = _plan.Peek();
                if (pr.Available.Any(a => a.Type == s.Type && a.CardObjectId == s.ObjectId && a.AbilityIndex == s.AbilityIndex))
                    return Next(pr);
            }
        }
        Drop();
        return null;
    }

    private PriorityActionResponse Next(PriorityActionRequest r)
    {
        var s = _plan.Dequeue();
        if (s.Type is PriorityActionType.ActivateManaAbility or PriorityActionType.ActivateAbility && _plan.Count > 0)
        {
            // A mana step (the last queue entry is the chosen action itself).
            _choicePending = true;
            _pendingChoice = s.Choice;
        }
        return Submit(r, s.Type, s.ObjectId, s.AbilityIndex);
    }

    protected override DecisionResponse Priority(PriorityActionRequest r, AgentContext ctx)
    {
        bool? ward = null;
        var cands = new List<AvailableAction>();
        foreach (var a in r.Available)
        {
            switch (a.Type)
            {
                case PriorityActionType.Pass:
                case PriorityActionType.ActivateManaAbility:
                    continue;
                case PriorityActionType.ActivateAbility:
                    if (!a.Affordable || a.Payable) continue;
                    break;
                case PriorityActionType.CastSpell:
                case PriorityActionType.CastAdventure:
                    if (!a.Affordable) continue;
                    if (ward ??= SeatReads.AnyWard(ctx.Me.View())) continue;
                    break;
            }
            cands.Add(a);
        }

        var pick = Draw(cands, ctx.Rng);
        if (pick == null) return PassResponse(r);
        if (pick.Payable || pick.ManaPlan.IsDefaultOrEmpty)
            return Submit(r, pick.Type, pick.CardObjectId, pick.AbilityIndex);

        // Affordable, not payable: follow the plan, then the action.
        foreach (var st in pick.ManaPlan) _plan.Enqueue((st.Type, st.ObjectId, st.AbilityIndex, st.Choice));
        _plan.Enqueue((pick.Type, pick.CardObjectId, pick.AbilityIndex, null));
        var v = ctx.Me.View();
        _window = (v.TurnNumber, v.Step);
        return Next(r);
    }
}
