using System;
using System.Collections.Generic;
using System.Linq;

namespace AkmlSql.Core.Team
{
    /// <summary>
    /// Spec 048 (data-model §1.4, FR-019): the fifteen Team-mode permission ids. They are stored as text in the Team store's
    /// <c>role_permissions</c> table and carried in <c>AccountDto.Permissions</c>, so they never change once shipped. The engine
    /// enforces them (<c>AccessGuard</c>, <c>StatementGuard</c>); the web edition reads them to show or hide what a role allows.
    /// </summary>
    public static class TeamPermissions
    {
        // Administration
        public const string UsersManage = "users.manage";
        public const string RolesManage = "roles.manage";
        public const string ConnectionsManage = "connections.manage";
        public const string ActivityReview = "activity.review";
        public const string TeamManage = "team.manage";
        public const string TeamPublish = "team.publish";

        // Work
        public const string RunRead = "run.read";
        public const string RunData = "run.data";
        public const string RunSchema = "run.schema";
        public const string RunProcedures = "run.procedures";
        public const string RunAdmin = "run.admin";
        public const string GridEdit = "grid.edit";
        public const string ConnectionsPersonal = "connections.personal";
        public const string AiUse = "ai.use";
        public const string FoldersShare = "folders.share";

        /// <summary>The six administration permissions, in the order the Roles page lists them.</summary>
        public static readonly IReadOnlyList<string> Administration = new[]
        {
            UsersManage, RolesManage, ConnectionsManage, ActivityReview, TeamManage, TeamPublish,
        };

        /// <summary>The nine work permissions, in the order the Roles page lists them.</summary>
        public static readonly IReadOnlyList<string> Work = new[]
        {
            RunRead, RunData, RunSchema, RunProcedures, RunAdmin, GridEdit, ConnectionsPersonal, AiUse, FoldersShare,
        };

        /// <summary>Every permission: administration first, then work.</summary>
        public static readonly IReadOnlyList<string> All = Administration.Concat(Work).ToArray();

        public static bool IsKnown(string? id) => id != null && All.Contains(id, StringComparer.Ordinal);

        public static bool IsAdministration(string? id) => id != null && Administration.Contains(id, StringComparer.Ordinal);

        /// <summary>The wording the spec and the Roles page use for a permission; the id itself for an unknown one.</summary>
        public static string Label(string id) => id switch
        {
            UsersManage => "Manage users",
            RolesManage => "Manage roles",
            ConnectionsManage => "Manage shared connections and grants",
            ActivityReview => "Review the audit log, history and private saved queries",
            TeamManage => "Manage Team mode policies",
            TeamPublish => "Publish team snippets and styles",
            RunRead => "Run read statements",
            RunData => "Run data-change statements",
            RunSchema => "Run schema-change statements",
            RunProcedures => "Run procedures",
            RunAdmin => "Run administration statements",
            GridEdit => "Edit data in the results grid",
            ConnectionsPersonal => "Add personal connections",
            AiUse => "Use AI assistance",
            FoldersShare => "Create shared folders",
            _ => id,
        };
    }

    /// <summary>
    /// Spec 048 (data-model §1.4, FR-020): the three built-in roles. Their ids are fixed; they cannot be changed or deleted,
    /// only copied into a custom role.
    /// </summary>
    public static class BuiltInRoles
    {
        public const string Administrator = "administrator";
        public const string Developer = "developer";
        public const string Analyst = "analyst";

        public static readonly IReadOnlyList<string> All = new[] { Administrator, Developer, Analyst };

        public static bool IsBuiltIn(string? roleId) => roleId != null && All.Contains(roleId, StringComparer.Ordinal);

        /// <summary>The name shown for a built-in role.</summary>
        public static string NameOf(string roleId) => roleId switch
        {
            Administrator => "Administrator",
            Developer => "Developer",
            Analyst => "Analyst",
            _ => roleId,
        };

        /// <summary>The permissions of a built-in role: Administrator every one, Developer every work one, Analyst read and AI.</summary>
        public static IReadOnlyList<string> PermissionsOf(string roleId) => roleId switch
        {
            Administrator => TeamPermissions.All,
            Developer => TeamPermissions.Work,
            Analyst => new[] { TeamPermissions.RunRead, TeamPermissions.AiUse },
            _ => Array.Empty<string>(),
        };
    }

    /// <summary>
    /// Spec 048 (contracts/statement-classes.md §1): what a SQL statement does. A statement may need several classes; it runs
    /// only when every class it needs is allowed.
    /// </summary>
    public static class StatementClasses
    {
        public const string Read = "read";
        public const string Data = "data";
        public const string Schema = "schema";
        public const string Procedures = "procedures";
        public const string Admin = "admin";

        public static readonly IReadOnlyList<string> All = new[] { Read, Data, Schema, Procedures, Admin };

        /// <summary>The permission that allows a class.</summary>
        public static string PermissionFor(string statementClass) => statementClass switch
        {
            Read => TeamPermissions.RunRead,
            Data => TeamPermissions.RunData,
            Schema => TeamPermissions.RunSchema,
            Procedures => TeamPermissions.RunProcedures,
            Admin => TeamPermissions.RunAdmin,
            _ => throw new ArgumentOutOfRangeException(nameof(statementClass), statementClass, "Unknown statement class."),
        };

        /// <summary>The classes a set of permissions allows.</summary>
        public static IReadOnlyCollection<string> AllowedBy(IEnumerable<string> permissions)
        {
            var set = new HashSet<string>(permissions ?? Array.Empty<string>(), StringComparer.Ordinal);
            return All.Where(c => set.Contains(PermissionFor(c))).ToArray();
        }
    }

    /// <summary>
    /// Spec 048 (data-model §1.6, contracts/statement-classes.md §1): the access level of a shared-connection grant. A user's
    /// level on a connection is the most generous grant they hold; the classes they may run there are their permitted classes
    /// intersected with the level's classes.
    /// </summary>
    public static class GrantLevels
    {
        public const string Read = "read";
        public const string ReadWrite = "readWrite";
        public const string Full = "full";

        public static readonly IReadOnlyList<string> All = new[] { Read, ReadWrite, Full };

        public static bool IsKnown(string? level) => level != null && All.Contains(level, StringComparer.Ordinal);

        /// <summary>The statement classes a level allows.</summary>
        public static IReadOnlyList<string> ClassesOf(string level) => level switch
        {
            Read => new[] { StatementClasses.Read },
            ReadWrite => new[] { StatementClasses.Read, StatementClasses.Data, StatementClasses.Procedures },
            Full => StatementClasses.All,
            _ => Array.Empty<string>(),
        };

        /// <summary>The wording the refusal texts and the grants editor use.</summary>
        public static string Label(string level) => level switch
        {
            Read => "read only",
            ReadWrite => "read and change data",
            Full => "full access",
            _ => level,
        };

        /// <summary>The most generous of the given levels (full &gt; readWrite &gt; read); null when there is none.</summary>
        public static string? MostGenerous(IEnumerable<string?> levels)
        {
            string? best = null;
            foreach (var level in levels ?? Array.Empty<string?>())
            {
                if (!IsKnown(level)) continue;
                if (best == null || Rank(level!) > Rank(best)) best = level;
            }
            return best;
        }

        private static int Rank(string level) => level switch
        {
            Read => 1,
            ReadWrite => 2,
            Full => 3,
            _ => 0,
        };
    }
}
