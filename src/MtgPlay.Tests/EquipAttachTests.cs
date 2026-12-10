using System.Text.Json;
using MtgEngine;
using MtgPlay;
using MtgPlay.Ui;

namespace MtgPlay.Tests;

/// <summary>
/// Engine 0.3.35's self-attaching Equipment (ruling PLAY-2026-12-10-deck-refresh-0.3.35 §2): Maul of the Skyclaves
/// enters while the human controls Dáin and a Dwarven Mauler; the page asks which creature (the trigger's target,
/// CR 603.3d), and the Maul attaches to the one chosen. Then Mithril Coat ("target legendary creature you control")
/// offers only Dáin. Played through the page's HTTP surface with the pinned decks' own cards (Maul from Frodo's file).
/// </summary>
public static partial class Program
{
    private static void EquipAttachTests()
    {
        Test("0.3.35 page: Maul of the Skyclaves enters with Dáin and a Mauler out: the page asks which creature, it attaches to the one chosen; Mithril Coat offers only Dáin; replays", MaulOntoChosenCreature);
    }

    private const string Maul = "maul_of_the_skyclaves", Coat = "mithril_coat";

    /// <summary>Seat 0 (dain) draws Mountains, Plains, Maulers, Mauls and Mithril Coats; the other seats only basics.</summary>
    private static Runner.Setup MaulBoard(Runner.Setup s)
    {
        string[] basics = { "plains", "island", "swamp", "mountain", "forest" };
        var decks = s.SeatDecks.ToList();
        var lib0 = Enumerable.Repeat("mountain", 30).Concat(Enumerable.Repeat("plains", 30))
            .Concat(Enumerable.Repeat(Mauler, 19)).Concat(Enumerable.Repeat(Maul, 10)).Concat(Enumerable.Repeat(Coat, 10)).ToList();
        decks[0] = WithLibrary(decks[0], lib0);
        for (int i = 1; i < decks.Count; i++)
        {
            var lands = decks[i].Library.Where(basics.Contains).ToList();
            decks[i] = WithLibrary(decks[i], Enumerable.Range(0, 99).Select(k => lands[k % lands.Count]).ToList());
        }
        return new Runner.Setup { SeatDecks = decks, Decks = s.Decks, Cards = s.Cards };
    }

    internal const int MaulSeed = 0;

    /// <summary>The scripted player: play a land; cast Dáin, one Mauler, then the Maul once both are out, then the Coat.</summary>
    private static int[]? MaulPick(JsonElement view, JsonElement prompt)
    {
        if (prompt.GetProperty("kind").GetString() != nameof(PriorityActionRequest)) return null;
        var opts = prompt.GetProperty("options").EnumerateArray().ToList();
        int? Find(string action, string? def = null) => opts.Where(o => o.GetProperty("action").GetString() == action
            && (def == null || o.GetProperty("def").GetString() == def)
            && (action == "Pass" || o.GetProperty("payable").GetBoolean() || o.GetProperty("affordable").GetBoolean()))
            .Select(o => (int?)o.GetProperty("i").GetInt32()).FirstOrDefault();
        if (Find("PlayLand") is int land) return new[] { land };
        bool dain = Mine(view, DainId).Count > 0, mauler = Mine(view, Mauler).Count > 0;
        if (!dain && Find("CastSpell", DainId) is int cd) return new[] { cd };
        if (!mauler && Find("CastSpell", Mauler) is int cm) return new[] { cm };
        if (dain && mauler && Mine(view, Maul).Count == 0 && Find("CastSpell", Maul) is int cmaul) return new[] { cmaul };
        if (Mine(view, Maul).Count > 0 && Mine(view, Coat).Count == 0 && Find("CastSpell", Coat) is int cc) return new[] { cc };
        return Find("Pass") is int pass ? new[] { pass } : null;
    }

    private static string? DefOf(JsonElement view, int oid) => view.GetProperty("battlefield").EnumerateArray()
        .Where(p => p.GetProperty("oid").GetInt32() == oid).Select(p => p.GetProperty("def").GetString()).FirstOrDefault();

    /// <summary>A target prompt from the Equipment <paramref name="def"/> (its trigger), or null.</summary>
    private static bool FromEquipment(JsonElement view, JsonElement prompt, string def)
    {
        string kind = prompt.GetProperty("kind").GetString()!;
        if (kind == nameof(TargetSelectionRequest)) return prompt.GetProperty("def").GetString() == def;
        if (kind == nameof(AbilityTargetsRequest) && prompt.TryGetProperty("source", out var s))
            return DefOf(view, s.GetProperty("oid").GetInt32()) == def;
        return false;
    }

    internal static List<string> MaulOffered = new(), CoatOffered = new();
    /// <summary>Target prompts of any source seen while a Coat was out unattached (0 = the Coat's trigger asked nothing).</summary>
    internal static int TargetPromptsWhileCoatLoose;

    /// <summary>Drives the page to the Maul's target prompt (stopAtMaul) or on until both Equipment are attached.</summary>
    internal static void DriveMaul(UiServerHandle ui, bool stopAtMaul)
    {
        for (int n = 0; n < 20000; n++)
        {
            using var doc = JsonDocument.Parse(ui.State());
            var root = doc.RootElement;
            var view = root.GetProperty("view");
            Assert(root.GetProperty("game").GetProperty("end").ValueKind == JsonValueKind.Null,
                $"the game ended before both Equipment attached (answers {n}; Dáin {Mine(view, DainId).Count}, Maulers {Mine(view, Mauler).Count}, "
                + $"Maul {Mine(view, Maul).Count}, Coat {Mine(view, Coat).Count}; Maul offered [{string.Join(",", MaulOffered)}], Coat offered [{string.Join(",", CoatOffered)}]; end {root.GetProperty("game").GetProperty("end")})");
            var maul = Mine(view, Maul);
            var coat = Mine(view, Coat);
            if (maul.Count > 0 && coat.Count > 0 && maul[0].GetProperty("attachedTo").ValueKind == JsonValueKind.Object
                && coat[0].GetProperty("attachedTo").ValueKind == JsonValueKind.Object) return;
            var prompt = view.GetProperty("prompt");
            Assert(prompt.ValueKind == JsonValueKind.Object, "nothing asked of the human seat");
            string pk0 = prompt.GetProperty("kind").GetString()!;
            if (coat.Count > 0 && coat[0].GetProperty("attachedTo").ValueKind != JsonValueKind.Object
                && (pk0 == nameof(TargetSelectionRequest) || pk0 == nameof(AbilityTargetsRequest))) TargetPromptsWhileCoatLoose++;
            int rid = prompt.GetProperty("requestId").GetInt32();
            foreach (var (def, offered, want) in new[] { (Maul, MaulOffered, Mauler), (Coat, CoatOffered, DainId) })
            {
                if (!FromEquipment(view, prompt, def)) continue;
                if (def == Maul && stopAtMaul) return;
                offered.Clear();
                int? pick = null;
                foreach (var o in prompt.GetProperty("options").EnumerateArray())
                {
                    if (!o.GetProperty("target").TryGetProperty("oid", out var toid)) continue;
                    string? d = DefOf(view, toid.GetInt32());
                    offered.Add(d ?? "?");
                    if (d == want) pick = o.GetProperty("i").GetInt32();
                }
                Assert(pick != null, $"{def}'s trigger does not offer {want}: {prompt}");
                Assert(ui.Answer(rid, new[] { pick!.Value }), def + " target chosen");
                goto next;
            }
            if (prompt.GetProperty("kind").GetString() == nameof(ManaSourcesRequest))
            {
                Assert(ui.Answer(rid, prompt.GetProperty("suggested").EnumerateArray().Select(e => e.GetInt32()).ToArray()), "Tap for me accepted");
                continue;
            }
            var mine = MaulPick(view, prompt);
            if (mine != null) Assert(ui.Answer(rid, mine), "scripted answer accepted");
            else
            {
                var (pk, pairs) = Prompts.FirstOption(prompt);
                Assert(ui.Answer(rid, pk, pairs), "first option accepted");
            }
            next:;
        }
        throw new Exception("no Maul and Coat attached in 20,000 answers");
    }

    private static void MaulOntoChosenCreature()
    {
        using var ui = new UiServerHandle(MaulBoard);
        ui.New("dain", MaulSeed);
        TargetPromptsWhileCoatLoose = 0;
        DriveMaul(ui, stopAtMaul: false);
        Assert(MaulOffered.Contains(DainId) && MaulOffered.Contains(Mauler), "the Maul's trigger offers Dáin and the Mauler: " + string.Join(",", MaulOffered));
        // Only Dáin is a legal target for the Coat (legendary): the page shows just Dáin, or (as engine 0.3.35 does with
        // one legal target) the human is not asked at all. The Mauler is never offered.
        Assert(CoatOffered.Count == 0 ? TargetPromptsWhileCoatLoose == 0 : CoatOffered.SequenceEqual(new[] { DainId }),
            $"Mithril Coat offers only Dáin (legendary): [{string.Join(",", CoatOffered)}], target prompts while it was loose {TargetPromptsWhileCoatLoose}");
        using (var doc = JsonDocument.Parse(ui.State()))
        {
            var view = doc.RootElement.GetProperty("view");
            int maulOn = Mine(view, Maul)[0].GetProperty("attachedTo").GetProperty("oid").GetInt32();
            int coatOn = Mine(view, Coat)[0].GetProperty("attachedTo").GetProperty("oid").GetInt32();
            Eq(DefOf(view, maulOn), Mauler, "the Maul is on the chosen creature");
            Eq(DefOf(view, coatOn), DainId, "Mithril Coat is on Dáin");
        }
        Console.WriteLine($"  Maul offered [{string.Join(", ", MaulOffered)}], chose the Mauler; Coat {(CoatOffered.Count == 0 ? "not asked (one legal target)" : "offered [" + string.Join(", ", CoatOffered) + "]")} (seed {MaulSeed})");
        ui.PlayOut();
        using var end = JsonDocument.Parse(ui.State());
        Assert(end.RootElement.GetProperty("game").GetProperty("end").GetProperty("replayOk").GetBoolean(), "the game replays (P4)");
        Eq(end.RootElement.GetProperty("game").GetProperty("rejections").GetInt32(), 0, "rejections");
    }
}
