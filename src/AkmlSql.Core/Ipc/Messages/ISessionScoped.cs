namespace AkmlSql.Core.Ipc.Messages
{
    /// <summary>
    /// Spec 048 (research R10, contracts/authorization.md §5): a message that names an engine session (a query tab). In Team
    /// mode the engine refuses a request naming a session another account owns, before any handler runs; a foreign session reads
    /// as absent. Every type in this namespace with a <c>SessionId</c> implements it, and a test keeps it that way
    /// (<c>SessionScopedRatchetTests</c>). Implementing it changes no MessagePack key.
    /// </summary>
    public interface ISessionScoped
    {
        /// <summary>The engine session the message names; null or empty when it names none.</summary>
        string? SessionId { get; }
    }
}
