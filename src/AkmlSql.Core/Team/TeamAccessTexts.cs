namespace AkmlSql.Core.Team
{
    /// <summary>What the engine answers in Team mode where the web edition has to recognise the answer, not only show it.</summary>
    public static class TeamAccessTexts
    {
        /// <summary>
        /// The request came without a valid sign-in session. The engine sends it and closes the connection after it, so it reaches
        /// the browser on a link that is still open (UI test 2026-12-29, SI-4).
        /// </summary>
        public const string SessionEnded = "Your session has ended. Sign in again.";
    }
}
