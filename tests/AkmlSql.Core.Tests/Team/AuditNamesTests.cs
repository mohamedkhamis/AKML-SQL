using System;
using System.Linq;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using Xunit;

namespace AkmlSql.Core.Tests.Team
{
    /// <summary>UI test 2026-12-29, AD-5: entries of an engine that wrote ids only are named from the Directory.</summary>
    public class AuditNamesTests
    {
        private static readonly AuditNames Names = new AuditNames(
            new[]
            {
                new DirectoryUserDto { Id = "u1", Username = "newbie", DisplayName = "Nora Newbie" },
                new DirectoryUserDto { Id = "u2", Username = "gone", DisplayName = "Gone Person", IsDeleted = true },
            },
            new[] { new RoleDto { Id = "r1", Name = "Report reader" }, new RoleDto { Id = "analyst", Name = "Analyst" } });

        private static AuditEntryDto Entry(string name, string? target, string? details = null) =>
            new AuditEntryDto { Event = name, Outcome = "succeeded", Target = target, Details = details };

        [Theory]
        [InlineData("user:u1", null, "Nora Newbie (newbie)")]
        [InlineData("user:u2", null, "gone (deleted account)")]
        [InlineData("user:u1", "{\"targetName\":\"Old Name (old)\"}", "Nora Newbie (newbie)")]   // as the Users page names the person now
        [InlineData("user:u9", "{\"targetName\":\"Written (written)\"}", "Written (written)")]
        [InlineData("user:u9", null, null)]
        [InlineData("role:r1", null, "Report reader")]
        [InlineData("role:r9", "{\"before\":{\"Name\":\"Was here\"},\"after\":null}", "Was here")]
        [InlineData("folder:f1", "{\"before\":null,\"after\":{\"Name\":\"Month end\"}}", "Month end")]
        [InlineData("dbo.Orders", "{\"table\":\"Orders\"}", null)]
        [InlineData("AKML-Team-20261229.akmlbackup", "{\"name\":\"x\"}", null)]
        [InlineData(null, "not json", null)]
        public void The_target_is_named(string? target, string? details, string? expected) =>
            Assert.Equal(expected, Names.Target(Entry("user.disabled", target, details)));

        [Fact]
        public void Both_kinds_of_grant_lists_are_read()
        {
            var connection = Entry("connection.grants_changed", "connection:c1",
                "{\"before\":[{\"type\":\"role\",\"id\":\"analyst\",\"level\":\"read\"},{\"type\":\"user\",\"id\":\"u2\",\"level\":\"full\"}]," +
                "\"after\":[{\"type\":\"role\",\"id\":\"analyst\",\"level\":\"readWrite\"},{\"type\":\"user\",\"id\":\"u1\",\"level\":\"read\"}],\"reason\":null}");
            var folder = Entry("folder.grants_changed", "folder:f1",
                "{\"before\":[{\"PrincipalType\":\"role\",\"PrincipalId\":\"r1\",\"Access\":\"edit\"}],\"after\":[]}");

            Assert.Equal(new[]
            {
                "Added: Nora Newbie (newbie), read only",
                "Changed: Analyst (role), read only before, read and change data now",
                "Removed: gone (deleted account), full access before",
            }, Names.Changes(connection).Select(c => c.ToString()));
            Assert.Equal(new[] { "Removed: Report reader (role), can edit before" }, Names.Changes(folder).Select(c => c.ToString()));
        }

        [Theory]
        [InlineData("connection.grants_changed", "{\"before\":[{\"type\":\"role\",\"id\":\"r1\",\"level\":\"read\"}],\"after\":null,\"reason\":\"The connection was not found.\"}")]
        [InlineData("connection.grants_changed", "[]")]
        [InlineData("connection.grants_changed", "{\"before\":7,\"after\":[7,null,{\"type\":\"role\"}]}")]
        [InlineData("user.updated", "{\"before\":\"x\",\"after\":{\"roles\":[7]}}")]
        [InlineData("user.created", null)]
        [InlineData("sign_in", "{\"before\":[],\"after\":[]}")]
        public void A_refused_or_unreadable_change_lists_nothing(string name, string? details) =>
            Assert.Empty(Names.Changes(Entry(name, null, details)));

        // UI test 2026-12-29, AD-21: a role that was refused has no id, so the entry holds the name that was typed.
        [Theory]
        [InlineData("role.created", "refused", "role:Night shift", "{\"after\":null,\"copiedFrom\":null}", "Night shift")]
        [InlineData("role.created", "refused", "role:analyst", "{\"after\":null,\"copiedFrom\":null}", "analyst")]
        [InlineData("role.created", "refused", "role:r1", "{\"after\":null,\"copiedFrom\":\"r1\"}", "Copy of Report reader")]
        [InlineData("role.created", "refused", "role:", "{\"after\":null,\"copiedFrom\":null}", null)]
        [InlineData("role.created", "succeeded", "role:r9", null, null)]
        [InlineData("role.updated", "refused", "role:r1", null, "Report reader")]
        [InlineData("role.deleted", "refused", "role:r9", null, null)]
        public void A_refused_role_is_named_as_it_was_typed(string name, string outcome, string target, string? details, string? expected)
        {
            var entry = Entry(name, target, details);
            entry.Outcome = outcome;
            Assert.Equal(expected, Names.Target(entry));
        }

        [Fact]
        public void A_change_that_was_too_long_to_keep_says_so() =>
            Assert.Equal(new[] { "Details: too long to be kept" },
                Names.Changes(Entry("folder.grants_changed", "folder:f1", "{\"omitted\":true,\"targetName\":\"Big\"}")).Select(c => c.ToString()));

        [Fact]
        public void An_id_nothing_names_stays_visible()
        {
            var entry = Entry("user.created", "user:u1", "{\"username\":\"newbie\",\"roles\":[\"r1\",\"r9\"]}");
            Assert.Equal(new[] { "Role: Report reader", "Role: r9" }, Names.Changes(entry).Select(c => c.ToString()));
        }
    }
}
