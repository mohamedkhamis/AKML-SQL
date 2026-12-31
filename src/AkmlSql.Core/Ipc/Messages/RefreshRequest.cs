using MessagePack;

namespace AkmlSql.Core.Ipc.Messages
{
    [MessagePackObject]
    public class RefreshRequest : ISessionScoped
    {
        [Key(0)]
        public string SessionId { get; set; } = string.Empty;
    }
}
