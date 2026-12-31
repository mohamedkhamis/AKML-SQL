namespace AkmlSql.Web.Services;

/// <summary>
/// UI test 2026-12-29, SI-18: a password copied from a message often brings a space with it. It is sent as it was typed, because a
/// space can belong to a password, but a refusal then points it out.
/// </summary>
internal static class PasswordSpaces
{
    public const string Hint = "The password you entered had a space at its start or end. If you pasted it, enter it again without the space.";

    public static bool Around(string password) =>
        password.Length > 0 && (char.IsWhiteSpace(password[0]) || char.IsWhiteSpace(password[^1]));
}
