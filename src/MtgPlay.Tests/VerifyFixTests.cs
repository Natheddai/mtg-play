using System.Collections.Immutable;
using System.Text.Json;
using MtgEngine;
using MtgPlay.Ui;

namespace MtgPlay.Tests;

/// <summary>Faults the verify run (`tools/verify/play.mjs`) found by clicking the page.</summary>
public static partial class Program
{
    private static void VerifyFixTests()
    {
        Test("verify: an answer to a question already answered is called stale, and a bad seed is refused in words", VerifyServer);
        Test("verify: a target request without Min and Max asks for the engine's count, not every option", VerifyTargetCounts);
    }

    private static void VerifyServer()
    {
        using var ui = new Ui(UiOpts());
        var bad = ui.Post("/api/new", new { deck = "frodo", seed = 1e30 });
        Assert(!bad.GetProperty("ok").GetBoolean() && bad.GetProperty("error").GetString()!.Contains("seed"), "bad seed: " + bad);
        ui.Post("/api/new", new { deck = "frodo", seed = 0 });
        using var doc = JsonDocument.Parse(ui.State());
        var prompt = doc.RootElement.GetProperty("view").GetProperty("prompt");
        ClickFirst(ui, prompt);
        var again = ui.Post("/api/answer", new { requestId = prompt.GetProperty("requestId").GetInt32(), pick = new[] { 0 } });
        Assert(!again.GetProperty("ok").GetBoolean() && again.GetProperty("stale").GetBoolean(), "stale: " + again);
    }

    private static void VerifyTargetCounts()
    {
        var b = new Board();
        var options = Enumerable.Range(0, 3).Select(_ => Opt(b.Add("devoted_retainer", 0))).ToImmutableArray();
        void Range(DecisionRequest r, int min, int max)
        {
            var p = P6Prompt(r, b.View());
            Eq(p.GetProperty("min").GetInt32(), min, "min of " + r.GetType().Name);
            Eq(p.GetProperty("max").GetInt32(), max, "max of " + r.GetType().Name);
        }
        Range(new AbilityTargetsRequest(1, 0, 5, 0, "d", options, null), 1, 1);
        Range(new AbilityTargetsRequest(1, 0, 5, 0, "d", options, null) { Min = 0, Max = 2 }, 0, 2);
    }
}
