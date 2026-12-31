namespace AkmlSql.Core.Team
{
    /// <summary>
    /// UI test 2026-12-29 (AD-34): what the engine says about one field of an account. Shared, so that the user editor can tell
    /// these from the other refusals of a save and show each one by its own box.
    /// </summary>
    public static class AccountFieldTexts
    {
        public const string UsernameRule = "Use 3 to 64 characters: letters A to Z, digits 0 to 9, '.', '_', '-' and '@'.";
        public const string UsernameTaken = "That username is taken.";
        public const string DisplayNameRule = "Enter a display name of at most 100 characters.";
        public const string EmailRule = "Use at most 254 characters for the email.";
        public const string RoleRequired = "Give the account at least one role.";
    }
}
