using System;
using MessagePack;

namespace AkmlSql.Core.Ipc.Messages
{
    // Spec 048 (team.v1) — what follows the user. Keys exactly as specs/048-web-user-management/contracts/ipc-team.md §4.6;
    // append-only from here on.

    /// <summary>Web → Engine (271): the account's settings document (the settings export envelope, research R18).</summary>
    [MessagePackObject]
    public class PreferencesRequest
    {
        /// <summary><c>get</c> or <c>set</c>.</summary>
        [Key(0)] public string Action { get; set; } = "get";

        /// <summary>Only <see cref="PreferenceKeys.Settings"/> today.</summary>
        [Key(1)] public string Key { get; set; } = PreferenceKeys.Settings;

        /// <summary><c>set</c>: at most 1 MB.</summary>
        [Key(2)] public string? Json { get; set; }

        /// <summary><c>set</c>: the version the browser last read (it refuses nothing; the reply always holds what is stored).</summary>
        [Key(3)] public DateTimeOffset? BaseUpdatedUtc { get; set; }

        /// <summary>
        /// <c>set</c>: the settings that were changed, as a JSON merge patch (RFC 7386) over the document's <c>sections</c>. The
        /// engine puts it into the document it holds, so every other setting keeps what the account has; <see cref="Json"/> is
        /// stored only when there is none yet. Null (an older page): <see cref="Json"/> replaces the document.
        /// </summary>
        [Key(4)] public string? Patch { get; set; }
    }

    public static class PreferenceKeys
    {
        public const string Settings = "settings";
    }

    /// <summary>Engine → Web (272).</summary>
    [MessagePackObject]
    public class PreferencesResponse
    {
        [Key(0)] public bool Ok { get; set; }

        [Key(1)] public string? Json { get; set; }

        [Key(2)] public DateTimeOffset? UpdatedUtc { get; set; }
    }

    /// <summary>Web → Engine (273): publish or remove team styles and snippets (team.publish), or list them (anyone signed in).</summary>
    [MessagePackObject]
    public class TeamContentRequest
    {
        /// <summary>One of <see cref="TeamContentActions"/>.</summary>
        [Key(0)] public string Action { get; set; } = TeamContentActions.List;

        /// <summary>The style or snippet to publish or remove.</summary>
        [Key(1)] public string? Name { get; set; }

        /// <summary>
        /// Publish a style also when the team has another one with its name; false is refused with <see cref="TeamContentResponse.Exists"/>.
        /// A page from before this key sends none and replaces, as before.
        /// </summary>
        [Key(2)] public bool? Replace { get; set; }
    }

    public static class TeamContentActions
    {
        public const string List = "list";
        public const string PublishStyle = "publishStyle";
        public const string UnpublishStyle = "unpublishStyle";
        public const string PublishSnippet = "publishSnippet";
        public const string UnpublishSnippet = "unpublishSnippet";
    }

    /// <summary>Engine → Web (274).</summary>
    [MessagePackObject]
    public class TeamContentResponse
    {
        [Key(0)] public bool Ok { get; set; }

        [Key(1)] public string? Message { get; set; }

        [Key(2)] public string[] Styles { get; set; } = Array.Empty<string>();

        [Key(3)] public string[] Snippets { get; set; } = Array.Empty<string>();

        /// <summary>Not published: the team's style of that name is a different one, and <see cref="TeamContentRequest.Replace"/> was false.</summary>
        [Key(4)] public bool Exists { get; set; }
    }
}
