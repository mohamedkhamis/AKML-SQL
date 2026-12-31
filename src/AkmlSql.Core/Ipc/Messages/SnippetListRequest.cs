using MessagePack;

namespace AkmlSql.Core.Ipc.Messages
{
    [MessagePackObject]
    public class SnippetListRequest
    {
        [Key(0)]
        public string Query { get; set; } = string.Empty;

        [Key(1)]
        public string? Context { get; set; }

        [Key(2)]
        public bool HasSelection { get; set; }

        [Key(3)]
        public int SourceFilter { get; set; } // 0=All, 1=Personal, 2=Team, 3=BuiltIn

        [Key(4)]
        public string? CategoryFilter { get; set; }

        /// <summary>Spec 042: <c>DatabaseKind</c> of the snippets wanted; 0 (SQL Server) when absent.</summary>
        [Key(5)]
        public int Kind { get; set; }

        /// <summary>The snippet manager needs the source document; completion keeps the compact default.</summary>
        [Key(6)] public bool IncludeContent { get; set; }
    }
}
