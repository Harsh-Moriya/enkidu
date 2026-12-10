using Enkidu.Cli;
using Enkidu.Contracts;

namespace Enkidu.Api.Tests;

public sealed class TeamListingTests
{
    // An escape sequence in a file anyone can write would otherwise reach the terminal and could restyle or rewrite it.
    private const string Steering = "Writes\u001b]0;owned\u0007 things\u001b[2J";

    [Fact]
    public void An_agent_and_a_problem_are_listed_without_what_would_steer_the_terminal()
    {
        var agents = new AgentList(
            [new AgentInfo(Guid.NewGuid(), "writer", Steering, null, null, null, Orchestrator: false)],
            [new AgentProblem("bad\u001b[1m", Steering)]);

        Assert.Equal(["writer  Writes]0;owned things[2J", "(Problem: bad[1m. Writes]0;owned things[2J)"], AgentListing.Lines(agents));
    }

    [Fact]
    public void A_space_and_a_problem_are_listed_without_what_would_steer_the_terminal()
    {
        var spaces = new SpaceList(
            [new SpaceInfo(Guid.NewGuid(), "work", Steering, null, null)],
            [new SpaceProblem("bad", Steering)]);

        Assert.Equal(["work  Writes]0;owned things[2J", "(Problem: bad. Writes]0;owned things[2J)"], SpaceListing.Lines(spaces));
    }
}
