using System.Text.RegularExpressions;

namespace AkmlSql.Engine;

/// <summary>
/// UI test 2026-12-29, SI-4: what went wrong with a file, without its folder. In Team mode that folder holds the internal id
/// of the account, and the reader may sit at another computer.
/// </summary>
internal static class FileErrorText
{
    internal static string For(Exception ex) => ex is IOException or UnauthorizedAccessException
        ? Regex.Replace(ex.Message, @"'(?:[A-Za-z]:|\\\\).*[\\/]([^\\/]+)'", "'$1'")
        : ex.Message;
}
