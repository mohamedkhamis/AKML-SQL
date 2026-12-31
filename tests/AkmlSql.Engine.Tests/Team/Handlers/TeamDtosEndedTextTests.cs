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
    // UI test 2026-12-29, SI-13: "the password was changed. Sign in again." sent the person to a password that no longer works.
    [InlineData("password_reset", "Your session has ended because an administrator reset your password. Ask them for the temporary password and sign in with it.")]
    [InlineData("password_changed", "Your session has ended because the password was changed. Sign in again.")]
    // AD-22: shown only where the person did not press Sign out: in another tab, or in a browser whose session they ended.
    [InlineData("signed_out", "Your session has ended because you signed out in another tab or browser. Sign in again.")]
    [InlineData("restored", "Your session has ended because the Team data was restored from a backup. Anything saved after that backup is gone, including a new password. Sign in again.")]
    [InlineData("unknown", "Your session has ended. Sign in again.")]
    [InlineData(null, "Your session has ended. Sign in again.")]
    public void An_account_that_can_no_longer_sign_in_is_not_told_to_sign_in_again(string? reason, string expected)
    {
        Assert.Equal(expected, TeamDtos.EndedText(reason));
    }
}
