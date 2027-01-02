using System.Text.Json;
using MtgEngine;

namespace MtgPlay.Ui;

/// <summary>
/// "Repeat" (ruling PLAY-2027-01-01-repeat-loop, engine PLAYER_API.md §4zh): the engine's preview of what can be
/// repeated, asked only when the button is pressed, and how the last repeating ended. The proposal itself is an answer
/// to the priority question like any other (<see cref="Prompts.Answer"/>), so a bug report replays it.
/// </summary>
public sealed partial class UiServer
{
    private sealed record Repeated(int Proposer, int Rounds, int Times, string Reason, int? StoppedBy);

    private Repeated? _repeated;
    private LoopProposedEvent? _proposed;
    private int _marksSeen;

    private void ForgetLoop() { _repeated = null; _proposed = null; _marksSeen = 0; }

    /// <summary>POST /api/loops: {requestId}. The engine plays a few rounds on a private copy (I24).</summary>
    private string LoopsCall(JsonElement body)
    {
        lock (_lock)
        {
            if (_game == null || _game.EndedBy != null) return Error("no game is waiting for an answer");
            var seat = _game.SeatHandle(HumanSeat);
            if (seat.Pending() is not PriorityActionRequest req || req.RequestId != (body.TryGetProperty("requestId", out var r) ? r.GetInt32() : -1))
                return Write(w => { w.WriteBoolean("ok", false); w.WriteBoolean("stale", true); });
            LoopsPreview? preview = null;
            var done = Guard(() => preview = seat.PreviewLoop());
            if (preview == null) return done;
            return Write(w =>
            {
                w.WriteBoolean("ok", true);
                Words(w, "whyNone", preview.WhyNone);
                w.WriteStartArray("loops");
                foreach (var l in preview.Loops)
                {
                    w.WriteStartObject();
                    w.WriteNumber("loop", l.Loop);
                    Prompts.Steps(w, l.Steps);
                    Prompts.Changes(w, l.PerRound);
                    w.WriteBoolean("steady", l.Steady);
                    Words(w, "whyNot", l.WhyNot);
                    if (l.Most is int most) w.WriteNumber("most", most); else w.WriteNull("most");
                    Words(w, "mostWhy", l.MostWhy);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            });
        }
    }

    // The engine's words go under "t", which the page says with the players' names.
    private static void Words(Utf8JsonWriter w, string name, string? text)
    {
        if (string.IsNullOrEmpty(text)) { w.WriteNull(name); return; }
        w.WriteStartObject(name);
        w.WriteString("t", text);
        w.WriteEndObject();
    }

    private void WriteRepeated(Utf8JsonWriter w)
    {
        if (_repeated is not { } d) return;
        w.WriteStartObject("repeated");
        w.WriteNumber("proposer", d.Proposer);
        w.WriteNumber("rounds", d.Rounds);
        w.WriteNumber("times", d.Times);
        Words(w, "reason", d.Reason);
        if (d.StoppedBy is int s) w.WriteNumber("stoppedBy", s); else w.WriteNull("stoppedBy");
        w.WriteEndObject();
    }
}
