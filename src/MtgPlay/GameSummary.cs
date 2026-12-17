using System.Globalization;
using System.Text;
using MtgEngine;

namespace MtgPlay;

/// <summary>
/// A plain-text account of one game for a person to read (ruling PLAY-2026-12-17-bot-v1-step2a: summaries of seeded
/// games, labelled combat stand-in while bot v1 plays one). Read from the engine's log only, as LogStats is: turn by
/// turn, the lands played, the spells cast, the attacks and blocks declared, combat damage to players and who left the
/// game; then each seat's final life. No rules logic: life comes from the engine's view, not from the damage here.
/// Byte-stable: invariant culture, "\n" line ends, fixed order (P6). Not a record: its wording may change freely.
/// </summary>
public static class GameSummary
{
    public static string Text(Runner.Setup setup, IAgent[] agents, GameResult r, IReadOnlyList<GameEvent> log, int[] finalLife)
    {
        int n = setup.SeatDecks.Count;
        string Name(string id) => setup.Cards.TryGet(id, out var d) && d != null ? d.Name : id;
        string Seat(int s) => s >= 0 && s < n ? $"seat {s} ({setup.SeatDecks[s].Name})" : $"seat {s}";
        var objects = new Dictionary<int, string>();   // object id -> definition id, from the log as it goes
        var sb = new StringBuilder();
        var inv = CultureInfo.InvariantCulture;
        sb.Append(inv, $"game seed {r.Seed}: {r.EndedBy}");
        sb.Append(r.Winner is int w ? $", {Seat(w)} won" : "");
        sb.Append(inv, $", {r.Turns} turns\n");
        for (int s = 0; s < n; s++)
            sb.Append(inv, $"  {Seat(s)}: {agents[s].Name} {agents[s].Version}{(agents[s].Profile is string p ? $" profile {p}" : "")}, commander {setup.SeatDecks[s].CommanderName}\n");
        if (agents.Any(a => a.Name == BotV1Agent.AgentName))
            sb.Append("  note: ").Append(CombatStandIn.Note).Append('\n');

        int turn = 0;
        var line = new List<string>();
        void Flush()
        {
            if (turn > 0 && line.Count > 0) sb.Append(inv, $"turn {turn}: ").Append(string.Join("; ", line)).Append('\n');
            line.Clear();
        }
        string Obj(int id) => objects.TryGetValue(id, out var d) ? Name(d) : $"#{id}";
        foreach (var e in log)
        {
            switch (e)
            {
                case TurnStartedEvent t:
                    Flush();
                    turn = t.TurnNumber;
                    line.Add($"{Seat(t.ActivePlayer)}'s turn");
                    break;
                case ObjectMovedZoneEvent m:
                    objects[m.NewObject.Id] = m.NewObject.DefinitionId;
                    break;
                case TokenCreatedEvent tc:
                    objects[tc.Token.Id] = tc.Token.DefinitionId;
                    line.Add($"token {Name(tc.Token.DefinitionId)} for seat {tc.Token.ControllerIndex}");
                    break;
                case LandPlayedEvent lp:
                    line.Add($"seat {lp.PlayerIndex} played a land");
                    break;
                case SpellCastEvent c:
                    line.Add($"seat {c.Controller} cast {Name(c.DefinitionId)}{(c.AsAdventure ? " (adventure)" : "")}{(c.FromCommandZone ? " from the command zone" : "")}");
                    break;
                case AttackersDeclaredEvent a when a.Assignments.Length > 0:
                    line.Add($"seat {a.AttackingPlayer} attacked with " + string.Join(", ",
                        a.Assignments.Select(x => $"{Obj(x.AttackerId)} at seat {x.DefenderPlayerIndex}")));
                    break;
                case BlockersDeclaredEvent b when b.Assignments.Length > 0:
                    line.Add($"seat {b.DefendingPlayer} blocked: " + string.Join(", ",
                        b.Assignments.Select(x => $"{Obj(x.BlockerId)} blocks {Obj(x.AttackerId)}")));
                    break;
                case DamageDealtEvent d when d.IsCombat && d.RecipientPlayerIndex is int to:
                    line.Add($"{Obj(d.SourceObjectId)} dealt {d.Amount} combat damage to seat {to}");
                    break;
                case PlayerLostEvent pl:
                    line.Add($"seat {pl.PlayerIndex} lost ({pl.Reason})");
                    break;
                case PlayerLeftEvent pf:
                    line.Add($"seat {pf.PlayerIndex} left the game");
                    break;
            }
        }
        Flush();
        sb.Append("final life: ").Append(string.Join(", ", Enumerable.Range(0, n).Select(s => $"seat {s} {finalLife[s].ToString(inv)}"))).Append('\n');
        return sb.ToString();
    }
}
