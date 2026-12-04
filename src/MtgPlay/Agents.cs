using MtgEngine;

namespace MtgPlay;

/// <summary>What an agent receives beside the request: its seat, its own seeded stream, and the P2 adapter.</summary>
public sealed class AgentContext
{
    public int Seat { get; }
    public SplitMix64 Rng { get; }
    public EngineAccess Access { get; }

    public AgentContext(int seat, SplitMix64 rng, EngineAccess access)
    {
        Seat = seat;
        Rng = rng;
        Access = access;
    }
}

public interface IAgent
{
    string Name { get; }
    string Version { get; }
    /// <summary>The agent's named weight profile; null for agents without one (random-1).</summary>
    string? Profile { get; }

    DecisionResponse Decide(DecisionRequest request, AgentContext ctx);

    /// <summary>
    /// A follow-up the agent's own decision rule defines after the engine rejected its answer to the same request
    /// (random-1: the menace retry on blocks). Null = the agent has no follow-up: the runner records the rejection
    /// and ends the game agentError (P5). attempt counts from 1.
    /// </summary>
    DecisionResponse? FollowUp(DecisionRequest request, DecisionResponse rejected, string reason, int attempt, AgentContext ctx);
}

/// <summary>A request kind the agent has no rule for: the game fails with its name (never guessed).</summary>
public sealed class UnknownRequestKind : Exception
{
    public string Kind { get; }
    public UnknownRequestKind(string kind) : base($"unknown request kind '{kind}'") { Kind = kind; }
}

public static class AgentRegistry
{
    public static readonly string[] Known = { RandomAgent.AgentName };

    public static IAgent Create(string name) => name switch
    {
        RandomAgent.AgentName => new RandomAgent(),
        _ => throw new ArgumentException($"unknown agent '{name}' (known: {string.Join(", ", Known)})"),
    };
}
