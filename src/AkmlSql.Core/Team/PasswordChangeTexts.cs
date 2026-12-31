namespace AkmlSql.Core.Team
{
    /// <summary>
    /// UI test 2026-12-29 (AD-2): what the engine answers to every other request while the account must choose a new password.
    /// Shared, so that the web edition can tell this refusal from the others and ask again after the change.
    /// </summary>
    public static class PasswordChangeTexts
    {
        public const string Due = "Change your password before you continue.";
    }
}
