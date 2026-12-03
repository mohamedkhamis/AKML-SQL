using AkmlSql.Engine.Handlers.Team;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Handlers;

/// <summary>
/// UI review 2026-12-03, TM12: a session ended because the account was disabled or deleted told the user to sign in again,
/// which then fails with the generic sign-in failure. Those two say to ask an administrator instead.
/// </summary>
public sealed class TeamDtosEndedTextTests
{
    [Theory]
    [InlineData("disabled", "Your session has ended because the account was disabled. Ask an administrator.")]
    [InlineData("deleted", "Your session has ended because the account was deleted. Ask an administrator.")]
    [InlineData("idle", "Your session has ended because it was idle too long. Sign in again.")]
    [InlineData(null, "Your session has ended. Sign in again.")]
    public void An_account_that_can_no_longer_sign_in_is_not_told_to_sign_in_again(string? reason, string expected)
    {
        Assert.Equal(expected, TeamDtos.EndedText(reason));
    }
}
