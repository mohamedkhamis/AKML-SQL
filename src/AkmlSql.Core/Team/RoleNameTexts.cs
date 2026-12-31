namespace AkmlSql.Core.Team
{
    /// <summary>
    /// UI test 2026-12-29 (AD-34): what the engine says about a role's name. Shared, so that the role editor can tell these from
    /// the other refusals of a save and show them by the Name box.
    /// </summary>
    public static class RoleNameTexts
    {
        public const string Rule = "A role name has 1 to 64 characters.";
        public const string Taken = "A role with this name already exists.";

        public static bool IsAboutName(string? problem) => problem == Rule || problem == Taken;
    }
}
