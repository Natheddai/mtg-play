using MtgEngine;

namespace MtgPlay;

/// <summary>
/// P2: the runner's side of the engine, and nothing an agent can reach. Agents hold only a <see cref="PlayerSeat"/>
/// (in <see cref="AgentContext"/>); the runner holds the <see cref="GameEngine"/> and reads, through here, only the
/// runner members of the engine's player surface (PLAYER_API.md §1): Status, VerifyReplay, the views it routes by, and
/// Log (which the record's counts and logDigest read). The engine's GameState is no longer public (0.3.32).
/// </summary>
public static class EngineAccess
{
    public static bool IsGameOver(GameEngine e) => e.Status.IsGameOver;
    public static int TurnNumber(GameEngine e) => e.Status.TurnNumber;
    public static int? Winner(GameEngine e) => e.Status.Winner;

    /// <summary>The seat a request is pending for (PendingFor, seat by seat), or null when none is.</summary>
    public static (int Seat, DecisionRequest Request)? PendingRequest(GameEngine e, int seats)
    {
        for (int s = 0; s < seats; s++)
            if (e.PendingFor(s) is DecisionRequest r) return (s, r);
        return null;
    }

    /// <summary>The outcome of the engine's single rebuild-from-log (P4).</summary>
    public readonly record struct ReplayOutcome(bool Ok, string? FirstDifference);

    /// <summary>
    /// P4: GameEngine.VerifyReplay rebuilds the game from its log once and compares it with the current state. A
    /// verify that throws is a replay failure too (Ok false, which fails the run), never swallowed as a pass.
    /// </summary>
    public static ReplayOutcome Replay(GameEngine e)
    {
        try
        {
            var r = e.VerifyReplay();
            return new ReplayOutcome(r.Equal, r.FirstDifference);
        }
        catch (Exception ex) { return new ReplayOutcome(false, "threw " + ex.GetType().Name); }
    }

    /// <summary>
    /// Per seat (life, hasLost or hasLeft) of the engine's current state, from the public part of a view (every
    /// seat's life is public; seat 0's view is used, any seat's gives the same SeatView list).
    /// </summary>
    public static (int Life, bool Out)[] FinalSeats(GameEngine e) =>
        e.ViewFor(0).Seats.Select(s => (s.Life, s.HasLost || s.HasLeft)).ToArray();
}
