using MtgEngine;

namespace MtgPlay;

/// <summary>What bot-hard needs of bot v1's core: to start, or drop, a plan for an action it chose itself. bot v1's own
/// choices never pass through here.</summary>
public sealed partial class BotV1Core
{
    /// <summary>The first answer towards <paramref name="a"/>, offered by the request the core last decided.</summary>
    internal PriorityActionResponse Commit(AvailableAction a, PriorityActionRequest r)
    {
        Abandon();
        Chosen = a;
        if (a.Type == PriorityActionType.Pass) return Pass(r);
        if (a.Type == PriorityActionType.ActivateAbility && IsEquip(a) && BestCreatureFor(a.CardObjectId) is { } host)
            _equipTarget[a.CardObjectId] = host.ObjectId;
        if (a.Payable || a.ManaPlan.IsDefaultOrEmpty) return Submit(r, a.Type, a.CardObjectId, a.AbilityIndex);
        foreach (var st in a.ManaPlan) _plan.Enqueue((st.Type, st.ObjectId, st.AbilityIndex, st.Choice));
        _plan.Enqueue((a.Type, a.CardObjectId, a.AbilityIndex, null));
        _window = (_view.TurnNumber, _view.Step);
        return Next(r);
    }

    internal void Abandon()
    {
        _plan.Clear();
        _choicePending = false;
        _pendingChoice = null;
    }
}
