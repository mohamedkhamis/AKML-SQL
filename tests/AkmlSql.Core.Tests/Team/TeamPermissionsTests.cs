using System.Linq;
using AkmlSql.Core.Team;
using Xunit;

namespace AkmlSql.Core.Tests.Team
{
    /// <summary>Spec 048 (T016): the permission ids, built-in roles and grant levels match data-model §1.4 and statement-classes.md.</summary>
    public class TeamPermissionsTests
    {
        [Fact]
        public void There_are_fifteen_unique_permissions_six_administration_and_nine_work()
        {
            Assert.Equal(15, TeamPermissions.All.Count);
            Assert.Equal(15, TeamPermissions.All.Distinct().Count());
            Assert.Equal(6, TeamPermissions.Administration.Count);
            Assert.Equal(9, TeamPermissions.Work.Count);
            Assert.All(TeamPermissions.Administration, id => Assert.True(TeamPermissions.IsAdministration(id)));
            Assert.All(TeamPermissions.Work, id => Assert.False(TeamPermissions.IsAdministration(id)));
        }

        [Fact]
        public void Built_in_roles_hold_the_data_model_permissions()
        {
            Assert.Equal(TeamPermissions.All, BuiltInRoles.PermissionsOf(BuiltInRoles.Administrator));
            Assert.Equal(TeamPermissions.Work, BuiltInRoles.PermissionsOf(BuiltInRoles.Developer));
            Assert.Equal(new[] { "run.read", "ai.use" }, BuiltInRoles.PermissionsOf(BuiltInRoles.Analyst));
            Assert.Empty(BuiltInRoles.PermissionsOf("custom-role"));
            Assert.True(BuiltInRoles.IsBuiltIn("analyst"));
            Assert.False(BuiltInRoles.IsBuiltIn("reporting"));
        }

        [Theory]
        [InlineData("read", new[] { "read" })]
        [InlineData("readWrite", new[] { "read", "data", "procedures" })]
        [InlineData("full", new[] { "read", "data", "schema", "procedures", "admin" })]
        [InlineData("bogus", new string[0])]
        public void Grant_levels_allow_the_contract_classes(string level, string[] classes)
        {
            Assert.Equal(classes, GrantLevels.ClassesOf(level));
        }

        [Fact]
        public void The_most_generous_grant_wins()
        {
            Assert.Equal("full", GrantLevels.MostGenerous(new[] { "read", "full", "readWrite" }));
            Assert.Equal("readWrite", GrantLevels.MostGenerous(new[] { "read", "readWrite" }));
            Assert.Equal("read", GrantLevels.MostGenerous(new[] { "read", null, "unknown" }));
            Assert.Null(GrantLevels.MostGenerous(new string?[0]));
        }

        [Theory]
        [InlineData("run.read", "Run read statements")]
        [InlineData("run.data", "Run data-change statements")]
        [InlineData("run.schema", "Run schema-change statements")]
        [InlineData("run.procedures", "Run procedures")]
        [InlineData("run.admin", "Run administration statements")]
        public void Statement_permission_labels_are_the_refusal_wording(string id, string label)
        {
            Assert.Equal(label, TeamPermissions.Label(id));
        }

        [Theory]
        [InlineData("read", "read only")]
        [InlineData("readWrite", "read and change data")]
        [InlineData("full", "full access")]
        public void Level_labels_are_the_refusal_wording(string level, string label)
        {
            Assert.Equal(label, GrantLevels.Label(level));
        }

        [Fact]
        public void Each_statement_class_maps_to_its_permission()
        {
            Assert.Equal(new[] { "run.read", "run.data", "run.schema", "run.procedures", "run.admin" },
                StatementClasses.All.Select(StatementClasses.PermissionFor));
            Assert.Equal(new[] { "read", "procedures" },
                StatementClasses.AllowedBy(new[] { "run.read", "run.procedures", "ai.use" }));
        }
    }
}
