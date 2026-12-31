using System.Collections.Generic;
using System.Linq;

namespace AkmlSql.Web.Services.Settings;

/// <summary>UI test 2026-12-29, CA-6: which sections of the Settings page have an open form with unsaved text. Cascaded by the page, told by <c>KeepShown</c>.</summary>
public sealed class SettingsHolds
{
    private readonly List<(object Owner, string Section, string? Row, string What)> _held = new();

    public void Hold(object owner, string section, string? row, string what) => _held.Add((owner, section, row, what));

    public void Release(object owner) => _held.RemoveAll(h => ReferenceEquals(h.Owner, owner));

    /// <summary>The ids of the sections and of their rows.</summary>
    public IReadOnlyCollection<string> Ids => _held.SelectMany(h => h.Row == null ? new[] { h.Section } : new[] { h.Section, h.Row }).ToHashSet();

    /// <summary>What the forms of <paramref name="sections"/> are for, as a question names it ("the AI agent").</summary>
    public IReadOnlyList<string> WhatIn(IEnumerable<string> sections) => _held.Where(h => sections.Contains(h.Section)).Select(h => h.What).ToList();
}
