using AkmlSql.Core.Team;
using Xunit;

namespace AkmlSql.Core.Tests.Team;

/// <summary>
/// UI review 2026-12-03, TM12: a refused SELECT … INTO is named as such, so the message does not read as if plain SELECT
/// were not allowed.
/// </summary>
public sealed class StatementRefusalTextsTests
{
    [Fact]
    public void A_select_refused_for_creating_a_table_is_named_select_into()
    {
        var text = StatementRefusalTexts.MissingPermission(1, "SELECT", StatementClasses.Schema);

        Assert.StartsWith("Line 1: SELECT INTO needs the \"", text);
        Assert.True(StatementRefusalTexts.IsRefusalText(text));
    }

    [Fact]
    public void A_select_refused_for_changing_data_says_it_writes_data()
    {
        // SELECT … INTO, or a PostgreSQL SELECT whose WITH deletes or updates: both are classed Data with the verb SELECT.
        var text = StatementRefusalTexts.MissingPermission(1, "SELECT", StatementClasses.Data);

        Assert.StartsWith("Line 1: A SELECT that writes data needs the \"Run data-change statements\" permission.", text);
        Assert.True(StatementRefusalTexts.IsRefusalText(text));
    }

    [Fact]
    public void Other_verbs_keep_their_name()
    {
        Assert.StartsWith("Line 3: UPDATE needs the \"", StatementRefusalTexts.MissingPermission(3, "UPDATE", StatementClasses.Data));
        Assert.StartsWith("Line 2: SELECT needs the \"", StatementRefusalTexts.MissingPermission(2, "SELECT", StatementClasses.Procedures));
    }
}
