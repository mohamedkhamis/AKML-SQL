using System.Linq;
using System.Threading.Tasks;
using AkmlSql.Web.Services;
using Xunit;

namespace AkmlSql.Web.Tests.Services;

/// <summary>
/// Spec 021 (web edition) -- M2 foundation. Covers <see cref="InMemoryIndexedDbAdapter"/>:
/// distinct stores are isolated, round-trips preserve values, deletes work, and clear
/// drops every record in the targeted store only.
/// </summary>
public sealed class InMemoryIndexedDbAdapterTests
{
    [Fact]
    public async Task Set_then_Get_returns_the_persisted_value()
    {
        var db = new InMemoryIndexedDbAdapter();
        await db.SetAsync("s1", "k1", "v1");

        Assert.Equal("v1", await db.GetAsync("s1", "k1"));
    }

    [Fact]
    public async Task Get_returns_null_for_an_unknown_key()
    {
        var db = new InMemoryIndexedDbAdapter();
        Assert.Null(await db.GetAsync("s1", "missing"));
    }

    [Fact]
    public async Task Delete_removes_the_record()
    {
        var db = new InMemoryIndexedDbAdapter();
        await db.SetAsync("s1", "k1", "v1");
        await db.DeleteAsync("s1", "k1");

        Assert.Null(await db.GetAsync("s1", "k1"));
    }

    [Fact]
    public async Task List_returns_every_record_in_the_store()
    {
        var db = new InMemoryIndexedDbAdapter();
        await db.SetAsync("s1", "a", "1");
        await db.SetAsync("s1", "b", "2");
        await db.SetAsync("s1", "c", "3");

        var entries = await db.ListAsync("s1");
        Assert.Equal(3, entries.Count);
        Assert.Equal(new[] { "1", "2", "3" }, entries.Select(e => e.Value).OrderBy(v => v));
    }

    [Fact]
    public async Task Stores_are_isolated_from_each_other()
    {
        var db = new InMemoryIndexedDbAdapter();
        await db.SetAsync("s1", "k", "v-s1");
        await db.SetAsync("s2", "k", "v-s2");

        Assert.Equal("v-s1", await db.GetAsync("s1", "k"));
        Assert.Equal("v-s2", await db.GetAsync("s2", "k"));
    }

    [Fact]
    public async Task Clear_drops_every_record_in_the_target_store_only()
    {
        var db = new InMemoryIndexedDbAdapter();
        await db.SetAsync("s1", "a", "1");
        await db.SetAsync("s2", "a", "1");

        await db.ClearAsync("s1");

        Assert.Equal(0, db.Count("s1"));
        Assert.Equal(1, db.Count("s2"));
    }

    /// <summary>
    /// Review R45: as in <c>akml-indexeddb.js</c>, a page whose user database was deleted ("Remove this browser's data") has
    /// no user stores until it starts again: its late writes neither land in the shared database nor bring the deleted one
    /// back, and the browser's own stores go on working.
    /// </summary>
    [Fact]
    public async Task After_the_selected_user_database_is_deleted_user_stores_are_shut_until_a_database_is_selected_again()
    {
        const string userDb = "AkmlSqlWeb.u.0123456789abcdef";
        var db = new InMemoryIndexedDbAdapter();
        await db.SelectUserDatabaseAsync(userDb);
        await db.SetAsync(StoreNames.Diagnostics, "ring", "before");
        await db.SetAsync(StoreNames.Connections, "engine", "{}");

        await db.DeleteUserDatabaseAsync(userDb);
        await db.SetAsync(StoreNames.Diagnostics, "ring", "late");
        var added = await db.AddAsync(StoreNames.EditorTabs, "set", "late");
        await db.DeleteAsync(StoreNames.Profiles, "p");
        await db.ClearAsync(StoreNames.SchemaEntries);

        Assert.False(added, "nothing was written");
        Assert.Null(db.SelectedUserDatabase);
        Assert.False(db.HasDatabase(userDb), "the deleted database is not created again");
        Assert.Equal(0, db.Count(StoreNames.SharedDatabase, StoreNames.Diagnostics));
        Assert.Equal(0, db.Count(StoreNames.SharedDatabase, StoreNames.EditorTabs));
        Assert.Null(await db.GetAsync(StoreNames.Diagnostics, "ring"));
        Assert.Empty(await db.ListAsync(StoreNames.Diagnostics));
        Assert.Equal("{}", await db.GetAsync(StoreNames.Connections, "engine"));

        // The next page start selects again (no user database after the removal): the stores are back.
        await db.SelectUserDatabaseAsync(null);
        await db.SetAsync(StoreNames.Diagnostics, "ring", "next start");
        Assert.Equal(1, db.Count(StoreNames.SharedDatabase, StoreNames.Diagnostics));
    }

    [Fact]
    public async Task Deleting_another_users_database_leaves_this_pages_stores_open()
    {
        const string mine = "AkmlSqlWeb.u.0123456789abcdef";
        const string theirs = "AkmlSqlWeb.u.fedcba9876543210";
        var db = new InMemoryIndexedDbAdapter();
        await db.SelectUserDatabaseAsync(mine);

        await db.DeleteUserDatabaseAsync(theirs);
        await db.SetAsync(StoreNames.Diagnostics, "ring", "mine");

        Assert.Equal(mine, db.SelectedUserDatabase);
        Assert.Equal(1, db.Count(mine, StoreNames.Diagnostics));
    }
}
