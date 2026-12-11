using System.Linq;
using System.Reflection;
using AkmlSql.Core.Ipc.Messages;
using Xunit;

namespace AkmlSql.Core.Tests.Ipc
{
    /// <summary>
    /// Spec 048 (T015, contracts/authorization.md §5): a ratchet. Every message type that names an engine session (a public
    /// string <c>SessionId</c>) implements <see cref="ISessionScoped"/>, so the router can refuse a session another Team-mode
    /// account owns before any handler runs. A new DTO with a SessionId that forgets the interface fails here.
    /// </summary>
    public class SessionScopedRatchetTests
    {
        [Fact]
        public void Every_message_type_with_a_session_id_is_session_scoped()
        {
            var missing = typeof(ISessionScoped).Assembly.GetTypes()
                .Where(t => t.IsClass && t.Namespace == "AkmlSql.Core.Ipc.Messages")
                .Where(t => t.GetProperty("SessionId", BindingFlags.Public | BindingFlags.Instance)?.PropertyType == typeof(string))
                .Where(t => !typeof(ISessionScoped).IsAssignableFrom(t))
                .Select(t => t.Name)
                .OrderBy(n => n)
                .ToArray();

            Assert.True(missing.Length == 0, "Implement ISessionScoped on: " + string.Join(", ", missing));
        }

        [Fact]
        public void The_ratchet_sees_the_request_types_that_matter()
        {
            Assert.IsAssignableFrom<ISessionScoped>(new ExecuteQueryRequest());
            Assert.IsAssignableFrom<ISessionScoped>(new ApplyChangesRequest());
            Assert.IsAssignableFrom<ISessionScoped>(new ConnectionInfo());
            Assert.IsAssignableFrom<ISessionScoped>(new ListDatabasesRequest());
            Assert.IsAssignableFrom<ISessionScoped>(new SchemaPhaseARequest());
        }
    }
}
