using MtgEngine;

namespace MtgPlay;

/// <summary>
/// What an agent receives beside the request (P2): its seat number, its own seeded stream, and the engine's
/// <see cref="PlayerSeat"/> handle for that seat (View, Pending, Submit, CardFacts). Nothing else: no GameEngine, no
/// log, no runner reads. The runner keeps the engine.
/// </summary>
public sealed class AgentContext
{
    public int Seat { get; }
    public SplitMix64 Rng { get; }
    public PlayerSeat Me { get; }

    public AgentContext(int seat, SplitMix64 rng, PlayerSeat me)
    {
        Seat = seat;
        Rng = rng;
        Me = me;
    }
}

public interface IAgent
{
    string Name { get; }
    string Version { get; }
    /// <summary>The agent's named weight profile; null for agents without one (random-1, random-2).</summary>
    string? Profile { get; }

    DecisionResponse Decide(DecisionRequest request, AgentContext ctx);

    /// <summary>
    /// A follow-up the agent's own decision rule defines after the engine rejected its answer to the same request
    /// (random-1: the menace retry on blocks). Null = the agent has no follow-up: the runner records the rejection
    /// and ends the game agentError (P5). attempt counts from 1.
    /// </summary>
    DecisionResponse? FollowUp(DecisionRequest request, DecisionResponse rejected, string reason, int attempt, AgentContext ctx);
}

/// <summary>An agent cannot answer by its written rule: the game ends agentError with this message (never guessed).</summary>
public class AgentFailure : Exception
{
    public AgentFailure(string message) : base(message) { }
}

/// <summary>A request kind the agent has no rule for: the game fails with its name (never guessed).</summary>
public sealed class UnknownRequestKind : AgentFailure
{
    public string Kind { get; }
    public UnknownRequestKind(string kind) : base($"unknown request kind '{kind}'") { Kind = kind; }
}

public static class AgentRegistry
{
    public static readonly string[] Known = { RandomAgent.AgentName, Random2Agent.AgentName, BotV1Agent.AgentName, BotHardAgent.AgentName };

    /// <summary>A fresh agent for one seat of one game. bot-v1 and bot-hard play <paramref name="profile"/>, or profiles/default.json.</summary>
    public static IAgent Create(string name, BotProfile? profile = null) => name switch
    {
        RandomAgent.AgentName => new RandomAgent(),
        Random2Agent.AgentName => new Random2Agent(),
        BotV1Agent.AgentName => new BotV1Agent(profile ?? BotProfile.Default),
        BotHardAgent.AgentName => new BotHardAgent(profile ?? BotProfile.Default),
        _ => throw new ArgumentException($"unknown agent '{name}' (known: {string.Join(", ", Known)})"),
    };
}

/// <summary>Play's own version: the human seat's agentVersion in its records. Bumped with HANDOFF.md.</summary>
public static class PlayVersion
{
    public const string Current = "0.22.0";
}

/// <summary>
/// The human seat (ruling PLAY-2026-12-05-ui-slice1): a person answers through the browser page, so the runner never
/// asks this agent; <see cref="Runner.Session.Advance"/> stops at its requests instead. Its name and version go into
/// the record like any agent's (agent "human", agentVersion the Play version, profile null).
/// </summary>
public sealed class HumanAgent : IAgent
{
    public const string AgentName = "human";
    public string Name => AgentName;
    public string Version => PlayVersion.Current;
    public string? Profile => null;

    public DecisionResponse Decide(DecisionRequest request, AgentContext ctx) =>
        throw new AgentFailure("the human seat answers through its page, never through the runner");

    public DecisionResponse? FollowUp(DecisionRequest request, DecisionResponse rejected, string reason, int attempt, AgentContext ctx) => null;
}
