namespace AkmlSql.Web.Shared.Grid;

/// <summary>UI test 2026-12-29 (GR-6, GR-7): what is known about the changes of an Apply that did not succeed. "Nothing was saved" is
/// true of the first three only.</summary>
public enum GridApplyFailureKind
{
    /// <summary>The server refused one change, which the grid names and marks.</summary>
    ChangeRefused,

    /// <summary>The Apply as a whole was refused (a permission, another connection): the message says why.</summary>
    Refused,

    /// <summary>It did not run: the tab has no database connection, or the AKML server cannot be reached.</summary>
    NoConnection,

    /// <summary>It did not run: the connection the rows were read on has ended, and the tab is connected again, or elsewhere.</summary>
    ConnectionEnded,

    /// <summary>It was sent and no answer came: the changes may have been saved.</summary>
    Unknown,
}

/// <summary>What a grid tells the page about a failed Apply: the footer's message and what is known.</summary>
public sealed record GridApplyFailure(string Message, GridApplyFailureKind Kind);
