using System.Globalization;
using System.Collections.Immutable;
using System.Text.Json;
using MtgEngine;

namespace MtgPlay.Ui;

/// <summary>
/// The human seat's pending request as the page sees it, and the page's answer back (ruling PLAY-2026-12-05-ui-slice1
/// §4). Every request becomes a list of options in the request's own order; the page answers with option indices
/// (and, for attacks and blocks, the index of the defender or attacker within that option's list). The answer built
/// here is exactly one of the request's listed options; the engine judges it. No rules logic: counts, costs and
/// legality are the engine's (a wrong count is the engine's rejection, shown to the user).
///
/// Modes: "choice" (one option), "select" (several, min..max as the request states them), "order" (every option, in
/// the chosen order), "attack" and "block" (pairs), "sources" (mana sources to tap while paying, PlayerApi 1.1.0: any
/// set, at most one option per permanent, or the engine's suggestion), "unsupported" (a kind with no form: the page
/// offers Concede).
/// Reads only the request and the seat's own view (P2): the same rule as <see cref="HumanSeatView"/>.
/// </summary>
public static class Prompts
{
    /// <summary>The kinds with a page form. Anything else is "unsupported" (shown by name, with Concede).</summary>
    public static readonly ImmutableArray<string> Supported = ImmutableArray.Create(
        nameof(MulliganRequest), nameof(BottomCardsRequest), nameof(DiscardRequest), nameof(PriorityActionRequest),
        nameof(TargetSelectionRequest), nameof(AbilityTargetsRequest), nameof(ChooseCopyTargetsRequest),
        nameof(ManaPaymentRequest), nameof(AbilityCostChoiceRequest), nameof(AbilityManaPaymentRequest),
        nameof(ManaChoiceRequest), nameof(TriggerOrderRequest), nameof(ReplacementOrderRequest),
        nameof(OrderBlockersRequest), nameof(OptionalEffectRequest), nameof(CommanderZoneChoiceRequest),
        nameof(SearchLibraryRequest), nameof(ArrangeLibraryTopRequest), nameof(AssignFoundCardsRequest),
        nameof(DeclareAttackersRequest), nameof(DeclareBlockersRequest), nameof(ManaSourcesRequest),
        nameof(EntryChoiceRequest), nameof(ScryRequest), nameof(AttackCostRequest), nameof(ChooseSourceRequest),
        nameof(ChooseObjectsRequest), nameof(LibraryLookRequest), nameof(ChooseWordRequest),
        nameof(AlternativeCostRequest), nameof(ProliferateRequest), nameof(ChooseModesRequest), nameof(GiftRequest),
        nameof(ChooseXRequest), nameof(FreeCastRequest), nameof(ChooseManaMixRequest), nameof(LoopAnswerRequest));

    public static string ModeOf(DecisionRequest r) => r switch
    {
        MulliganRequest or PriorityActionRequest or ManaPaymentRequest or AbilityCostChoiceRequest
            or AbilityManaPaymentRequest or ManaChoiceRequest or OptionalEffectRequest or CommanderZoneChoiceRequest
            or EntryChoiceRequest or ChooseWordRequest or AlternativeCostRequest or GiftRequest or ChooseXRequest
            or FreeCastRequest => "choice",
        // New targets place by place (PlayerApi 1.33.0): the present targets are given.
        ChooseCopyTargetsRequest { Current: not null } => "retarget",
        BottomCardsRequest or DiscardRequest or TargetSelectionRequest or AbilityTargetsRequest
            or ChooseCopyTargetsRequest or SearchLibraryRequest or ChooseSourceRequest or ChooseObjectsRequest or ProliferateRequest
            or ChooseModesRequest => "select",
        TriggerOrderRequest or ReplacementOrderRequest or OrderBlockersRequest or ArrangeLibraryTopRequest
            or AssignFoundCardsRequest => "order",
        ChooseManaMixRequest => "mix",
        DeclareAttackersRequest => "attack",
        DeclareBlockersRequest => "block",
        ManaSourcesRequest or AttackCostRequest => "sources",
        ScryRequest => "scry",
        LoopAnswerRequest => "loop",
        LibraryLookRequest => "look",
        _ => "unsupported",
    };

    /// <summary>The seat's own declare blockers step with an unblocked attacker of its own (702.190a).</summary>
    private static bool IsSneakWindow(PlayerView v, int seat) => v.Step == TurnStep.DeclareBlockers && v.ActivePlayer == seat
        && v.Battlefield.Any(a => a.Controller == seat && a.AttackingPlayer != null
            && !v.Battlefield.Any(b => !b.BlockingAttackers.IsDefaultOrEmpty && b.BlockingAttackers.Contains(a.ObjectId)));

    /// <summary>§4b: the search's heading, from how many cards may be taken.</summary>
    public static string SearchHeading(int min, int max)
    {
        static string Card(int n) => n == 1 ? "card" : "cards";
        string N(int n) => n.ToString(CultureInfo.InvariantCulture);
        string take = min == max ? "take " + N(max) + " " + Card(max)
            : min == 0 ? "take up to " + N(max) + " " + Card(max)
            : "take " + N(min) + " to " + N(max) + " cards";
        return "Search your library: " + take + (min == 0 ? ". You may take none." : "");
    }

    /// <summary>
    /// Auto-pass (play 0.1.5, the user's playtest ask 2026-12-10): true when the only things the engine offers besides
    /// Pass are mana abilities, or actions the engine itself marks neither payable nor affordable. No rules logic: it
    /// reads only the engine's own flags. The page passes for the user when this is true and auto-pass is on.
    /// 0.1.12 (engine 0.3.40): Affordable counts a Treasure. Known limit (engine O-50): a spell a target could make
    /// cheaper may read not affordable and is then passed over.
    /// </summary>
    public static bool NothingToDo(PriorityActionRequest r) =>
        !r.Available.Any(a => a.Type != PriorityActionType.Pass && !IsManaAbility(a) && (a.Payable || a.Affordable));

    /// <summary>
    /// 0.6.0, "Only stop when something is happening" (the user's playtest of 0.5.0): whether this priority is one the
    /// page stops at with that setting on. It stops: with mana in the pool; with an opponent's spell or ability on the
    /// stack; in the declare blockers or first-strike damage step while the seat is attacked or has a creature
    /// attacking or blocking; in its own main phase with an empty stack when something it can pay for needs sorcery
    /// speed (a land drop counts); at an opponent's end step when it can pay for something. The page only ever passes.
    /// </summary>
    public static bool SomethingHappening(PriorityActionRequest r, PlayerView v, Func<string, CardFactsView?>? factsOf)
    {
        int me = r.PlayerIndex;
        if (v.Self.ManaPool.Total > 0 || v.Stack.Any(s => s.Controller != me)) return true;
        var can = r.Available.Where(a => a.Type != PriorityActionType.Pass && !IsManaAbility(a) && (a.Payable || a.Affordable)).ToList();
        if (v.Step is TurnStep.DeclareBlockers or TurnStep.FirstStrikeDamage && v.Battlefield.Any(p => p.AttackingPlayer == me
                || (p.Controller == me && (p.AttackingPlayer != null || !p.BlockingAttackers.IsDefaultOrEmpty))))
            return true;
        // 508.1: attackers are declared at the seat or its planeswalkers and it can still answer (The Wandering Emperor).
        if (v.Step == TurnStep.DeclareAttackers && can.Count > 0 && v.ActivePlayer != me && v.Battlefield.Any(p => p.AttackingPlayer == me))
            return true;
        if (v.ActivePlayer == me && v.Step is TurnStep.Main1 or TurnStep.Main2)
            return v.Stack.IsEmpty && can.Any(a => NeedsSorceryTiming(a, v, factsOf));
        return v.ActivePlayer != me && v.Step == TurnStep.End && can.Count > 0;
    }

    /// <summary>Whether an offer is one the seat could not take at instant speed: a land, a spell that is not an instant
    /// and has no flash, an equip or "only as a sorcery" ability, or a planeswalker's. Unknown facts count as yes, so
    /// that the page stops rather than passes.</summary>
    private static bool NeedsSorceryTiming(AvailableAction a, PlayerView v, Func<string, CardFactsView?>? factsOf)
    {
        var f = factsOf?.Invoke(a.DefinitionId);
        switch (a.Type)
        {
            case PriorityActionType.PlayLand:
                return true;
            case PriorityActionType.CastSpell:
            case PriorityActionType.CastAdventure:
                if (a.Type == PriorityActionType.CastAdventure && f?.AdventureId is { } half) f = factsOf?.Invoke(half);
                return f == null || !(f.Types.Contains("Instant") || f.Keywords.Any(k => k.Equals("flash", StringComparison.OrdinalIgnoreCase)));
            default:
                if (a.Sentence is { } s && (s.StartsWith("Equip", StringComparison.Ordinal) || s.Contains("only as a sorcery", StringComparison.OrdinalIgnoreCase)))
                    return true;
                // A planeswalker's loyalty ability (606.3), and a Class's next level (717.2b).
                return v.Battlefield.Any(p => p.ObjectId == a.CardObjectId && (p.Types.Contains("Planeswalker") || p.Subtypes.Contains("Class")));
        }
    }

    /// <summary>0.2.1 (PlayerApi 1.5.0, HANDOFF O-8 closed): a mana ability by the engine's own test (605.1a,
    /// <c>AvailableAction.IsManaAbility</c>), replacing 0.1.11's reading of the sentence ("&lt;cost&gt;: Add …").</summary>
    public static bool IsManaAbility(AvailableAction a) =>
        a.Type == PriorityActionType.ActivateManaAbility || a.IsManaAbility;

    /// <summary>How many targets a spell's request without Min and Max asks for. The request does not say whether the
    /// card is being cast as its Adventure, so both counts bound it. No card facts: the old open range.</summary>
    private static (int Min, int Max) SpellTargets(CardFactsView? f, int options)
    {
        var counts = new[] { f?.TargetsRequired ?? 0, f?.AdventureTargetsRequired ?? 0 }.Where(n => n > 0).ToArray();
        return counts.Length == 0 ? (1, options) : (counts.Min(), counts.Max());
    }

    /// <summary>
    /// What "Skip until my turn" must stop at on this priority pass (rulings PLAY-2026-12-31-screen-b-crowds, 4, and
    /// PLAY-2027-01-01-screen-c-lands-and-mana, 5): each stack item that targets the seat, its permanent or its spell, or
    /// that hits all of its creatures or permanents (PlayerApi 1.38.0, §4zg), with why. The page stops once for each item.
    /// Every other question stops it in the page.
    /// </summary>
    public static List<(int StackId, string Why)> SkipStops(PriorityActionRequest r, PlayerView v)
    {
        int me = r.PlayerIndex;
        var stops = new List<(int, string)>();
        bool Mine(Target t) => (t.Type == TargetType.Player && t.Id == me)
            || (t.Type is not (TargetType.Player or TargetType.StackItem) && v.Battlefield.Any(p => p.ObjectId == t.Id && p.Controller == me))
            || (t.Type == TargetType.StackItem && v.Stack.Any(x => x.StackId == t.Id && x.Controller == me));
        bool Names(ImmutableArray<int>? seats) => seats is { IsDefault: false } all && all.Contains(me);
        foreach (var s in v.Stack)
        {
            if (!s.Targets.IsDefault && s.Targets.Any(Mine)) stops.Add((s.StackId, "you or something of yours is targeted"));
            else if (Names(s.HitsAllCreaturesOf)) stops.Add((s.StackId, "something on the stack would hit all your creatures"));
            else if (Names(s.HitsAllPermanentsOf)) stops.Add((s.StackId, "something on the stack would hit all your permanents"));
        }
        return stops;
    }

    public static void Write(Utf8JsonWriter w, DecisionRequest r, PlayerView v, SortedSet<string> defs, Func<string, string?>? nameOf = null,
        Func<string, CardFactsView?>? factsOf = null)
    {
        string mode = ModeOf(r);
        w.WriteStartObject();
        w.WriteNumber("requestId", r.RequestId);
        w.WriteString("kind", r.GetType().Name);
        w.WriteString("mode", mode);
        // PlayerApi 1.4.0 (CR 734.1, engine D75): true only while a cast or activation is staged; the page then shows
        // Back, which sends a CancelResponse (Cancel below). Never serialized by the engine: false when read back.
        w.WriteBoolean("cancelable", r.Cancelable);
        int? min = null, max = null;
        w.WriteStartArray("options");
        switch (r)
        {
            case MulliganRequest m:
                Opt(w, 0, "Keep this hand");
                Opt(w, 1, "Mulligan");
                break;
            case BottomCardsRequest b:
                HandOptions(w, b.HandCardIds, v, defs); min = max = b.CountToBottom;
                break;
            case DiscardRequest d:
                HandOptions(w, d.HandCardIds, v, defs); min = max = d.CountToDiscard;
                break;
            case PriorityActionRequest p:
                for (int i = 0; i < p.Available.Length; i++)
                {
                    var a = p.Available[i];
                    w.WriteStartObject();
                    w.WriteNumber("i", i);
                    w.WriteString("action", a.Type.ToString());
                    if (a.Type != PriorityActionType.Pass)
                    {
                        defs.Add(a.DefinitionId);
                        w.WriteNumber("oid", a.CardObjectId);
                        w.WriteString("def", a.DefinitionId);
                        w.WriteNumber("ability", a.AbilityIndex);
                        w.WriteBoolean("payable", a.Payable);
                        w.WriteBoolean("affordable", a.Affordable);
                        if (a.LoyaltyChange is int change) w.WriteNumber("loyaltyChange", change);
                        // PlayerApi 1.3.0: the engine's sentence for an ability (never serialized; null when read back).
                        if (a.Sentence != null) w.WriteString("sentence", a.Sentence);
                        // §4b: an ability used from your own hand (Channel, cycling) is labelled so on the page.
                        if (a.Type == PriorityActionType.ActivateAbility) w.WriteBoolean("fromHand", v.Self.Hand.Any(c => c.ObjectId == a.CardObjectId));
                        // Sneak: with one unblocked attacker nothing more is asked, so the offer says what it does.
                        if (a.Type == PriorityActionType.CastSpell && IsSneakWindow(v, p.PlayerIndex)
                                && BotV1Core.HasSneak(factsOf?.Invoke(a.DefinitionId)))
                            w.WriteBoolean("sneak", true);
                        w.WriteStartArray("plan");
                        if (!a.ManaPlan.IsDefault)
                            foreach (var s in a.ManaPlan)
                            {
                                w.WriteStartObject();
                                w.WriteString("action", s.Type.ToString());
                                w.WriteNumber("oid", s.ObjectId);
                                w.WriteNumber("ability", s.AbilityIndex);
                                if (s.Choice is ManaColor c) w.WriteString("choice", c.ToString()); else w.WriteNull("choice");
                                w.WriteBoolean("sacrifices", s.Sacrifices);   // 1.4.0: a Treasure in the plan
                                w.WriteEndObject();
                            }
                        w.WriteEndArray();
                    }
                    w.WriteEndObject();
                }
                break;
            case TargetSelectionRequest t:
                defs.Add(t.DefinitionId);
                TargetOptions(w, t.Options);
                // PLAYER_API 1.8.0: both null means exactly the spell's TargetsRequired.
                (min, max) = t.Min == null && t.Max == null ? SpellTargets(factsOf?.Invoke(t.DefinitionId), t.Options.Length)
                    : (t.Min ?? 1, t.Max ?? t.Options.Length);
                break;
            case AbilityTargetsRequest t:
                TargetOptions(w, t.Options); min = t.Min ?? 1; max = t.Max ?? 1;   // both null: exactly one (PLAYER_API)
                break;
            case ChooseCopyTargetsRequest t:
                defs.Add(t.CopiedDefinitionId);
                TargetOptions(w, t.Options); min = 0; max = t.Current?.Length ?? t.Options.Length;
                break;
            case ManaPaymentRequest m:
                defs.Add(m.DefinitionId);
                Opt(w, 0, "Pay " + HumanSeatView.CostText(m.Cost) + " automatically");
                if (m.Cost.HasPhyrexian)   // 107.4f, 1.6.0
                {
                    Opt(w, 1, "Pay with mana for each Phyrexian symbol");
                    Opt(w, 2, "Pay with 2 life for each Phyrexian symbol");
                }
                break;
            case AbilityCostChoiceRequest c:
                for (int i = 0; i < c.Options.Length; i++)
                {
                    w.WriteStartObject();
                    w.WriteNumber("i", i);
                    w.WriteStartArray("cards");
                    foreach (var id in c.Options[i]) WriteCard(w, id, v, defs);
                    w.WriteEndArray();
                    w.WriteEndObject();
                }
                break;
            case AbilityManaPaymentRequest a:
                for (int i = 0; i < a.Options.Length; i++)
                {
                    var o = a.Options[i];
                    Opt(w, i, AllocationText(o, a.Cost));
                }
                break;
            case ManaChoiceRequest m when IsCombinations(m):
                // PlayerApi 1.2.0: mana in set combinations; OptionIndex picks one combination.
                for (int i = 0; i < m.Combinations!.Value.Length; i++)
                {
                    w.WriteStartObject();
                    w.WriteNumber("i", i);
                    w.WriteString("label", ColorsText(m.Combinations.Value[i]));
                    w.WriteEndObject();
                }
                break;
            case ManaChoiceRequest m:
                for (int i = 0; i < m.Options.Length; i++)
                {
                    w.WriteStartObject();
                    w.WriteNumber("i", i);
                    w.WriteString("label", m.Options[i].ToString());
                    w.WriteString("color", m.Options[i].ToString());
                    w.WriteEndObject();
                }
                break;
            case EntryChoiceRequest e:
                // PlayerApi 1.2.0 (614.12a): a reveal names a hand card of yours, a copy a permanent, a type or a colour
                // a word. "None" last when AllowNone.
                defs.Add(e.DefinitionId);
                for (int i = 0; i < e.Options.Length; i++)
                {
                    w.WriteStartObject();
                    w.WriteNumber("i", i);
                    string opt = e.Options[i];
                    string? def = null;
                    if (e.EntryKind is "reveal" or "copy" or "enchant" && int.TryParse(opt, NumberStyles.Integer, CultureInfo.InvariantCulture, out int oid))
                    {
                        w.WriteNumber("oid", oid);
                        def = e.EntryKind == "reveal"
                            ? v.Self.Hand.FirstOrDefault(h => h.ObjectId == oid)?.DefinitionId
                            : v.Battlefield.FirstOrDefault(b => b.ObjectId == oid)?.DefinitionId;
                    }
                    if (def != null) { defs.Add(def); w.WriteString("def", def); }
                    else w.WriteString("label", opt);
                    w.WriteEndObject();
                }
                if (e.AllowNone) Opt(w, e.Options.Length, "None");
                break;
            case TriggerOrderRequest t:
                for (int i = 0; i < t.TriggerIds.Length; i++) OrderOption(w, i, $"Trigger {i + 1}", t.Items);
                break;
            case LoopAnswerRequest la:
                for (int i = 0; i < la.Places.Length; i++) Opt(w, i, la.Places[i].Text);
                break;
            case ReplacementOrderRequest rr:
                for (int i = 0; i < rr.CandidateReplacementIds.Length; i++) OrderOption(w, i, $"Replacement {i + 1}", rr.Items);
                break;
            case ChooseManaMixRequest mix:
                for (int i = 0; i < mix.Colors.Length; i++) Opt(w, i, mix.Colors[i].ToString());
                break;
            case OrderBlockersRequest ob:
                foreach (var (id, i) in ob.BlockerIds.Select((x, i) => (x, i))) PermanentOption(w, i, id, v, defs);
                break;
            case OptionalEffectRequest:
                Opt(w, 0, "Yes");
                Opt(w, 1, "No");
                break;
            case CommanderZoneChoiceRequest:
                Opt(w, 0, "Put it in the command zone");
                Opt(w, 1, "Leave it where it is going");
                break;
            case SearchLibraryRequest s:
                // PlayerApi 1.3.0: each eligible card's definition from CardDefinitions (same order as Cards). P2: these
                // names reach only this seat's pending prompt (and the card facts the prompt names), never the log.
                for (int i = 0; i < s.Eligible.Length; i++)
                {
                    w.WriteStartObject();
                    w.WriteNumber("i", i);
                    w.WriteNumber("oid", s.Eligible[i]);
                    string? def = DefOf(s.Cards, s.CardDefinitions, s.Eligible[i]);
                    if (def != null) { defs.Add(def); w.WriteString("def", def); }
                    else w.WriteString("label", "Card " + (i + 1).ToString(CultureInfo.InvariantCulture));   // read back from a log
                    w.WriteEndObject();
                }
                max = Math.Min(s.Max, s.Eligible.Length);
                min = Math.Min(Math.Max(s.Min, 0), max.Value);
                break;
            case ArrangeLibraryTopRequest a:
                FoundCards(w, a.Cards, a.CardDefinitions, defs);
                break;
            case AssignFoundCardsRequest a:
                FoundCards(w, a.Cards, a.CardDefinitions, defs);
                break;
            case DeclareAttackersRequest da:
                for (int i = 0; i < da.LegalAttackers.Length; i++)
                {
                    var a = da.LegalAttackers[i];
                    w.WriteStartObject();
                    w.WriteNumber("i", i);
                    w.WriteNumber("oid", a.CreatureId);
                    w.WriteString("label", a.Label);
                    w.WriteStartArray("players");
                    if (!a.CanAttackPlayerIndices.IsDefault) foreach (var p in a.CanAttackPlayerIndices) w.WriteNumberValue(p);
                    w.WriteEndArray();
                    // 508.1b (1.28.0): planeswalkers it may attack instead; the page's second number counts on past the players.
                    if (a.Planeswalkers is { IsDefaultOrEmpty: false } walkers)
                    {
                        w.WriteStartArray("planeswalkers");
                        foreach (var pw in walkers)
                        {
                            w.WriteStartObject();
                            w.WriteNumber("oid", pw.ObjectId);
                            w.WriteNumber("defender", pw.Defender);
                            if (pw.Cost is { } cost && !cost.IsZero) w.WriteString("cost", HumanSeatView.CostText(cost));
                            if (pw.MaxAttackers is int most) w.WriteNumber("maxAttackers", most);
                            w.WriteEndObject();
                        }
                        w.WriteEndArray();
                    }
                    if (a.MustAttack is { IsDefaultOrEmpty: false }) w.WriteBoolean("mustAttack", true);
                    w.WriteEndObject();
                }
                break;
            case ManaSourcesRequest or AttackCostRequest:
                // PlayerApi 1.1.0 (CR 601.2g, 605.3a; ruling PLAY-2026-12-10-repin-0.3.34 §2): one option per way of
                // using a source; the page glows each source and toggles it (one option per permanent). An attack cost
                // (1.6.0, 508.1h-j) is paid the same way.
                var sources = r is ManaSourcesRequest s0 ? s0.Options : ((AttackCostRequest)r).Options;
                for (int i = 0; i < sources.Length; i++)
                {
                    var o = sources[i];
                    w.WriteStartObject();
                    w.WriteNumber("i", i);
                    w.WriteNumber("oid", o.ObjectId);
                    var perm = v.Battlefield.FirstOrDefault(x => x.ObjectId == o.ObjectId);
                    if (perm != null) { defs.Add(perm.DefinitionId); w.WriteString("def", perm.DefinitionId); }
                    w.WriteString("makes", PoolText(o.Produced, nameOf));
                    // 1.4.0: a source used by sacrificing it (a Treasure); the page says "Sacrifice Treasure: add {W}".
                    w.WriteBoolean("sacrifices", o.Sacrifices);
                    HumanSeatView.WritePool(w, "produced", o.Produced);
                    w.WriteEndObject();
                }
                // Convoke and improvise (§4n): one more option per creature or artifact that may be tapped instead.
                if (r is ManaSourcesRequest { Convoke: { } convoke })
                    for (int i = 0; i < convoke.Length; i++)
                    {
                        var perm = v.Battlefield.FirstOrDefault(x => x.ObjectId == convoke[i].ObjectId);
                        w.WriteStartObject();
                        w.WriteNumber("i", sources.Length + i);
                        w.WriteNumber("oid", convoke[i].ObjectId);
                        if (perm != null) { defs.Add(perm.DefinitionId); w.WriteString("def", perm.DefinitionId); }
                        w.WriteString("makes", "tap to help pay " + (convoke[i].Pays is { } c ? Letter(c) : "{1}"));
                        w.WriteBoolean("sacrifices", false);
                        w.WriteStartObject("produced"); w.WriteEndObject();
                        w.WriteEndObject();
                    }
                break;
            case ScryRequest sc:
                FoundCards(w, sc.Cards, sc.CardDefinitions, defs);
                break;
            case LibraryLookRequest ll:
                FoundCards(w, ll.Cards, ll.CardDefinitions, defs);
                break;
            case ChooseModesRequest cm:
                // Only the legal modes are offered; "i" is the place in the printed list, as PickModes reads it.
                for (int i = 0; i < cm.Options.Length; i++)
                    if (cm.Options[i].Legal) Opt(w, i, cm.Options[i].Sentence);
                min = cm.Least; max = cm.Most;
                break;
            case GiftRequest g:
                for (int i = 0; i < g.Opponents.Length; i++)
                {
                    w.WriteStartObject();
                    w.WriteNumber("i", i);
                    w.WriteNumber("player", g.Opponents[i]);   // the page names that player's deck
                    w.WriteString("label", "Promise the gift to player " + (g.Opponents[i] + 1).ToString(CultureInfo.InvariantCulture));
                    w.WriteEndObject();
                }
                Opt(w, g.Opponents.Length, "No gift");
                break;
            case ChooseXRequest cx:
                for (int x = cx.Least; x <= cx.Most; x++) Opt(w, x - cx.Least, "X = " + x.ToString(CultureInfo.InvariantCulture));
                break;
            case FreeCastRequest fc:
                for (int i = 0; i < fc.Options.Length; i++)
                {
                    var o = fc.Options[i];
                    defs.Add(o.DefinitionId);
                    w.WriteStartObject();
                    w.WriteNumber("i", i);
                    w.WriteString("def", o.DefinitionId);
                    if (o.Land) w.WriteBoolean("land", true);
                    w.WriteEndObject();
                }
                Opt(w, fc.Options.Length, fc.Options.Length > 0 && fc.Options.All(o => o.Land) ? "Play nothing" : "Cast nothing");
                break;
            case ChooseWordRequest cw:
                for (int i = 0; i < cw.Options.Length; i++) Opt(w, i, cw.Options[i]);
                break;
            case AlternativeCostRequest alt:
                for (int i = 0; i < alt.Options.Length; i++)
                {
                    var o = alt.Options[i];
                    w.WriteStartObject();
                    w.WriteNumber("i", i);
                    w.WriteString("label", o.Kind switch
                    {
                        "free" => "Pay nothing",
                        "sneak" => "Sneak: pay " + HumanSeatView.CostText(o.Cost) + " and return an unblocked attacker",
                        "overload" => "Overload (each instead of target): pay " + HumanSeatView.CostText(o.Cost),
                        "flashback" => "Flashback: pay " + HumanSeatView.CostText(o.Cost),
                        _ => "Pay " + HumanSeatView.CostText(o.Cost),
                    });
                    w.WriteBoolean("affordable", o.Affordable);
                    if (o.PermittedBy is int by && v.Battlefield.FirstOrDefault(x => x.ObjectId == by) is { } perm)
                    { defs.Add(perm.DefinitionId); w.WriteString("def", perm.DefinitionId); }
                    w.WriteEndObject();
                }
                break;
            case ProliferateRequest pf:
                for (int i = 0; i < pf.Permanents.Length; i++) ObjectOption(w, i, pf.Permanents[i], v, defs);
                for (int k = 0; k < pf.Players.Length; k++)
                {
                    w.WriteStartObject();
                    w.WriteNumber("i", pf.Permanents.Length + k);
                    w.WritePropertyName("target");
                    HumanSeatView.WriteTarget(w, TargetType.Player, pf.Players[k], "");
                    w.WriteEndObject();
                }
                min = 0; max = pf.Permanents.Length + pf.Players.Length;
                break;
            case ChooseSourceRequest cs:
                for (int i = 0; i < cs.Options.Length; i++) ObjectOption(w, i, cs.Options[i], v, defs);
                min = max = 1;
                break;
            case ChooseObjectsRequest co:
                for (int i = 0; i < co.Options.Length; i++) ObjectOption(w, i, co.Options[i], v, defs);
                min = co.Min ?? co.Count;
                max = co.Count;
                break;
            case DeclareBlockersRequest db:
                for (int i = 0; i < db.LegalBlockers.Length; i++)
                {
                    var b = db.LegalBlockers[i];
                    w.WriteStartObject();
                    w.WriteNumber("i", i);
                    w.WriteNumber("oid", b.CreatureId);
                    w.WriteString("label", b.Label);
                    w.WriteStartArray("attackers");
                    if (!b.CanBlockAttackerIds.IsDefault)
                        foreach (var a in b.CanBlockAttackerIds) { w.WriteStartObject(); w.WriteNumber("oid", a); w.WriteEndObject(); }
                    w.WriteEndArray();
                    w.WriteEndObject();
                }
                break;
        }
        w.WriteEndArray();
        if (min is int mn) w.WriteNumber("min", mn); else w.WriteNull("min");
        if (max is int mx) w.WriteNumber("max", mx); else w.WriteNull("max");
        if (r is PriorityActionRequest pa)
        {
            // 733.2c: who stopped a repeating must do something before a pass is taken.
            if (pa.MustAct) w.WriteBoolean("mustAct", true);
            w.WriteBoolean("nothingToDo", NothingToDo(pa));
            w.WriteBoolean("quiet", !SomethingHappening(pa, v, factsOf));
            var stops = SkipStops(pa, v);
            if (stops.Count > 0)
            {
                w.WriteStartArray("skipStops");
                foreach (var (sid, why) in stops) { w.WriteStartObject(); w.WriteNumber("sid", sid); w.WriteString("why", why); w.WriteEndObject(); }
                w.WriteEndArray();
            }
        }

        // What the request is about, for the prompt line.
        switch (r)
        {
            case MulliganRequest m: w.WriteNumber("mulligansTaken", m.MulligansTaken); break;
            case TargetSelectionRequest t: w.WriteString("def", t.DefinitionId); w.WriteString("targetType", t.TargetType); break;
            case AbilityTargetsRequest t:
                w.WriteStartObject("source"); w.WriteNumber("oid", t.SourceObjectId); w.WriteEndObject();
                w.WriteString("description", t.Description);
                if (t.Sentence != null) w.WriteString("sentence", t.Sentence);   // 1.3.0: heads the prompt
                break;
            case ChooseCopyTargetsRequest t:
                w.WriteString("def", t.CopiedDefinitionId);
                w.WriteBoolean("original", t.Original);
                if (t.Current is { } now)
                {
                    w.WriteStartArray("current");
                    foreach (var x in now) HumanSeatView.WriteTarget(w, x.Type, x.Id, null);
                    w.WriteEndArray();
                }
                break;
            case ManaPaymentRequest m: w.WriteString("def", m.DefinitionId); w.WriteString("cost", HumanSeatView.CostText(m.Cost)); break;
            case AbilityCostChoiceRequest c:
                w.WriteStartObject("source"); w.WriteNumber("oid", c.SourceObjectId); w.WriteEndObject();
                w.WriteString("costKind", c.CostKind); w.WriteNumber("count", c.Count); break;
            case AbilityManaPaymentRequest a:
                w.WriteStartObject("source"); w.WriteNumber("oid", a.SourceObjectId); w.WriteEndObject();
                w.WriteString("cost", HumanSeatView.CostText(a.Cost)); break;
            case ManaChoiceRequest m:
                w.WriteStartObject("source"); w.WriteNumber("oid", m.SourceObjectId); w.WriteEndObject();
                w.WriteNumber("amount", m.Amount);
                w.WriteBoolean("combinations", IsCombinations(m)); break;
            case EntryChoiceRequest e:
                w.WriteNumber("entering", e.EntryObjectId);
                w.WriteString("def", e.DefinitionId);
                w.WriteString("entryKind", e.EntryKind);
                w.WriteString("description", e.Description);
                break;
            case TriggerOrderRequest t: w.WriteString("description", t.Description); break;
            case LoopAnswerRequest la:
                // 733.2b: who proposes what, as the engine's sentences; where this seat could stop it.
                w.WriteNumber("proposer", la.Proposer);
                w.WriteNumber("times", la.Times);
                // A stop must be earlier than one asked for before it: the last round it may name.
                w.WriteNumber("lastRound", la.End?.Round ?? la.Times);
                Steps(w, la.Steps);
                Changes(w, la.PerRound);
                break;
            case ReplacementOrderRequest rr: w.WriteString("description", rr.Description); break;
            case ChooseManaMixRequest mix: w.WriteNumber("amount", mix.Amount); break;
            case OrderBlockersRequest ob:
                w.WriteStartObject("attacker"); w.WriteNumber("oid", ob.AttackerId); w.WriteEndObject(); break;
            case OptionalEffectRequest o:
                w.WriteString("description", o.Description);
                if (o.ForPlayer is int against) w.WriteNumber("forPlayer", against);   // myriad, 702.116a
                if (o.Cost != null) w.WriteString("cost", HumanSeatView.CostText(o.Cost));   // "unless you pay", 118.12a
                break;
            case DiscardRequest d: if (d.Reason != null) w.WriteString("reason", d.Reason); break;
            // 508.1d (goad): the engine's fewest legal attacks, prefilled on the page.
            case DeclareAttackersRequest da:
                if (da.Suggested is { } suggestedAttacks)
                {
                    w.WriteStartArray("suggested");
                    foreach (var x in suggestedAttacks)
                    {
                        int k = 0;
                        while (da.LegalAttackers[k].CreatureId != x.AttackerId) k++;
                        w.WriteStartArray();
                        w.WriteNumberValue(k);
                        w.WriteNumberValue(TargetIndex(da.LegalAttackers[k], x));
                        w.WriteEndArray();
                    }
                    w.WriteEndArray();
                }
                if (da.MustAttackTogether is { } together)
                {
                    w.WriteStartObject("mustAttackTogether");
                    w.WriteNumber("count", together.Count);
                    w.WriteStartArray("creatures");
                    foreach (var c in together.Creatures) { w.WriteStartObject(); w.WriteNumber("oid", c); w.WriteEndObject(); }
                    w.WriteEndArray();
                    w.WriteEndObject();
                }
                break;
            case CommanderZoneChoiceRequest c:
                w.WriteStartObject("commander"); w.WriteNumber("oid", c.ObjectId); w.WriteEndObject();
                w.WriteString("rule", c.Rule); w.WriteString("description", c.Description); break;
            case SearchLibraryRequest s:
                w.WriteString("purpose", s.Purpose); w.WriteNumber("libraryOwner", s.LibraryOwner);
                w.WriteString("heading", SearchSentenceHeading(s.Sentence, min ?? 0, max ?? 0));
                w.WriteBoolean("mayTakeNone", (min ?? 0) == 0);
                w.WriteBoolean("named", s.Sentence != null);
                break;
            case AssignFoundCardsRequest a: HumanSeatView.WriteStrings(w, "slots", a.Slots); break;
            case AttackCostRequest ac:
                w.WriteString("cost", HumanSeatView.CostText(ac.Cost));
                HumanSeatView.WritePool(w, "pool", ac.Pool, defs);
                w.WriteString("poolText", PoolText(ac.Pool, nameOf));
                w.WriteStartArray("suggested");
                foreach (var i in ac.Suggested) w.WriteNumberValue(i);
                w.WriteEndArray();
                w.WriteBoolean("phyrexian", ac.Cost.HasPhyrexian);
                break;
            case ScryRequest sc: w.WriteString("sentence", sc.Description); break;
            case ChooseSourceRequest cs: w.WriteString("sentence", cs.Description); break;
            case ChooseObjectsRequest co:
                w.WriteString("sentence", co.Description);
                if (co.Ordered) w.WriteBoolean("ordered", true);   // 401.4: the order picked is the order put back
                if (co.ForPlayer is int keeper) w.WriteNumber("forPlayer", keeper);   // 1.29.0: what that player keeps
                break;
            case LibraryLookRequest ll:
                w.WriteString("sentence", ll.Description);
                w.WriteNumber("maxTake", ll.MaxTake);
                w.WriteBoolean("mayGraveyard", ll.MayGraveyard);
                w.WriteNumber("least", ll.Least);
                if (ll.FaceDown) w.WriteBoolean("faceDown", true);   // 702.75a, hideaway
                if (ll.Destinations is { } places && places.Length > 1)
                {
                    w.WriteStartArray("destinations");
                    foreach (var d in places) w.WriteStringValue(d);
                    w.WriteEndArray();
                }
                w.WriteStartArray("eligible");
                for (int i = 0; i < ll.Cards.Length; i++) if (ll.Eligible.Contains(ll.Cards[i])) w.WriteNumberValue(i);
                w.WriteEndArray();
                if (CardPicker.Rest(ll, CardPicker.SourceText(ll, v, factsOf)) is { } rest) w.WriteString("rest", rest);
                CardPicker.WriteGroups(w, ll, v, factsOf);
                break;
            case ChooseWordRequest cw: w.WriteString("sentence", cw.Description); w.WriteString("wordKind", cw.WordKind); break;
            case ProliferateRequest pf: w.WriteString("sentence", pf.Description); break;
            // §4t (1.25.0): with SourceStackId set, an ability is resolving and asks how much to pay for its source.
            case ChooseXRequest cx:
                w.WriteString("sentence", cx.Description);
                if (cx.SourceStackId is not null) { w.WriteStartObject("pays"); w.WriteNumber("oid", cx.SourceObjectId); w.WriteEndObject(); }
                break;
            case ManaSourcesRequest ms:
                w.WriteString("cost", HumanSeatView.CostText(ms.Cost));
                HumanSeatView.WritePool(w, "pool", ms.Pool, defs);
                w.WriteString("poolText", PoolText(ms.Pool, nameOf));
                w.WriteStartArray("suggested");
                foreach (var i in ms.Suggested) w.WriteNumberValue(i);
                if (ms.SuggestedConvoke is { } tapped) foreach (var i in tapped) w.WriteNumberValue(ms.Options.Length + i);
                w.WriteEndArray();
                if (ms.HandCardId is int hc)
                {
                    // A commander or an exiled card is cast from elsewhere: the command zone, exile and graveyards are public.
                    var c = v.Self.Hand.Concat(v.Seats.SelectMany(x => x.CommandZone)).Concat(v.Exile)
                        .Concat(v.Seats.SelectMany(x => x.Graveyard)).FirstOrDefault(h => h.ObjectId == hc);
                    if (c != null) { defs.Add(c.DefinitionId); w.WriteString("def", c.DefinitionId); }
                }
                if (ms.SourceObjectId is int so)
                {
                    w.WriteStartObject("source"); w.WriteNumber("oid", so); w.WriteEndObject();
                }
                break;
            case DeclareBlockersRequest db:
                w.WriteStartArray("attackers");
                foreach (var a in db.Attackers)
                {
                    w.WriteStartObject();
                    w.WriteNumber("oid", a.AttackerId);
                    w.WriteString("label", a.Label);
                    w.WriteNumber("attacking", a.AttackingPlayerIndex);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                // 509.1c (1.6.0): the required blocks and the engine's declaration that obeys them.
                if (db.MustObey > 0 && db.Suggested != null)
                {
                    w.WriteNumber("mustObey", db.MustObey);
                    w.WriteStartArray("suggested");
                    foreach (var b in db.Suggested.Value)
                    {
                        int k = 0;
                        while (db.LegalBlockers[k].CreatureId != b.BlockerId) k++;
                        w.WriteStartArray();
                        w.WriteNumberValue(k);
                        w.WriteNumberValue(db.LegalBlockers[k].CanBlockAttackerIds.IndexOf(b.AttackerId));
                        w.WriteEndArray();
                    }
                    w.WriteEndArray();
                }
                break;
        }
        w.WriteEndObject();
    }

    /// <summary>One half per hybrid symbol of <paramref name="cost"/>, in its order: for a Phyrexian symbol "P" (2
    /// life) or its colour, for any other hybrid its first half.</summary>
    public static ImmutableArray<string> HybridHalves(ManaCost cost, bool life) => cost.HybridSymbols.Select(s =>
    {
        var halves = s.Item1.Trim('{', '}').Split('/');
        return life && halves.Contains("P") ? "P" : halves[0];
    }).ToImmutableArray();

    /// <summary>Where an attack goes, as the page numbers it: the players, then the planeswalkers.</summary>
    private static int TargetIndex(AttackerOption o, AttackAssignment a)
    {
        if (a.PlaneswalkerId is not int walker) return o.CanAttackPlayerIndices.IndexOf(a.DefenderPlayerIndex);
        var walkers = o.Planeswalkers!.Value;
        int k = 0;
        while (walkers[k].ObjectId != walker) k++;
        return o.CanAttackPlayerIndices.Length + k;
    }

    private static void ObjectOption(Utf8JsonWriter w, int i, int id, PlayerView v, SortedSet<string> defs)
    {
        w.WriteStartObject();
        w.WriteNumber("i", i);
        w.WriteNumber("oid", id);
        var def = v.Battlefield.FirstOrDefault(x => x.ObjectId == id)?.DefinitionId
            ?? v.Seats.SelectMany(s => s.CommandZone).FirstOrDefault(c => c.ObjectId == id)?.DefinitionId;
        if (def != null) { defs.Add(def); w.WriteString("def", def); }
        w.WriteEndObject();
    }

    private static void Opt(Utf8JsonWriter w, int i, string label)
    {
        w.WriteStartObject();
        w.WriteNumber("i", i);
        w.WriteString("label", label);
        w.WriteEndObject();
    }

    private static void HandOptions(Utf8JsonWriter w, ImmutableArray<int> ids, PlayerView v, SortedSet<string> defs)
    {
        for (int i = 0; i < ids.Length; i++)
        {
            w.WriteStartObject();
            w.WriteNumber("i", i);
            w.WriteNumber("oid", ids[i]);
            var c = v.Self.Hand.FirstOrDefault(h => h.ObjectId == ids[i]);
            if (c != null) { defs.Add(c.DefinitionId); w.WriteString("def", c.DefinitionId); }
            w.WriteEndObject();
        }
    }

    /// <summary>A card a cost names: from your hand (a discard) or one of your permanents (a sacrifice, PlayerApi 1.8.0).</summary>
    private static void WriteCard(Utf8JsonWriter w, int id, PlayerView v, SortedSet<string> defs)
    {
        w.WriteStartObject();
        w.WriteNumber("oid", id);
        var def = v.Self.Hand.FirstOrDefault(h => h.ObjectId == id)?.DefinitionId
            ?? v.Battlefield.FirstOrDefault(b => b.ObjectId == id)?.DefinitionId;
        if (def != null) { defs.Add(def); w.WriteString("def", def); }
        w.WriteEndObject();
    }

    private static void PermanentOption(Utf8JsonWriter w, int i, int id, PlayerView v, SortedSet<string> defs)
    {
        w.WriteStartObject();
        w.WriteNumber("i", i);
        w.WriteNumber("oid", id);
        var p = v.Battlefield.FirstOrDefault(x => x.ObjectId == id);
        if (p != null) { defs.Add(p.DefinitionId); w.WriteString("def", p.DefinitionId); }
        w.WriteEndObject();
    }

    private static void TargetOptions(Utf8JsonWriter w, ImmutableArray<TargetOption> options)
    {
        for (int i = 0; i < options.Length; i++)
        {
            var o = options[i];
            w.WriteStartObject();
            w.WriteNumber("i", i);
            w.WritePropertyName("target");
            HumanSeatView.WriteTarget(w, o.Type, o.Id, o.Label);
            if (o.WardCost is ManaCost wc) w.WriteString("ward", HumanSeatView.CostText(wc)); else w.WriteNull("ward");
            w.WriteEndObject();
        }
    }

    /// <summary>
    /// A mana pool as symbols ({R}{R}{C}), "nothing" when empty; PlayerApi 1.2.0 tagged piles follow, each with where it
    /// came from (<paramref name="nameOf"/> names the source's definition; null leaves the definition id). Display only.
    /// </summary>
    public static string PoolText(ManaPool p, Func<string, string?>? nameOf = null)
    {
        var sb = new System.Text.StringBuilder();
        void P(int n, string c) { for (int i = 0; i < n; i++) sb.Append('{').Append(c).Append('}'); }
        P(p.White, "W"); P(p.Blue, "U"); P(p.Black, "B"); P(p.Red, "R"); P(p.Green, "G"); P(p.Colorless, "C");
        var piles = new List<string>();
        if (!p.Tagged.IsDefaultOrEmpty)
            foreach (var pile in p.Tagged) piles.Add(PileText(pile, nameOf));
        if (sb.Length == 0 && piles.Count == 0) return "nothing";
        if (piles.Count == 0) return sb.ToString();
        return (sb.Length == 0 ? "" : sb + ", ") + string.Join(", ", piles);
    }

    /// <summary>One tagged pile: "{R}{R} from Fíli and Kíli, restricted".</summary>
    public static string PileText(ManaPile pile, Func<string, string?>? nameOf)
    {
        string mana = string.Concat(Enumerable.Repeat("{" + Letter(pile.Color) + "}", pile.Count));
        string from = nameOf?.Invoke(pile.SourceDefinitionId) ?? pile.SourceDefinitionId;
        return mana + " from " + from + (pile.Restricted ? ", restricted" : "");
    }

    public static string Letter(ManaColor c) => c switch
    {
        ManaColor.White => "W", ManaColor.Blue => "U", ManaColor.Black => "B", ManaColor.Red => "R", ManaColor.Green => "G", _ => "C",
    };

    /// <summary>A combination of mana as symbols, in the engine's order: "{R}{W}".</summary>
    public static string ColorsText(ImmutableArray<ManaColor> cs) =>
        cs.IsDefaultOrEmpty ? "nothing" : string.Concat(cs.Select(c => "{" + Letter(c) + "}"));

    /// <summary>PlayerApi 1.2.0: a mana choice that lists combinations instead of colours.</summary>
    public static bool IsCombinations(ManaChoiceRequest m) =>
        m.Options.IsDefaultOrEmpty && m.Combinations is { IsDefault: false };

    /// <summary>
    /// An allocation's button. PlayerApi 1.2.0: ByRule (the engine pays by its default rule; all counts zero) is "Pay
    /// automatically", not "Pay nothing"; HybridAs names the half that pays each hybrid symbol of <paramref name="cost"/>,
    /// in the cost's order: "{R/W} paid with {R}".
    /// </summary>
    public static string AllocationText(ManaAllocation a, ManaCost? cost = null)
    {
        if (a.ByRule) return "Pay automatically";
        var parts = new List<string>();
        void P(int n, string c) { if (n > 0) parts.Add(string.Concat(Enumerable.Repeat("{" + c + "}", n))); }
        P(a.White, "W"); P(a.Blue, "U"); P(a.Black, "B"); P(a.Red, "R"); P(a.Green, "G"); P(a.Colorless, "C");
        string text = parts.Count == 0 ? "Pay nothing" : "Pay with " + string.Concat(parts);
        if (!a.HybridAs.IsDefaultOrEmpty)
        {
            var syms = cost?.HybridSymbols;
            var halves = new List<string>();
            for (int i = 0; i < a.HybridAs.Length; i++)
            {
                string half = Braced(a.HybridAs[i]);
                halves.Add(syms != null && i < syms.Count ? Braced(syms[i].Item1) + " paid with " + half : "hybrid paid with " + half);
            }
            text = (parts.Count == 0 ? "Pay" : text) + " (" + string.Join(", ", halves) + ")";
        }
        return text;
    }

    /// <summary>A symbol in braces, whether or not the engine wrote them: "R/W" and "{R/W}" both give "{R/W}".</summary>
    internal static string Braced(string sym) => sym.StartsWith('{') ? sym : "{" + sym + "}";

    /// <summary>
    /// The search prompt's heading (PlayerApi 1.3.0): the engine's sentence when it has one, followed by "You may take
    /// none." when none is required and the sentence does not already say "up to"; else §4b's own heading.
    /// </summary>
    public static string SearchSentenceHeading(string? sentence, int min, int max)
    {
        if (string.IsNullOrEmpty(sentence)) return SearchHeading(min, max);
        bool saysIt = sentence.Contains("up to", StringComparison.OrdinalIgnoreCase) || sentence.Contains("you may", StringComparison.OrdinalIgnoreCase);
        return min == 0 && !saysIt ? sentence.TrimEnd() + " You may take none." : sentence;
    }

    private static string? DefOf(ImmutableArray<int> cards, ImmutableArray<string> defs, int oid)
    {
        if (defs.IsDefaultOrEmpty || cards.IsDefault) return null;
        int k = cards.IndexOf(oid);
        return k >= 0 && k < defs.Length ? defs[k] : null;
    }

    /// <summary>Arrange and assign (1.3.0): each found card with its definition when the request names it.</summary>
    private static void FoundCards(Utf8JsonWriter w, ImmutableArray<int> cards, ImmutableArray<string> cardDefs, SortedSet<string> defs)
    {
        for (int i = 0; i < cards.Length; i++)
        {
            w.WriteStartObject();
            w.WriteNumber("i", i);
            w.WriteNumber("oid", cards[i]);
            string? def = !cardDefs.IsDefaultOrEmpty && i < cardDefs.Length ? cardDefs[i] : null;
            if (def != null) { defs.Add(def); w.WriteString("def", def); }
            w.WriteEndObject();
        }
    }

    // ------------------------------------------------------------------ answers

    /// <summary>
    /// Turns the page's answer (option indices) into the response the request lists. Returns null and an error when
    /// the answer does not name the pending request or names an option the request does not list (a page bug, never
    /// sent to the engine). Counts are not checked here: the engine decides, and its rejection is shown.
    /// </summary>
    /// <summary>
    /// The page's Back (PlayerApi 1.4.0, CR 734.1, engine D75): a CancelResponse to the pending request, only when the
    /// request is cancelable and is the one the page shows; otherwise null with the reason (never sent to the engine).
    /// </summary>
    public static DecisionResponse? Cancel(DecisionRequest r, int requestId, out string? error)
    {
        error = null;
        if (requestId != r.RequestId) { error = $"the page answered request {requestId}, but {r.RequestId} is pending"; return null; }
        if (!r.Cancelable) { error = $"{r.GetType().Name} {r.RequestId} cannot be backed out of"; return null; }
        return new CancelResponse(r.RequestId, r.PlayerIndex);
    }

    public static DecisionResponse? Answer(DecisionRequest r, int requestId, int[] pick, int[][] pairs, out string? error)
    {
        error = null;
        if (requestId != r.RequestId) { error = $"request {requestId} is not the pending request ({r.RequestId})"; return null; }
        int id = r.RequestId, p = r.PlayerIndex;
        string mode = ModeOf(r);
        int count = OptionCount(r);
        if (pick.Any(i => i < 0 || i >= count)) { error = "an index names no listed option"; return null; }
        if (pick.Distinct().Count() != pick.Length) { error = "an option is named twice"; return null; }
        if (r is LoopAnswerRequest loop)
        {
            // Nothing named accepts the loop; one pair (round, place) stops it there.
            if (pairs.Length == 0) return new LoopAnswerResponse(id, p);
            if (pairs.Length != 1 || pairs[0].Length != 2 || pairs[0][0] < 1 || pairs[0][0] > (loop.End?.Round ?? loop.Times)
                || pairs[0][1] < 0 || pairs[0][1] >= loop.Places.Length)
            { error = "a stop names a round of the loop and a listed place"; return null; }
            return new LoopAnswerResponse(id, p, pairs[0][0], loop.Places[pairs[0][1]].Place);
        }
        // §4zh: a proposal to repeat is a priority action the engine never lists: one pair (loop, times), no option.
        if (r is PriorityActionRequest && pick.Length == 0 && pairs.Length == 1 && pairs[0].Length == 2)
            return new PriorityActionResponse(id, p, PriorityActionType.ProposeLoop) { Loop = pairs[0][0], Times = pairs[0][1] };
        if (r is ChooseSourceRequest && pick.Length != 1) { error = "choose exactly one"; return null; }
        if (mode == "choice" && pick.Length != 1) { error = "choose exactly one option"; return null; }
        if (mode == "order" && pick.Length != count) { error = "order every option"; return null; }

        switch (r)
        {
            case MulliganRequest: return new MulliganResponse(id, p, pick[0] == 0);
            case BottomCardsRequest b: return new BottomCardsResponse(id, p, pick.Select(i => b.HandCardIds[i]).ToImmutableArray());
            case DiscardRequest d: return new DiscardResponse(id, p, pick.Select(i => d.HandCardIds[i]).ToImmutableArray());
            case PriorityActionRequest pr:
            {
                var a = pr.Available[pick[0]];
                return new PriorityActionResponse(id, p, a.Type, a.CardObjectId, a.AbilityIndex);
            }
            case TargetSelectionRequest t: return new TargetSelectionResponse(id, p, Targets(t.Options, pick));
            case AbilityTargetsRequest t: return new AbilityTargetsResponse(id, p, Targets(t.Options, pick));
            case ChooseCopyTargetsRequest { Current: { } now } t:
            {
                // Pairs of (place, option). None keeps them all; every place without one names its present target.
                if (pairs.Any(x => x.Length != 2 || x[0] < 0 || x[0] >= now.Length || x[1] < 0 || x[1] >= t.Options.Length)
                    || pairs.Select(x => x[0]).Distinct().Count() != pairs.Length || pairs.Select(x => x[1]).Distinct().Count() != pairs.Length)
                { error = "a new target names no place or option, or one twice"; return null; }
                var next = now.ToArray();
                foreach (var x in pairs) next[x[0]] = new Target(t.Options[x[1]].Type, t.Options[x[1]].Id);
                return new ChooseCopyTargetsResponse(id, p, pairs.Length == 0 ? ImmutableArray<Target>.Empty : next.ToImmutableArray());
            }
            case ChooseCopyTargetsRequest t: return new ChooseCopyTargetsResponse(id, p, Targets(t.Options, pick));
            case ManaPaymentRequest m:   // 0: the engine pays (as the bots do); 1 mana, 2 life for the Phyrexian halves
                return new ManaPaymentResponse(id, p, null!, pick[0] == 0 ? null : HybridHalves(m.Cost, life: pick[0] == 2));
            case AbilityCostChoiceRequest: return new AbilityCostChoiceResponse(id, p, pick[0]);
            case AbilityManaPaymentRequest: return new AbilityManaPaymentResponse(id, p, pick[0]);
            case ManaChoiceRequest: return new ManaChoiceResponse(id, p, pick[0]);
            case EntryChoiceRequest e: return new EntryChoiceResponse(id, p, pick[0] < e.Options.Length ? e.Options[pick[0]] : RandomTable.NoneChoice);
            case TriggerOrderRequest t: return new TriggerOrderResponse(id, p, pick.Select(i => t.TriggerIds[i]).ToImmutableArray());
            case ReplacementOrderRequest rr: return new ReplacementOrderResponse(id, p, pick.Select(i => rr.CandidateReplacementIds[i]).ToImmutableArray());
            case ChooseManaMixRequest mix:
                // One pair per colour used: [colour index, how much of it].
                if (pairs.Any(x => x.Length != 2 || x[0] < 0 || x[0] >= mix.Colors.Length || x[1] < 1)
                    || pairs.Select(x => x[0]).Distinct().Count() != pairs.Length || pairs.Sum(x => x[1]) != mix.Amount)
                { error = "choose exactly " + mix.Amount + " mana"; return null; }
                return new ChooseManaMixResponse(id, p, pairs.Select(x => new ManaAmount(mix.Colors[x[0]], x[1])).ToImmutableArray());
            case OrderBlockersRequest ob: return new OrderBlockersResponse(id, p, pick.Select(i => ob.BlockerIds[i]).ToImmutableArray());
            case OptionalEffectRequest: return new OptionalEffectResponse(id, p, pick[0] == 0);
            case CommanderZoneChoiceRequest: return new CommanderZoneChoiceResponse(id, p, pick[0] == 0);
            case SearchLibraryRequest s: return new SearchLibraryResponse(id, p, pick.Select(i => s.Eligible[i]).ToImmutableArray());
            case ArrangeLibraryTopRequest a: return new ArrangeLibraryTopResponse(id, p, pick.Select(i => a.Cards[i]).ToImmutableArray());
            case AssignFoundCardsRequest a: return new AssignFoundCardsResponse(id, p, pick.Select(i => a.Cards[i]).ToImmutableArray());
            case DeclareAttackersRequest da:
            {
                var list = ImmutableArray.CreateBuilder<AttackAssignment>();
                foreach (var pair in pairs)
                {
                    if (pair.Length != 2 || pair[0] < 0 || pair[0] >= da.LegalAttackers.Length) { error = "an attack names no listed attacker"; return null; }
                    var a = da.LegalAttackers[pair[0]];
                    int players = a.CanAttackPlayerIndices.Length, all = players + (a.Planeswalkers?.Length ?? 0);
                    if (pair[1] < 0 || pair[1] >= all) { error = "an attack names no listed player or planeswalker"; return null; }
                    if (pair[1] < players) list.Add(new AttackAssignment(a.CreatureId, a.CanAttackPlayerIndices[pair[1]]));
                    else
                    {
                        var pw = a.Planeswalkers!.Value[pair[1] - players];
                        list.Add(new AttackAssignment(a.CreatureId, pw.Defender) { PlaneswalkerId = pw.ObjectId });
                    }
                }
                return new DeclareAttackersResponse(id, p, list.ToImmutable());
            }
            case ManaSourcesRequest ms:
            {
                // At most one option per permanent is the engine's rule too; checked here only as a page bug guard.
                var oids = pick.Select(i => i < ms.Options.Length ? ms.Options[i].ObjectId : ms.Convoke!.Value[i - ms.Options.Length].ObjectId).ToList();
                if (oids.Distinct().Count() != oids.Count) { error = "one way of tapping per permanent"; return null; }
                return new ManaSourcesResponse(id, p, pick.Where(i => i < ms.Options.Length).ToImmutableArray())
                {
                    Convoke = ms.Convoke == null ? null : pick.Where(i => i >= ms.Options.Length).Select(i => i - ms.Options.Length).ToImmutableArray(),
                };
            }
            case ScryRequest sc:
            {
                // 701.22a: both piles in the player's order. Picks go to the bottom, the last one the new bottom card; each
                // one-number pair names a card kept on top, the first one the next draw. No pairs: the rest, in library order.
                var top = pairs.Length == 0 ? Enumerable.Range(0, sc.Cards.Length).Where(i => !pick.Contains(i)).ToArray()
                    : pairs.Where(x => x.Length == 1 && x[0] >= 0 && x[0] < sc.Cards.Length).Select(x => x[0]).ToArray();
                if (top.Concat(pick).Distinct().Count() != sc.Cards.Length || top.Length + pick.Length != sc.Cards.Length)
                { error = "put every scried card on top or on the bottom, once"; return null; }
                return new ScryResponse(id, p, top.Select(i => sc.Cards[i]).ToImmutableArray(), pick.Select(i => sc.Cards[i]).ToImmutableArray());
            }
            case LibraryLookRequest ll:
                // Picks are the cards taken; each pair names one card for the graveyard.
                // An index past the cards names the other place for all the cards taken (1.18.0): Cards.Length + k.
                return new LibraryLookResponse(id, p, pick.Where(i => i < ll.Cards.Length).Select(i => ll.Cards[i]).ToImmutableArray(),
                    pairs.Select(x => ll.Cards[x[0]]).ToImmutableArray())
                {
                    Destination = pick.Where(i => i >= ll.Cards.Length).Select(i => ll.Destinations!.Value[i - ll.Cards.Length]).FirstOrDefault(),
                };
            case ChooseModesRequest cm:
                if (pick.Any(i => !cm.Options[i].Legal)) { error = "that mode can't be chosen"; return null; }
                return new ChooseModesResponse(id, p, pick.Select(i => cm.Options[i].Index).ToImmutableArray());
            case GiftRequest g: return new GiftResponse(id, p, pick[0] < g.Opponents.Length ? g.Opponents[pick[0]] : null);
            case ChooseXRequest cx: return new ChooseXResponse(id, p, cx.Least + pick[0]);
            case FreeCastRequest fc: return new FreeCastResponse(id, p, pick[0] < fc.Options.Length ? pick[0] : null);
            case ChooseWordRequest cw: return new ChooseWordResponse(id, p, cw.Options[pick[0]]);
            case AlternativeCostRequest: return new AlternativeCostResponse(id, p, pick[0]);
            case ProliferateRequest pf:
                return new ProliferateResponse(id, p, pick.Where(i => i < pf.Permanents.Length).Select(i => pf.Permanents[i]).ToImmutableArray(),
                    pick.Where(i => i >= pf.Permanents.Length).Select(i => pf.Players[i - pf.Permanents.Length]).ToImmutableArray());
            case ChooseSourceRequest cs: return new ChooseSourceResponse(id, p, cs.Options[pick[0]]);
            case ChooseObjectsRequest co: return new ChooseObjectsResponse(id, p, pick.Select(i => co.Options[i]).ToImmutableArray());
            case AttackCostRequest ac:
            {
                var oids = pick.Select(i => ac.Options[i].ObjectId).ToList();
                if (oids.Distinct().Count() != oids.Count) { error = "one way of tapping per permanent"; return null; }
                return new AttackCostResponse(id, p, pick.ToImmutableArray(), null, pairs.Length > 0 ? HybridHalves(ac.Cost, life: true) : null);
            }
            case DeclareBlockersRequest db:
            {
                var list = ImmutableArray.CreateBuilder<BlockAssignment>();
                foreach (var pair in pairs)
                {
                    if (pair.Length != 2 || pair[0] < 0 || pair[0] >= db.LegalBlockers.Length) { error = "a block names no listed blocker"; return null; }
                    var b = db.LegalBlockers[pair[0]];
                    if (pair[1] < 0 || pair[1] >= b.CanBlockAttackerIds.Length) { error = "a block names no listed attacker"; return null; }
                    list.Add(new BlockAssignment(b.CreatureId, b.CanBlockAttackerIds[pair[1]]));
                }
                return new DeclareBlockersResponse(id, p, list.ToImmutable());
            }
        }
        error = $"no page form for {r.GetType().Name}";
        return null;
    }

    public static int OptionCount(DecisionRequest r) => r switch
    {
        MulliganRequest => 2,
        BottomCardsRequest b => b.HandCardIds.Length,
        DiscardRequest d => d.HandCardIds.Length,
        PriorityActionRequest p => p.Available.Length,
        TargetSelectionRequest t => t.Options.Length,
        AbilityTargetsRequest t => t.Options.Length,
        ChooseCopyTargetsRequest t => t.Options.Length,
        ManaPaymentRequest m => m.Cost.HasPhyrexian ? 3 : 1,
        AbilityCostChoiceRequest c => c.Options.Length,
        AbilityManaPaymentRequest a => a.Options.Length,
        ManaChoiceRequest m => RandomTable.ChoiceCount(m),
        EntryChoiceRequest e => e.Options.Length + (e.AllowNone ? 1 : 0),
        TriggerOrderRequest t => t.TriggerIds.Length,
        ReplacementOrderRequest rr => rr.CandidateReplacementIds.Length,
        OrderBlockersRequest ob => ob.BlockerIds.Length,
        OptionalEffectRequest => 2,
        CommanderZoneChoiceRequest => 2,
        SearchLibraryRequest s => s.Eligible.Length,
        ArrangeLibraryTopRequest a => a.Cards.Length,
        AssignFoundCardsRequest a => a.Cards.Length,
        DeclareAttackersRequest da => da.LegalAttackers.Length,
        DeclareBlockersRequest db => db.LegalBlockers.Length,
        ManaSourcesRequest ms => ms.Options.Length + (ms.Convoke?.Length ?? 0),
        ChooseModesRequest cm => cm.Options.Length,
        GiftRequest g => g.Opponents.Length + 1,
        ChooseXRequest cx => cx.Most - cx.Least + 1,
        FreeCastRequest fc => fc.Options.Length + 1,
        ScryRequest sc => sc.Cards.Length,
        LoopAnswerRequest la => la.Places.Length,
        ChooseSourceRequest cs => cs.Options.Length,
        ChooseObjectsRequest co => co.Options.Length,
        LibraryLookRequest ll => ll.Cards.Length + (ll.Destinations is { } places && places.Length > 1 ? places.Length : 0),
        ChooseWordRequest cw => cw.Options.Length,
        AlternativeCostRequest alt => alt.Options.Length,
        ProliferateRequest pf => pf.Permanents.Length + pf.Players.Length,
        AttackCostRequest ac => ac.Options.Length,
        _ => 0,
    };

    /// <summary>A trigger or replacement to order: the card's name, the ability's text and what set it off (§4s). A log
    /// from before 1.24.0 has no items, and the row keeps its number.</summary>
    private static void OrderOption(Utf8JsonWriter w, int i, string numbered, ImmutableArray<OrderItem>? items)
    {
        if (items is not { IsDefault: false } list || i >= list.Length) { Opt(w, i, numbered); return; }
        w.WriteStartObject();
        w.WriteNumber("i", i);
        w.WriteString("label", list[i].SourceName);
        w.WriteString("text", list[i].Text);
        if (list[i].Cause is { } cause) w.WriteString("cause", cause);
        w.WriteEndObject();
    }

    internal static void Steps(Utf8JsonWriter w, IEnumerable<string> steps)
    {
        w.WriteStartArray("steps");
        foreach (var step in steps) { w.WriteStartObject(); w.WriteString("t", step); w.WriteEndObject(); }
        w.WriteEndArray();
    }

    /// <summary>What one round changes, for each player it changes something for.</summary>
    internal static void Changes(Utf8JsonWriter w, IEnumerable<LoopSeatChange> changes)
    {
        w.WriteStartArray("perRound");
        foreach (var c in changes)
        {
            w.WriteStartObject();
            w.WriteNumber("seat", c.Seat);
            w.WriteNumber("life", c.Life);
            w.WriteNumber("cards", c.CardsDrawn);
            w.WriteNumber("poison", c.Poison);
            w.WriteNumber("mana", c.Mana);
            w.WriteStartArray("permanents");
            foreach (var p in c.Permanents)
            {
                w.WriteStartObject();
                w.WriteString("name", p.Name);
                w.WriteNumber("number", p.Number);
                w.WriteNumber("counters", p.Counters);
                w.WriteNumber("power", p.Power);
                w.WriteNumber("toughness", p.Toughness);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    private static ImmutableArray<Target> Targets(ImmutableArray<TargetOption> options, int[] pick) =>
        pick.Select(i => new Target(options[i].Type, options[i].Id)).ToImmutableArray();

    /// <summary>
    /// The scripted clicker's answer (tests, and the P3 cross-OS file): the first listed option of each request.
    /// choice → option 0; select → the first `min` options (1 when no minimum is stated); order → as listed;
    /// attack and block → none; sources → the engine's suggestion ("Tap for me").
    /// </summary>
    public static (int[] Pick, int[][] Pairs) FirstOption(JsonElement prompt)
    {
        string mode = prompt.GetProperty("mode").GetString()!;
        int n = prompt.GetProperty("options").GetArrayLength();
        var minEl = prompt.GetProperty("min");
        int min = minEl.ValueKind == JsonValueKind.Number ? minEl.GetInt32() : 1;
        return mode switch
        {
            // The first option the engine does not mark unaffordable (an alternative cost).
            "choice" => (new[] { prompt.GetProperty("options").EnumerateArray().ToList().FindIndex(o =>
                !o.TryGetProperty("affordable", out var a) || a.ValueKind != JsonValueKind.False) }, Array.Empty<int[]>()),
            "select" => (Enumerable.Range(0, Math.Min(min, n)).ToArray(), Array.Empty<int[]>()),
            "order" => (Enumerable.Range(0, n).ToArray(), Array.Empty<int[]>()),
            "sources" => (prompt.GetProperty("suggested").EnumerateArray().Select(e => e.GetInt32()).ToArray(), Array.Empty<int[]>()),
            _ => (Array.Empty<int>(), Array.Empty<int[]>()),
        };
    }
}
