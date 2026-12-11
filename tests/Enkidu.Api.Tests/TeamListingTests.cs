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
    public void A_spaces_own_sandbox_settings_are_shown_and_others_are_not()
    {
        var spaces = new SpaceList(
            [
                new SpaceInfo(Guid.NewGuid(), "plain", "Plain.", null, null),
                new SpaceInfo(Guid.NewGuid(), "web", "Web.", null, "/srv/web", "required", SandboxNetwork: true),
                new SpaceInfo(Guid.NewGuid(), "local", "Local.", null, null, SandboxNetwork: false),
            ],
            []);

        Assert.Equal(
            ["plain  Plain.", "web  Web. [/srv/web] [sandbox: required] [network]", "local  Local. [no network]"],
            SpaceListing.Lines(spaces));
    }

    [Theory]
    [InlineData("off", true, null, false, "Sandbox: off. Commands, custom tools and MCP servers run with your own rights.")]
    [InlineData("required", false, "No bwrap.", false, "Sandbox: required and not available, so commands are refused. No bwrap.")]
    [InlineData("auto", false, "No bwrap.", false, "Sandbox: not available, so commands run with your own rights. No bwrap.")]
    [InlineData("auto", true, null, true, "Sandbox: auto, on, without network unless a space says otherwise, at most 2048 MB and 512 processes a run.")]
    [InlineData("required", true, null, false, "Sandbox: required, on, without network unless a space says otherwise, no memory or process limits (no user systemd manager).")]
    public void The_status_says_whether_what_runs_is_confined(string mode, bool available, string? reason, bool limits, string line)
    {
        var status = new ServiceStatus("1.2.3", 1, 42, new SandboxStatus(mode, false, available, reason, limits, 2048, 512));

        Assert.Equal(["enkidu 1.2.3, service process 42, API version 1", line], StatusListing.Lines(status));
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
