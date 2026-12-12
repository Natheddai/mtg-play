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
        nameof(DeclareAttackersRequest), nameof(DeclareBlockersRequest), nameof(ManaSourcesRequest));

    public static string ModeOf(DecisionRequest r) => r switch
    {
        MulliganRequest or PriorityActionRequest or ManaPaymentRequest or AbilityCostChoiceRequest
            or AbilityManaPaymentRequest or ManaChoiceRequest or OptionalEffectRequest or CommanderZoneChoiceRequest => "choice",
        BottomCardsRequest or DiscardRequest or TargetSelectionRequest or AbilityTargetsRequest
            or ChooseCopyTargetsRequest or SearchLibraryRequest => "select",
        TriggerOrderRequest or ReplacementOrderRequest or OrderBlockersRequest or ArrangeLibraryTopRequest
            or AssignFoundCardsRequest => "order",
        DeclareAttackersRequest => "attack",
        DeclareBlockersRequest => "block",
        ManaSourcesRequest => "sources",
        _ => "unsupported",
    };

    /// <summary>
    /// Auto-pass (play 0.1.5, the user's playtest ask 2026-12-10): true when the only things the engine offers besides
    /// Pass are mana abilities, or actions the engine itself marks neither payable nor affordable. No rules logic: it
    /// reads only the engine's own flags. The page passes for the user when this is true and auto-pass is on.
    /// </summary>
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

    public static bool NothingToDo(PriorityActionRequest r) =>
        r.Available.All(a => a.Type is PriorityActionType.Pass or PriorityActionType.ActivateManaAbility
                             || !(a.Payable || a.Affordable));

    public static void Write(Utf8JsonWriter w, DecisionRequest r, PlayerView v, SortedSet<string> defs)
    {
        string mode = ModeOf(r);
        w.WriteStartObject();
        w.WriteNumber("requestId", r.RequestId);
        w.WriteString("kind", r.GetType().Name);
        w.WriteString("mode", mode);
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
                        // §4b: an ability used from your own hand (Channel, cycling) is labelled so on the page.
                        if (a.Type == PriorityActionType.ActivateAbility) w.WriteBoolean("fromHand", v.Self.Hand.Any(c => c.ObjectId == a.CardObjectId));
                        w.WriteStartArray("plan");
                        if (!a.ManaPlan.IsDefault)
                            foreach (var s in a.ManaPlan)
                            {
                                w.WriteStartObject();
                                w.WriteString("action", s.Type.ToString());
                                w.WriteNumber("oid", s.ObjectId);
                                w.WriteNumber("ability", s.AbilityIndex);
                                if (s.Choice is ManaColor c) w.WriteString("choice", c.ToString()); else w.WriteNull("choice");
                                w.WriteEndObject();
                            }
                        w.WriteEndArray();
                    }
                    w.WriteEndObject();
                }
                break;
            case TargetSelectionRequest t:
                defs.Add(t.DefinitionId);
                TargetOptions(w, t.Options); min = 1; max = t.Options.Length;
                break;
            case AbilityTargetsRequest t:
                TargetOptions(w, t.Options); min = 1; max = t.Options.Length;
                break;
            case ChooseCopyTargetsRequest t:
                defs.Add(t.CopiedDefinitionId);
                TargetOptions(w, t.Options); min = 0; max = t.Options.Length;
                break;
            case ManaPaymentRequest m:
                defs.Add(m.DefinitionId);
                Opt(w, 0, "Pay " + HumanSeatView.CostText(m.Cost) + " automatically");
                break;
            case AbilityCostChoiceRequest c:
                for (int i = 0; i < c.Options.Length; i++)
                {
                    w.WriteStartObject();
                    w.WriteNumber("i", i);
                    w.WriteStartArray("cards");
                    foreach (var id in c.Options[i]) WriteHandCard(w, id, v, defs);
                    w.WriteEndArray();
                    w.WriteEndObject();
                }
                break;
            case AbilityManaPaymentRequest a:
                for (int i = 0; i < a.Options.Length; i++)
                {
                    var o = a.Options[i];
                    Opt(w, i, AllocationText(o));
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
            case TriggerOrderRequest t:
                for (int i = 0; i < t.TriggerIds.Length; i++) Opt(w, i, $"Trigger {i + 1}");
                break;
            case ReplacementOrderRequest rr:
                for (int i = 0; i < rr.CandidateReplacementIds.Length; i++) Opt(w, i, $"Replacement {i + 1}");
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
                for (int i = 0; i < s.Eligible.Length; i++)
                {
                    w.WriteStartObject();
                    w.WriteNumber("i", i);
                    w.WriteNumber("oid", s.Eligible[i]);
                    w.WriteString("label", "Matching card " + (i + 1).ToString(CultureInfo.InvariantCulture));   // §4b
                    w.WriteEndObject();
                }
                max = Math.Min(s.Max, s.Eligible.Length);
                min = Math.Min(Math.Max(s.Min, 0), max.Value);
                break;
            case ArrangeLibraryTopRequest a:
                for (int i = 0; i < a.Cards.Length; i++) { w.WriteStartObject(); w.WriteNumber("i", i); w.WriteNumber("oid", a.Cards[i]); w.WriteEndObject(); }
                break;
            case AssignFoundCardsRequest a:
                for (int i = 0; i < a.Cards.Length; i++) { w.WriteStartObject(); w.WriteNumber("i", i); w.WriteNumber("oid", a.Cards[i]); w.WriteEndObject(); }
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
                    w.WriteEndObject();
                }
                break;
            case ManaSourcesRequest ms:
                // PlayerApi 1.1.0 (CR 601.2g, 605.3a; ruling PLAY-2026-12-10-repin-0.3.34 §2): one option per way of
                // using a source; the page glows each source and toggles it (one option per permanent).
                for (int i = 0; i < ms.Options.Length; i++)
                {
                    var o = ms.Options[i];
                    w.WriteStartObject();
                    w.WriteNumber("i", i);
                    w.WriteNumber("oid", o.ObjectId);
                    var perm = v.Battlefield.FirstOrDefault(x => x.ObjectId == o.ObjectId);
                    if (perm != null) { defs.Add(perm.DefinitionId); w.WriteString("def", perm.DefinitionId); }
                    w.WriteString("makes", PoolText(o.Produced));
                    HumanSeatView.WritePool(w, "produced", o.Produced);
                    w.WriteEndObject();
                }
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
        if (r is PriorityActionRequest pa) w.WriteBoolean("nothingToDo", NothingToDo(pa));

        // What the request is about, for the prompt line.
        switch (r)
        {
            case MulliganRequest m: w.WriteNumber("mulligansTaken", m.MulligansTaken); break;
            case TargetSelectionRequest t: w.WriteString("def", t.DefinitionId); w.WriteString("targetType", t.TargetType); break;
            case AbilityTargetsRequest t:
                w.WriteStartObject("source"); w.WriteNumber("oid", t.SourceObjectId); w.WriteEndObject();
                w.WriteString("description", t.Description); break;
            case ChooseCopyTargetsRequest t: w.WriteString("def", t.CopiedDefinitionId); break;
            case ManaPaymentRequest m: w.WriteString("def", m.DefinitionId); w.WriteString("cost", HumanSeatView.CostText(m.Cost)); break;
            case AbilityCostChoiceRequest c:
                w.WriteStartObject("source"); w.WriteNumber("oid", c.SourceObjectId); w.WriteEndObject();
                w.WriteString("costKind", c.CostKind); w.WriteNumber("count", c.Count); break;
            case AbilityManaPaymentRequest a:
                w.WriteStartObject("source"); w.WriteNumber("oid", a.SourceObjectId); w.WriteEndObject();
                w.WriteString("cost", HumanSeatView.CostText(a.Cost)); break;
            case ManaChoiceRequest m:
                w.WriteStartObject("source"); w.WriteNumber("oid", m.SourceObjectId); w.WriteEndObject();
                w.WriteNumber("amount", m.Amount); break;
            case TriggerOrderRequest t: w.WriteString("description", t.Description); break;
            case ReplacementOrderRequest rr: w.WriteString("description", rr.Description); break;
            case OrderBlockersRequest ob:
                w.WriteStartObject("attacker"); w.WriteNumber("oid", ob.AttackerId); w.WriteEndObject(); break;
            case OptionalEffectRequest o: w.WriteString("description", o.Description); break;
            case CommanderZoneChoiceRequest c:
                w.WriteStartObject("commander"); w.WriteNumber("oid", c.ObjectId); w.WriteEndObject();
                w.WriteString("rule", c.Rule); w.WriteString("description", c.Description); break;
            case SearchLibraryRequest s:
                w.WriteString("purpose", s.Purpose); w.WriteNumber("libraryOwner", s.LibraryOwner);
                w.WriteString("heading", SearchHeading(min ?? 0, max ?? 0));
                w.WriteBoolean("mayTakeNone", (min ?? 0) == 0);
                break;
            case AssignFoundCardsRequest a: HumanSeatView.WriteStrings(w, "slots", a.Slots); break;
            case ManaSourcesRequest ms:
                w.WriteString("cost", HumanSeatView.CostText(ms.Cost));
                HumanSeatView.WritePool(w, "pool", ms.Pool);
                w.WriteString("poolText", PoolText(ms.Pool));
                w.WriteStartArray("suggested");
                foreach (var i in ms.Suggested) w.WriteNumberValue(i);
                w.WriteEndArray();
                if (ms.HandCardId is int hc)
                {
                    var c = v.Self.Hand.FirstOrDefault(h => h.ObjectId == hc);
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
                break;
        }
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

    private static void WriteHandCard(Utf8JsonWriter w, int id, PlayerView v, SortedSet<string> defs)
    {
        w.WriteStartObject();
        w.WriteNumber("oid", id);
        var c = v.Self.Hand.FirstOrDefault(h => h.ObjectId == id);
        if (c != null) { defs.Add(c.DefinitionId); w.WriteString("def", c.DefinitionId); }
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

    /// <summary>A mana pool as symbols ({R}{R}{C}), "nothing" when empty. Display only.</summary>
    internal static string PoolText(ManaPool p)
    {
        var sb = new System.Text.StringBuilder();
        void P(int n, string c) { for (int i = 0; i < n; i++) sb.Append('{').Append(c).Append('}'); }
        P(p.White, "W"); P(p.Blue, "U"); P(p.Black, "B"); P(p.Red, "R"); P(p.Green, "G"); P(p.Colorless, "C");
        return sb.Length == 0 ? "nothing" : sb.ToString();
    }

    private static string AllocationText(ManaAllocation a)
    {
        var parts = new List<string>();
        void P(int n, string c) { if (n > 0) parts.Add(string.Concat(Enumerable.Repeat("{" + c + "}", n))); }
        P(a.White, "W"); P(a.Blue, "U"); P(a.Black, "B"); P(a.Red, "R"); P(a.Green, "G"); P(a.Colorless, "C");
        return parts.Count == 0 ? "Pay nothing" : "Pay with " + string.Concat(parts);
    }

    // ------------------------------------------------------------------ answers

    /// <summary>
    /// Turns the page's answer (option indices) into the response the request lists. Returns null and an error when
    /// the answer does not name the pending request or names an option the request does not list (a page bug, never
    /// sent to the engine). Counts are not checked here: the engine decides, and its rejection is shown.
    /// </summary>
    public static DecisionResponse? Answer(DecisionRequest r, int requestId, int[] pick, int[][] pairs, out string? error)
    {
        error = null;
        if (requestId != r.RequestId) { error = $"request {requestId} is not the pending request ({r.RequestId})"; return null; }
        int id = r.RequestId, p = r.PlayerIndex;
        string mode = ModeOf(r);
        int count = OptionCount(r);
        if (pick.Any(i => i < 0 || i >= count)) { error = "an index names no listed option"; return null; }
        if (pick.Distinct().Count() != pick.Length) { error = "an option is named twice"; return null; }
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
            case ChooseCopyTargetsRequest t: return new ChooseCopyTargetsResponse(id, p, Targets(t.Options, pick));
            case ManaPaymentRequest: return new ManaPaymentResponse(id, p, null!);   // the engine pays (as the bots do)
            case AbilityCostChoiceRequest: return new AbilityCostChoiceResponse(id, p, pick[0]);
            case AbilityManaPaymentRequest: return new AbilityManaPaymentResponse(id, p, pick[0]);
            case ManaChoiceRequest: return new ManaChoiceResponse(id, p, pick[0]);
            case TriggerOrderRequest t: return new TriggerOrderResponse(id, p, pick.Select(i => t.TriggerIds[i]).ToImmutableArray());
            case ReplacementOrderRequest rr: return new ReplacementOrderResponse(id, p, pick.Select(i => rr.CandidateReplacementIds[i]).ToImmutableArray());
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
                    if (pair[1] < 0 || pair[1] >= a.CanAttackPlayerIndices.Length) { error = "an attack names no listed player"; return null; }
                    list.Add(new AttackAssignment(a.CreatureId, a.CanAttackPlayerIndices[pair[1]]));
                }
                return new DeclareAttackersResponse(id, p, list.ToImmutable());
            }
            case ManaSourcesRequest ms:
            {
                // At most one option per permanent is the engine's rule too; checked here only as a page bug guard.
                var oids = pick.Select(i => ms.Options[i].ObjectId).ToList();
                if (oids.Distinct().Count() != oids.Count) { error = "one way of tapping per permanent"; return null; }
                return new ManaSourcesResponse(id, p, pick.ToImmutableArray());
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
        ManaPaymentRequest => 1,
        AbilityCostChoiceRequest c => c.Options.Length,
        AbilityManaPaymentRequest a => a.Options.Length,
        ManaChoiceRequest m => m.Options.Length,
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
        ManaSourcesRequest ms => ms.Options.Length,
        _ => 0,
    };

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
            "choice" => (new[] { 0 }, Array.Empty<int[]>()),
            "select" => (Enumerable.Range(0, Math.Min(min, n)).ToArray(), Array.Empty<int[]>()),
            "order" => (Enumerable.Range(0, n).ToArray(), Array.Empty<int[]>()),
            "sources" => (prompt.GetProperty("suggested").EnumerateArray().Select(e => e.GetInt32()).ToArray(), Array.Empty<int[]>()),
            _ => (Array.Empty<int>(), Array.Empty<int[]>()),
        };
    }
}
