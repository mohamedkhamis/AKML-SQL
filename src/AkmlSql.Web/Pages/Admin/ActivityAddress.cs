using System.Globalization;
using System.Text;

namespace AkmlSql.Web.Pages.Admin;

/// <summary>
/// The filters of Administration › Activity as the form holds them: <see cref="To"/> is the minute that was typed, and
/// <see cref="Events"/> are the event ids with a comma between them.
/// </summary>
public sealed record ActivityFilter(
    string User = "", string Events = "", bool FailedOnly = false, string Connection = "", DateTime? From = null, DateTime? To = null, string Text = "")
{
    public string[] EventIds => Events.Split(',', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The same search, in whatever order its events were chosen.</summary>
    public bool Asks(ActivityFilter other) =>
        this with { Events = "" } == other with { Events = "" } && new HashSet<string>(EventIds, StringComparer.Ordinal).SetEquals(other.EventIds);
}

/// <summary>
/// UI test 2026-12-29, AD-42: what the address of Administration › Activity says — the tab, the applied filters, the page of
/// entries and the text that finds a person — so Back from a person's history, a reload or a bookmark shows it again.
/// </summary>
/// <param name="Skip">How many entries come before the page.</param>
/// <param name="UpTo">The snapshot the page belongs to. Only with <paramref name="Skip"/>: the first page always shows the newest entries.</param>
/// <param name="Find">The text in the box above the people.</param>
public sealed record ActivityAddress(string Tab, ActivityFilter Filter, int Skip = 0, long? UpTo = null, string Find = "")
{
    public const string Page = "admin/activity";
    public const string Audit = "audit", History = "history", Saved = "saved";

    /// <summary>IIS answers 404 to a query of more than 2,048 characters, and a reload sends the address to the server.</summary>
    private const int MaxLength = 1800;

    private const string Minute = "yyyy-MM-ddTHH:mm";

    /// <summary>The address, without what is as it is when the page opens. Filters that do not fit are left out as a whole: half of them would be another search.</summary>
    public string Path
    {
        get
        {
            var path = Write(Filter, Skip, UpTo);
            return path.Length <= MaxLength ? path : Write(new ActivityFilter(), 0, null);
        }
    }

    private string Write(ActivityFilter filter, int skip, long? upTo)
    {
        var path = new StringBuilder(Page);
        void Add(string name, string? value)
        {
            if (!string.IsNullOrEmpty(value)) path.Append(path.Length == Page.Length ? '?' : '&').Append(name).Append('=').Append(Uri.EscapeDataString(value));
        }
        Add("tab", Tab == Audit ? null : Tab);
        Add("user", filter.User);
        Add("events", filter.Events);
        Add("outcome", filter.FailedOnly ? "failed" : null);
        Add("connection", filter.Connection);
        Add("from", filter.From?.ToString(Minute, CultureInfo.InvariantCulture));
        Add("to", filter.To?.ToString(Minute, CultureInfo.InvariantCulture));
        Add("text", filter.Text);
        if (skip > 0)
        {
            Add("skip", skip.ToString(CultureInfo.InvariantCulture));
            Add("upto", upTo?.ToString(CultureInfo.InvariantCulture));
        }
        Add("find", Find.Length <= 200 ? Find : null);
        return path.ToString();
    }

    /// <summary>Reads an address. Anybody can type one, so what makes no sense in it counts as not said.</summary>
    public static ActivityAddress Read(string uri)
    {
        var said = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var query = uri.Split('#')[0];
        var start = query.IndexOf('?');
        foreach (var pair in start < 0 ? Array.Empty<string>() : query[(start + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var at = pair.IndexOf('=');
            if (at > 0) said.TryAdd(Uri.UnescapeDataString(pair[..at]), Uri.UnescapeDataString(pair[(at + 1)..].Replace('+', ' ')).Trim());
        }
        string Text(string name) => said.GetValueOrDefault(name) ?? "";
        DateTime? Moment(string name) => DateTime.TryParseExact(Text(name), Minute, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at : null;

        var from = Moment("from");
        var to = Moment("to");
        if (from > to) from = to = null;
        var events = Text("events").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal);
        var skip = int.TryParse(Text("skip"), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;
        return new ActivityAddress(
            Text("tab") is History or Saved ? Text("tab") : Audit,
            new ActivityFilter(Text("user"), string.Join(",", events), Text("outcome") == "failed", Text("connection"), from, to, Text("text")),
            skip,
            skip > 0 && long.TryParse(Text("upto"), NumberStyles.None, CultureInfo.InvariantCulture, out var snapshot) ? snapshot : null,
            Text("find"));
    }
}
