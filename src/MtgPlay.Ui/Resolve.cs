using System.Diagnostics;
using System.Text.Json;
using MtgEngine;
using MtgPlay;

namespace MtgPlay.Ui;

/// <summary>
/// "Resolve all" (ruling PLAY-2027-01-01-resolve-all): the same trigger waiting many times on top of the stack is one
/// run (the engine's <see cref="PlayerSeat.PreviewStack"/> says which), and resolving it is nothing but this seat's
/// own passes, one engine pass at a time, each through the same path as a click on Pass. It stops at anything new on
/// the stack, any other question, the number asked for, the end of the run, or Stop; it never answers a choice.
/// </summary>
public sealed partial class UiServer
{
    /// <summary>A resolve under way. <see cref="Run"/> is the run's stack ids, <see cref="Known"/> every id on the
    /// stack when it started: any other id is something new.</summary>
    private sealed class Resolving
    {
        public required HashSet<int> Run, Known;
        public required string Def;
        public required int Controller, Count;
        public int Done;
    }

    private Resolving? _resolving;
    private (string Why, int Done, string Def, string? NewDef, int NewController)? _stopped;
    private readonly HashSet<string> _always = new();
    private (int Game, int Request, StackPreview All, StackPreview One)? _seen;

    /// <summary>How long one call passes before it hands the page the game as it is, so that Stop can be pressed.</summary>
    private const int ResolveSliceMs = 150;

    private void ForgetResolve() { _resolving = null; _stopped = null; _always.Clear(); _seen = null; }

    /// <summary>The preview of the run on top of the stack, when this seat has priority and there are two or more of
    /// it; null otherwise. Asked once per question.</summary>
    private (StackPreview All, StackPreview One)? TopRun(PlayerSeat seat)
    {
        if (seat.Pending() is not PriorityActionRequest req) return null;
        var stack = seat.View().Stack;
        if (stack.Length < 2) return null;
        var (top, under) = (stack[^1], stack[^2]);
        if (top.DefinitionId != under.DefinitionId || top.Controller != under.Controller) return null;
        if (_seen is not { } c || c.Game != _gameId || c.Request != req.RequestId)
            _seen = c = (_gameId, req.RequestId, seat.PreviewStack(stack.Length), seat.PreviewStack(1));
        return c.All.Legal && c.All.Run >= 2 ? (c.All, c.One) : null;
    }

    /// <summary>POST /api/resolve: {requestId, count, always} starts; {stop: true} stops; {} goes on.</summary>
    private string ResolveCall(JsonElement body)
    {
        lock (_lock)
        {
            if (_game == null || _game.EndedBy != null) return Error("no game is waiting for an answer");
            var seat = _game.SeatHandle(HumanSeat);
            if (body.TryGetProperty("stop", out var s) && s.ValueKind == JsonValueKind.True)
            {
                if (_resolving != null) Stop("stop");
                return Ok();
            }
            if (body.TryGetProperty("count", out var n))
            {
                if (seat.Pending() is not { } req || req.RequestId != (body.TryGetProperty("requestId", out var r) ? r.GetInt32() : -1))
                    return Write(w => { w.WriteBoolean("ok", false); w.WriteBoolean("stale", true); });
                if (TopRun(seat) is not { } run || n.GetInt32() < 1) return Error("nothing on the stack can be resolved that way");
                var stack = seat.View().Stack;
                var top = stack[^1];
                _resolving = new Resolving
                {
                    Run = stack.TakeLast(run.All.Run).Select(x => x.StackId).ToHashSet(),
                    Known = stack.Select(x => x.StackId).ToHashSet(),
                    Def = top.DefinitionId, Controller = top.Controller, Count = Math.Min(n.GetInt32(), run.All.Run),
                };
                _stopped = null;
                if (body.TryGetProperty("always", out var a) && a.ValueKind == JsonValueKind.True) _always.Add(top.DefinitionId);
            }
            var clock = Stopwatch.StartNew();
            while (_resolving != null && clock.ElapsedMilliseconds < ResolveSliceMs)
            {
                var failed = PassOnce(seat);
                if (failed != null) return failed;
            }
            return Ok();
        }
    }

    /// <summary>One engine pass, or the reason there is none to make. Null, or the answer to a pass that failed.</summary>
    private string? PassOnce(PlayerSeat seat)
    {
        var run = _resolving!;
        var pending = _game!.EndedBy == null ? seat.Pending() : null;
        if (pending == null) { Stop("over"); return null; }
        var stack = seat.View().Stack;
        run.Done = run.Run.Count - stack.Count(x => run.Run.Contains(x.StackId));
        var added = stack.LastOrDefault(x => !run.Known.Contains(x.StackId));
        if (added != null) { Stop("new", added.DefinitionId, added.Controller); return null; }
        if (run.Done >= run.Count) { Stop("done"); return null; }
        if (pending is not PriorityActionRequest p) { Stop("choice"); return null; }
        if (p.MustAct) { Stop("must"); return null; }
        int pass = -1;
        for (int i = 0; i < p.Available.Length; i++) if (p.Available[i].Type == PriorityActionType.Pass) pass = i;
        // The run left the top without leaving the stack, or no pass is offered: nothing here is ours to do.
        if (pass < 0 || stack.Length == 0 || !run.Run.Contains(stack[^1].StackId)) { Stop("done"); return null; }
        var resp = Prompts.Answer(p, p.RequestId, new[] { pass }, Array.Empty<int[]>(), out var err);
        if (resp == null) { Stop("refused"); return Error(err!); }
        bool ok = true;
        var said = Take(p, resp, new[] { pass }, Array.Empty<int[]>(), back: false, watch: false, rest: null, ref ok);
        if (!ok) { Stop("refused"); return said; }
        return null;
    }

    private void Stop(string why, string? newDef = null, int newController = -1)
    {
        var run = _resolving!;
        var left = _game!.SeatHandle(HumanSeat).View().Stack.Count(x => run.Run.Contains(x.StackId));
        _stopped = (why, run.Run.Count - left, run.Def, newDef, newController);
        _resolving = null;
    }

    /// <summary>POST /api/always: {def, on}. Screen only: nothing the engine is told.</summary>
    private string AlwaysCall(JsonElement body)
    {
        lock (_lock)
        {
            if (_game == null) return Error("no game is running");
            string def = body.GetProperty("def").GetString()!;
            if (body.GetProperty("on").GetBoolean()) _always.Add(def); else _always.Remove(def);
            return Ok();
        }
    }

    private void WriteResolve(Utf8JsonWriter w, PlayerSeat seat)
    {
        var stack = seat.View().Stack;
        if (_resolving is { } going)
        {
            int left = stack.Count(x => going.Run.Contains(x.StackId));
            w.WriteStartObject("resolving");
            w.WriteString("def", going.Def);
            w.WriteNumber("done", going.Run.Count - left);
            w.WriteNumber("count", going.Count);
            w.WriteEndObject();
            if (left > 0) WriteRunLine(w, going.Def, going.Controller, stack.Length > 0 ? stack[^1].Kind : StackItemKind.TriggeredAbility, left,
                stack.Where(x => going.Run.Contains(x.StackId)).Select(x => x.StackId), null);
        }
        else if (TopRun(seat) is { } run)
        {
            var top = stack[^1];
            WriteRunLine(w, top.DefinitionId, top.Controller, top.Kind, run.All.Run,
                stack.TakeLast(run.All.Run).Select(x => x.StackId), run);
        }
        if (_stopped is { } s)
        {
            w.WriteStartObject("stopped");
            w.WriteString("why", s.Why);
            w.WriteNumber("done", s.Done);
            w.WriteString("def", s.Def);
            if (s.NewDef != null) { w.WriteString("newDef", s.NewDef); w.WriteNumber("newController", s.NewController); }
            w.WriteEndObject();
        }
    }

    private void WriteRunLine(Utf8JsonWriter w, string def, int controller, StackItemKind kind, int count,
        IEnumerable<int> ids, (StackPreview All, StackPreview One)? preview)
    {
        w.WriteStartObject("run");
        w.WriteString("def", def);
        w.WriteNumber("controller", controller);
        w.WriteString("kind", kind.ToString());
        w.WriteNumber("count", count);
        w.WriteBoolean("always", _always.Contains(def));
        w.WriteStartArray("ids");
        foreach (var id in ids) w.WriteNumberValue(id);
        w.WriteEndArray();
        if (preview is { } p)
        {
            WriteOutcome(w, "each", p.One);
            WriteOutcome(w, "all", p.All);
        }
        w.WriteEndObject();
    }

    /// <summary>The engine's preview as it gives it: nothing is added and no number is worked out here.</summary>
    private static void WriteOutcome(Utf8JsonWriter w, string name, StackPreview p)
    {
        w.WriteStartObject(name);
        w.WriteNumber("resolved", p.Resolved);
        w.WriteBoolean("complete", p.Complete);
        w.WriteStartArray("reasons");
        foreach (var reason in p.Reasons) { w.WriteStartObject(); w.WriteString("t", reason); w.WriteEndObject(); }
        w.WriteEndArray();
        w.WriteStartArray("players");
        foreach (var x in p.Players)
        {
            w.WriteStartObject();
            w.WriteNumber("seat", x.Seat);
            Change(w, "life", x.LifeBefore, x.LifeAfter);
            Change(w, "poison", x.PoisonBefore, x.PoisonAfter);
            Change(w, "hand", x.HandBefore, x.HandAfter);
            Change(w, "library", x.LibraryBefore, x.LibraryAfter);
            if (x.LoseReason != null) w.WriteString("lose", x.LoseReason);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        foreach (var (key, list) in new[] { ("gained", p.Gained), ("lost", p.Lost) })
        {
            w.WriteStartArray(key);
            foreach (var g in list)
            {
                w.WriteStartObject();
                w.WriteString("name", g.Name);
                w.WriteNumber("controller", g.Controller);
                w.WriteBoolean("token", g.IsToken);
                w.WriteNumber("count", g.Count);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        w.WriteStartArray("counters");
        foreach (var c in p.Counters)
        {
            w.WriteStartObject();
            w.WriteString("name", c.Name);
            w.WriteNumber("controller", c.Controller);
            w.WriteString("kind", c.Kind);
            Change(w, "n", c.Before, c.After);
            w.WriteNumber("count", c.Count);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartArray("waiting");
        foreach (var a in p.Waiting)
        {
            w.WriteStartObject();
            w.WriteString("name", a.SourceName);
            w.WriteNumber("controller", a.Controller);
            w.WriteNumber("count", a.Count);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    private static void Change(Utf8JsonWriter w, string name, int before, int after)
    {
        w.WriteStartArray(name);
        w.WriteNumberValue(before);
        w.WriteNumberValue(after);
        w.WriteEndArray();
    }
}
