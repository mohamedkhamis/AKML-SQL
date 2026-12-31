using System.Diagnostics;
using System.Text;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Tests.Team.Statements;
using Xunit;
using Xunit.Abstractions;

namespace AkmlSql.Engine.Tests.Team.Audit;

public sealed class AuditSanitizerTests(ITestOutputHelper output)
{
    private const string Tsql = "tsql", Pg = "postgresql";

    private static AuditSearchResponse Search(IAuditLog log) =>
        (AuditSearchResponse)log.GetType().GetMethod("Search")!.Invoke(log, new object[] { new AuditSearchRequest() })!;

    /// <summary>Names, messages and details strings are not SQL: a connection-string value is removed from each of them.</summary>
    [Theory]
    [InlineData("Password=unique-secret;Server=sql01")]
    [InlineData("PWD='unique-secret';Database=Sales")]
    [InlineData("password=\"unique-secret;quoted\";User Id=ana")]
    [InlineData("CREATE LOGIN test WITH PASSWORD = 'unique-secret';")]
    public void Credential_values_are_removed_from_every_text_field_that_is_not_a_statement(string text)
    {
        using var kit = new TeamTestKit();
        kit.SetState(TeamStates.On);
        var log = kit.Services.Audit;
        Assert.True(log.Write(new() { Event = AuditEvents.UserUpdated, Outcome = AuditOutcomes.Succeeded,
            Details = "{\"message\":" + System.Text.Json.JsonSerializer.Serialize(text) + "}",
            Target = text, ConnectionName = text, Server = text, Database = text, SourceAddress = text, Username = text }) > 0);
        Assert.DoesNotContain("unique-secret", System.Text.Json.JsonSerializer.Serialize(Search(log)));
    }

    /// <summary>
    /// R09: the statement is SQL, so only a literal after a password name is a value. The two connection-string rows that used
    /// to be stored as statements here (a bare word, a double-quoted name) were how the rest of a line was hidden.
    /// </summary>
    [Theory]
    [InlineData("PWD='unique-secret';Database=Sales")]
    [InlineData("CREATE LOGIN test WITH PASSWORD = 'unique-secret';")]
    [InlineData("ALTER ROLE test PASSWORD 'unique-secret';")]
    public void A_password_literal_is_removed_from_the_stored_statement(string text)
    {
        using var kit = new TeamTestKit();
        kit.SetState(TeamStates.On);
        var log = kit.Services.Audit;
        Assert.True(log.Write(new() { Event = AuditEvents.StatementRun, Outcome = AuditOutcomes.Succeeded, StatementText = text }) > 0);
        var stored = Assert.Single(Search(log).Entries).StatementText;
        Assert.DoesNotContain("unique-secret", stored);
        Assert.Contains("[redacted]", stored);
    }

    [Fact]
    public void The_stored_statement_keeps_the_sql_around_a_password_name_and_follows_the_dialect_of_the_run()
    {
        using var kit = new TeamTestKit();
        kit.SetState(TeamStates.On);
        var log = kit.Services.Audit;
        const string hidden = "DECLARE @pwd int;\nSET @pwd = 1 DELETE FROM dbo.Payments WHERE Id = 5";
        const string dollar = "ALTER ROLE app PASSWORD $pw$unique 'secret'$pw$; DELETE FROM payments WHERE id = 5;";
        log.Write(new() { Event = AuditEvents.StatementRun, Outcome = AuditOutcomes.Succeeded, StatementText = hidden });
        log.Write(new() { Event = AuditEvents.StatementRun, Outcome = AuditOutcomes.Succeeded, StatementText = dollar,
            StatementKind = AkmlSql.Core.DatabaseKind.PostgreSql });
        var stored = Search(log).Entries.Select(e => e.StatementText).ToArray();
        Assert.Contains(hidden, stored);
        Assert.Contains("ALTER ROLE app PASSWORD [redacted]; DELETE FROM payments WHERE id = 5;", stored);
    }

    /// <summary>
    /// R09 and R28, input → what the audit keeps. Only the secret value goes: a string or hex literal after a name that ends in
    /// PASSWORD, PASSWD, PWD or SECRET (with or without <c>=</c>) or after IDENTIFIED BY. Everything else stays readable.
    /// </summary>
    public static TheoryData<string, string, string> Statements() => new()
    {
        // R09: what follows a password name on the line is still there.
        { Tsql, "DECLARE @pwd int;\nSET @pwd = 1 DELETE FROM dbo.Payments WHERE Id = 5", "DECLARE @pwd int;\nSET @pwd = 1 DELETE FROM dbo.Payments WHERE Id = 5" },
        { Tsql, "SELECT 1 FROM (SELECT 1 AS pwd) x WHERE x.pwd = 1 AND AccountId = 42", "SELECT 1 FROM (SELECT 1 AS pwd) x WHERE x.pwd = 1 AND AccountId = 42" },
        { Tsql, "/*pwd=*/ DELETE FROM dbo.Payments WHERE Id = 5", "/*pwd=*/ DELETE FROM dbo.Payments WHERE Id = 5" },
        { Tsql, "-- pwd=\nDELETE FROM dbo.Payments WHERE Id = 5", "-- pwd=\nDELETE FROM dbo.Payments WHERE Id = 5" },
        { Tsql, "SET @pwd=1/**/DELETE[Payments]WHERE[Id]=5", "SET @pwd=1/**/DELETE[Payments]WHERE[Id]=5" },
        { Tsql, "SET @pwd=1DELETE[Payments]WHERE[Id]=5", "SET @pwd=1DELETE[Payments]WHERE[Id]=5" },
        { Tsql, "SET @pwd = @other DELETE FROM dbo.Payments", "SET @pwd = @other DELETE FROM dbo.Payments" },
        { Tsql, "EXEC @pwd = dbo.usp_DeletePayments 5", "EXEC @pwd = dbo.usp_DeletePayments 5" },
        { Tsql, "EXEC @pwd = \"usp_DeletePayments\" 5", "EXEC @pwd = \"usp_DeletePayments\" 5" },
        // R09 by another road: the name ends one literal, and the "value" would be the SQL up to the next literal.
        { Tsql, "SELECT 'password=' AS a; DELETE FROM dbo.Payments WHERE note = 'x'", "SELECT 'password=' AS a; DELETE FROM dbo.Payments WHERE note = 'x'" },
        { Tsql, "SELECT 'Enter your password', 'next' FROM dbo.T", "SELECT 'Enter your password', 'next' FROM dbo.T" },
        { Tsql, "SELECT \"password=\" AS a; DELETE FROM dbo.Payments WHERE note = \"x\"", "SELECT \"password=\" AS a; DELETE FROM dbo.Payments WHERE note = \"x\"" },
        { Tsql, "SELECT 1 AS [a'], 'password=' ; DELETE FROM dbo.Payments; SELECT 'x'", "SELECT 1 AS [a'], 'password=' ; DELETE FROM dbo.Payments; SELECT 'x'" },
        { Tsql, "/* /* */ ' */ SELECT 'password=' ; DELETE FROM dbo.Payments; SELECT 'x'", "/* /* */ ' */ SELECT 'password=' ; DELETE FROM dbo.Payments; SELECT 'x'" },
        { Tsql, "EXEC('SELECT ''pwd='' ; DELETE FROM dbo.Payments WHERE note = ''x''')", "EXEC('SELECT ''pwd='' ; DELETE FROM dbo.Payments WHERE note = ''x''')" },
        // R09 inside dynamic SQL: SQL needs no white space or separator, so an unquoted value has no end that hides nothing.
        { Tsql, "EXEC('SET @pwd=1/**/DELETE/**/FROM/**/dbo.Payments/**/WHERE/**/Id=5')", "EXEC('SET @pwd=1/**/DELETE/**/FROM/**/dbo.Payments/**/WHERE/**/Id=5')" },
        { Tsql, "EXEC('SET @pwd=1DELETE[Payments]WHERE[Id]=5')", "EXEC('SET @pwd=1DELETE[Payments]WHERE[Id]=5')" },
        { Tsql, "EXEC('SELECT 1 FROM t x WHERE x.pwd=1/**/AND/**/AccountId=42')", "EXEC('SELECT 1 FROM t x WHERE x.pwd=1/**/AND/**/AccountId=42')" },
        { Tsql, "EXEC('EXEC @pwd = \"usp_DeletePayments\" 5')", "EXEC('EXEC @pwd = \"usp_DeletePayments\" 5')" },
        { Tsql, "SELECT 'C:\\', ' password = ' ; DELETE FROM dbo.Payments; SELECT ' x'", "SELECT 'C:\\', ' password = ' ; DELETE FROM dbo.Payments; SELECT ' x'" },
        { Pg, "SELECT E'\\'', 'password=' ; DELETE FROM payments; SELECT 'x'", "SELECT E'\\'', 'password=' ; DELETE FROM payments; SELECT 'x'" },
        { Pg, "SELECT $$'$$, 'password=' ; DELETE FROM payments; SELECT 'x'", "SELECT $$'$$, 'password=' ; DELETE FROM payments; SELECT 'x'" },
        { Pg, "SELECT ARRAY[']'], 'password=' ; DELETE FROM payments; SELECT 'x'", "SELECT ARRAY[']'], 'password=' ; DELETE FROM payments; SELECT 'x'" },
        // PostgreSQL with standard_conforming_strings off reads \' as an escaped quote: the scan cannot tell, so nothing is hidden.
        { Pg, "SELECT '\\', ' password = ' ; DELETE FROM payments; SELECT ' x'", "SELECT '\\', ' password = ' ; DELETE FROM payments; SELECT ' x'" },
        { Pg, "DO $$ DECLARE pwd int; BEGIN pwd:=1; IF pwd=1/**/THEN/**/DELETE/**/FROM/**/payments; END IF; END $$", "DO $$ DECLARE pwd int; BEGIN pwd:=1; IF pwd=1/**/THEN/**/DELETE/**/FROM/**/payments; END IF; END $$" },

        // A mention is not a value.
        { Tsql, "-- reset the password for ana\nSELECT 1", "-- reset the password for ana\nSELECT 1" },
        { Tsql, "/* the password policy: passwords expire */ SELECT 1", "/* the password policy: passwords expire */ SELECT 1" },
        { Tsql, "SELECT password_hash, password_changed_utc FROM dbo.Users WHERE password_hash = 'abc'", "SELECT password_hash, password_changed_utc FROM dbo.Users WHERE password_hash = 'abc'" },
        { Tsql, "UPDATE dbo.Users SET must_change_password = 1 WHERE id = 3", "UPDATE dbo.Users SET must_change_password = 1 WHERE id = 3" },
        { Pg, "ALTER ROLE app PASSWORD NULL", "ALTER ROLE app PASSWORD NULL" },

        // SQL Server.
        { Tsql, "CREATE LOGIN test WITH PASSWORD = 'unique-secret';", "CREATE LOGIN test WITH PASSWORD = [redacted];" },
        { Tsql, "ALTER LOGIN x WITH PASSWORD = 'new' OLD_PASSWORD = 'old'", "ALTER LOGIN x WITH PASSWORD = [redacted] OLD_PASSWORD = [redacted]" },
        { Tsql, "ALTER LOGIN x WITH PASSWORD = N'two words' MUST_CHANGE", "ALTER LOGIN x WITH PASSWORD = [redacted] MUST_CHANGE" },
        { Tsql, "CREATE LOGIN x WITH PASSWORD = 0x0200AB12CD HASHED", "CREATE LOGIN x WITH PASSWORD = [redacted] HASHED" },
        { Tsql, "ALTER LOGIN x WITH PASSWORD\n  =\n  'two lines'", "ALTER LOGIN x WITH PASSWORD\n  =\n  [redacted]" },
        { Tsql, "ALTER LOGIN x WITH PASSWORD /* new */ = 'p w'", "ALTER LOGIN x WITH PASSWORD /* new */ = [redacted]" },
        { Tsql, "EXEC sp_addlinkedsrvlogin @rmtsrvname = 'S', @useself = 'false', @rmtuser = 'u', @rmtpassword = 'remote secret'", "EXEC sp_addlinkedsrvlogin @rmtsrvname = 'S', @useself = 'false', @rmtuser = 'u', @rmtpassword = [redacted]" },
        { Tsql, "EXEC sp_addlogin @loginame = 'u', @passwd = 'pw'", "EXEC sp_addlogin @loginame = 'u', @passwd = [redacted]" },
        { Tsql, "EXEC dbo.usp_SetPassword @password = N'p w', @user = 'ana'", "EXEC dbo.usp_SetPassword @password = [redacted], @user = 'ana'" },
        { Tsql, "BACKUP DATABASE d TO DISK = 'C:\\b\\' WITH MEDIAPASSWORD = 'm p'", "BACKUP DATABASE d TO DISK = 'C:\\b\\' WITH MEDIAPASSWORD = [redacted]" },
        { Tsql, "CREATE CREDENTIAL c WITH IDENTITY = 'me', SECRET = 'key value'", "CREATE CREDENTIAL c WITH IDENTITY = 'me', SECRET = [redacted]" },
        { Tsql, "UPDATE dbo.Users SET [Password] = 'x y' WHERE Id = 1", "UPDATE dbo.Users SET [Password] = [redacted] WHERE Id = 1" },
        { Tsql, "UPDATE u SET u.pwd = 'x y' FROM dbo.Users u WHERE u.Id = 1", "UPDATE u SET u.pwd = [redacted] FROM dbo.Users u WHERE u.Id = 1" },
        { Tsql, "CREATE USER u IDENTIFIED BY 'pw one'", "CREATE USER u IDENTIFIED BY [redacted]" },
        { Tsql, "ALTER LOGIN x WITH PASSWORD = 'cut off by the 64 K li", "ALTER LOGIN x WITH PASSWORD = [redacted]" },
        // A literal holds dynamic SQL: it is read again as SQL, by the same rules.
        { Tsql, "EXEC('ALTER LOGIN x WITH PASSWORD = ''two words''')", "EXEC('ALTER LOGIN x WITH PASSWORD = [redacted]')" },
        { Tsql, "EXEC(\"ALTER LOGIN x WITH PASSWORD = 'a b'\")", "EXEC(\"ALTER LOGIN x WITH PASSWORD = [redacted]\")" },
        // Not covered (contracts/ipc-team.md §6): an unquoted or double-quoted value inside a literal could be SQL (R09).
        { Tsql, "SELECT 'the password = unknown' AS message", "SELECT 'the password = unknown' AS message" },
        { Tsql, "SELECT * FROM OPENROWSET('SQLNCLI', 'Server=s;Uid=sa;Pwd=P@ss!w0rd;', 'SELECT 1')", "SELECT * FROM OPENROWSET('SQLNCLI', 'Server=s;Uid=sa;Pwd=P@ss!w0rd;', 'SELECT 1')" },
        { Tsql, "EXEC sp_addlinkedserver @server = 'S', @provstr = N'Server=s;Password=\"a b\";'", "EXEC sp_addlinkedserver @server = 'S', @provstr = N'Server=s;Password=\"a b\";'" },
        // Comments are not run: a value in one goes, the comment marks stay.
        { Tsql, "SELECT 1; -- Password='two words' here", "SELECT 1; -- Password=[redacted] here" },
        { Tsql, "-- don't use Password='two words' here\nSELECT 1", "-- don't use Password=[redacted] here\nSELECT 1" },
        { Tsql, "/* pwd=abc */ SELECT 1", "/* pwd=[redacted] */ SELECT 1" },
        { Tsql, "/* a /* pwd=b*/ c */ DELETE FROM dbo.T", "/* a /* pwd=[redacted]*/ c */ DELETE FROM dbo.T" },

        // PostgreSQL (R28).
        { Pg, "ALTER ROLE app_user PASSWORD 'N3wSecret!'", "ALTER ROLE app_user PASSWORD [redacted]" },
        { Pg, "CREATE ROLE app LOGIN ENCRYPTED PASSWORD 'two words' VALID UNTIL 'infinity'", "CREATE ROLE app LOGIN ENCRYPTED PASSWORD [redacted] VALID UNTIL 'infinity'" },
        { Pg, "ALTER ROLE app PASSWORD $pw$two 'words'$pw$;", "ALTER ROLE app PASSWORD [redacted];" },
        { Pg, "ALTER ROLE app PASSWORD E'it\\'s secret'", "ALTER ROLE app PASSWORD [redacted]" },
        { Pg, "CREATE USER MAPPING FOR bob SERVER s OPTIONS (user 'bob', password 'se cret')", "CREATE USER MAPPING FOR bob SERVER s OPTIONS (user 'bob', password [redacted])" },
        { Pg, "UPDATE users SET \"password\" = 'x y' WHERE id = 1", "UPDATE users SET \"password\" = [redacted] WHERE id = 1" },
        { Pg, "SELECT set_pw(password => 'a b', who := 'ana')", "SELECT set_pw(password => [redacted], who := 'ana')" },
        { Pg, "SELECT dblink_connect('host=h user=u password=s3cret dbname=d')", "SELECT dblink_connect('host=h user=u password=s3cret dbname=d')" },   // not covered, as above
        { Pg, "SELECT dblink_connect('host=h user=u password=''s3 cret'' dbname=d')", "SELECT dblink_connect('host=h user=u password=[redacted] dbname=d')" },
        { Pg, "DO $$ BEGIN EXECUTE 'ALTER ROLE app PASSWORD ''two words'''; END $$", "DO $$ BEGIN EXECUTE 'ALTER ROLE app PASSWORD [redacted]'; END $$" },
        { Pg, "DO $$ BEGIN CREATE ROLE app PASSWORD 'two words'; END $$;", "DO $$ BEGIN CREATE ROLE app PASSWORD [redacted]; END $$;" },
        // Without the dialect the SQL Server reading is used; the common PostgreSQL form reads the same.
        { Tsql, "ALTER ROLE app_user PASSWORD 'N3wSecret!'", "ALTER ROLE app_user PASSWORD [redacted]" },
    };

    [Theory]
    [MemberData(nameof(Statements))]
    public void A_statement_loses_only_the_secret_value(string dialect, string sql, string expected) =>
        Assert.Equal(expected, AuditSanitizer.Statement(sql, dialect == Pg));

    /// <summary>
    /// Thousands of scripts put together from the pieces the scan tells apart. Whatever the shape: nothing is added but the
    /// mark, the kept text is the original text in its order, and a script with no literal and no comment loses nothing.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Random_scripts_only_ever_lose_text_to_the_mark_and_none_without_a_literal_or_comment(bool postgres)
    {
        string[] code = { "password", "pwd", "@pwd", "OLD_PASSWORD", "secret", "identified", "by", "=", ":=", "=>", " ", "\n", ";", ",", "(", ")",
            "abc", "@x", "12", "1", "DELETE", "FROM", "t", "WHERE", "N", "E", ".", "+", "[", "]", "\\" };
        string[] quoting = { "$", "'", "''", "\"", "--", "/*", "*/", "$$", "$a$", "0x1F", "E'", "N'", "\\'" };
        var random = new Random(48_009);
        for (var round = 0; round < 20_000; round++)
        {
            var plain = round % 2 == 0;
            var text = new StringBuilder();
            for (var piece = random.Next(1, 40); piece > 0; piece--)
                text.Append(plain || random.Next(3) > 0 ? code[random.Next(code.Length)] : quoting[random.Next(quoting.Length)]);
            var sql = text.ToString();
            var stored = AuditSanitizer.Statement(sql, postgres)!;
            if (plain) { Assert.Equal(sql, stored); continue; }
            var at = 0;
            foreach (var kept in stored.Split("[redacted]"))
            {
                var found = sql.IndexOf(kept, at, StringComparison.Ordinal);
                Assert.True(found >= 0, $"'{sql}' was stored as '{stored}'");
                at = found + kept.Length;
            }
        }
    }

    /// <summary>
    /// The scan keeps its place across a GO line. That is right only while Execute splits batches on the same tokens: a GO
    /// line inside a literal, a comment or a quoted name must not start a batch.
    /// </summary>
    [Theory]
    [InlineData("SELECT 'abc\nGO\nabc', 1")]
    [InlineData("SELECT 'abc\nGO\nSELECT 1 WHERE 1 = 2")]
    [InlineData("/* open\nGO\n*/ SELECT 1")]
    [InlineData("/* open\nGO\nSELECT 1")]
    [InlineData("SELECT 1 AS [a\nGO\nb]")]
    [InlineData("SELECT 1 AS \"a\nGO\nb\"")]
    public void A_GO_line_inside_a_literal_a_comment_or_a_quoted_name_does_not_start_a_batch(string sql)
    {
        var split = new AkmlSql.Engine.Parser.TsqlParserService().SplitBatches(sql);
        output.WriteLine(sql.Replace("\n", " | ") + " => " + split.Batches.Count + " batch(es)");
        Assert.True(split.Batches.Count <= 1, sql);
    }

    [Theory]
    [InlineData("Password=unique-secret;Server=sql01", "Password=[redacted];Server=sql01")]
    [InlineData("PWD='unique secret';Database=Sales", "PWD=[redacted];Database=Sales")]
    [InlineData("password=\"unique-secret;quoted\";User Id=ana", "password=[redacted];User Id=ana")]
    [InlineData("Pwd = abc, then the rest of the line stays", "Pwd = [redacted], then the rest of the line stays")]
    [InlineData("pwd=1 DELETE FROM dbo.Payments WHERE Id = 5", "pwd=[redacted] DELETE FROM dbo.Payments WHERE Id = 5")]
    [InlineData("Login failed: can't open Password='two words'; retry", "Login failed: can't open Password=[redacted]; retry")]
    [InlineData("host=h user=u password=s3cret dbname=d", "host=h user=u password=[redacted] dbname=d")]
    [InlineData("CREATE LOGIN test WITH PASSWORD = N'two words' MUST_CHANGE", "CREATE LOGIN test WITH PASSWORD = [redacted] MUST_CHANGE")]
    [InlineData("ALTER ROLE app PASSWORD 'two words' VALID UNTIL 'x'", "ALTER ROLE app PASSWORD [redacted] VALID UNTIL 'x'")]
    [InlineData("old_password='a b' and @rmtpassword = 'c d'", "old_password=[redacted] and @rmtpassword = [redacted]")]
    [InlineData("IDENTIFIED BY 'pw one' is not kept", "IDENTIFIED BY [redacted] is not kept")]
    [InlineData("The password policy changed", "The password policy changed")]
    [InlineData("password_hash and passwords are only words", "password_hash and passwords are only words")]
    [InlineData("Password=;Server=sql01", "Password=;Server=sql01")]
    public void Other_text_loses_only_the_secret_value(string text, string expected) =>
        Assert.Equal(expected, AuditSanitizer.Text(text));

    /// <summary>The committed SQL corpora hold one password literal between them: every other script must come back unchanged.</summary>
    [Fact]
    public void The_committed_sql_corpora_are_stored_as_written()
    {
        var root = TsqlStatementClassCorpusTests.RepoRoot();
        var folders = new[]
        {
            (Path.Combine(root, "tests", "fixtures", "statement-classes", "tsql"), false),
            (Path.Combine(root, "tests", "format-parity", "corpus"), false),
            (Path.Combine(root, "tests", "fixtures", "statement-classes", "postgresql"), true),
            (Path.Combine(root, "tests", "pg-format-corpus", "corpus"), true),
        };
        var read = 0;
        foreach (var (folder, postgres) in folders)
            foreach (var file in Directory.EnumerateFiles(folder, "*.sql"))
            {
                var sql = File.ReadAllText(file);
                var stored = AuditSanitizer.Statement(sql, postgres);
                read++;
                if (Path.GetFileName(file) == "e24-create-role.sql")
                    Assert.Equal(sql.Replace("password 'x'", "password [redacted]"), stored);
                else
                    Assert.True(ReferenceEquals(sql, stored) || sql == stored, Path.GetFileName(file) + " was changed: " + stored);
            }
        Assert.True(read > 200, "Only " + read + " corpus scripts were found.");
    }

    /// <summary>R09 asks for a scan whose cost grows with the text, not with what the text can be made to look like.</summary>
    public static TheoryData<string> LongInputs() => new()
    {
        "identifier", "spaces after the name", "unterminated literal", "pwd= repeated", "brackets", "comment openers", "quotes",
        "dollar tags", "unterminated string of names", "names before quotes", "nested literals", "double quotes", "comment lines",
        "names and spaces", "identified", "comment marks and names",
    };

    private static string LongInput(string shape)
    {
        const int size = 1 << 20;
        string Repeat(string unit) => new StringBuilder(size + unit.Length).Insert(0, unit, size / unit.Length + 1).ToString();
        return shape switch
        {
            "identifier" => "pwd " + new string('a', size),
            "spaces after the name" => "password" + new string(' ', size) + "x",
            "unterminated literal" => "PASSWORD = '" + new string('a', size),
            "pwd= repeated" => Repeat("pwd="),
            "brackets" => "pwd " + new string('[', size),
            "comment openers" => "pwd " + Repeat("/*"),
            "comment marks and names" => Repeat("/*pwd=x"),
            "quotes" => "pwd = 1 " + new string('\'', size + 1),
            "dollar tags" => "pwd = 1 " + string.Concat(Enumerable.Range(0, size / 8).Select(i => "$t" + i % 1000 + "x" + i + "$ ")),
            "unterminated string of names" => "'" + Repeat("pwd "),
            "names before quotes" => Repeat("pwd'"),
            "nested literals" => Repeat("'pwd=''x'' ' "),
            "double quotes" => Repeat("password=\""),
            "comment lines" => Repeat("-- pwd=\n"),
            "names and spaces" => Repeat("password   "),
            "identified" => Repeat("identified  "),
            _ => throw new ArgumentOutOfRangeException(nameof(shape)),
        };
    }

    [Theory]
    [MemberData(nameof(LongInputs))]
    public void A_megabyte_of_any_shape_is_scanned_in_linear_time(string shape)
    {
        var text = LongInput(shape);
        Assert.True(text.Length >= 1 << 20);
        AuditSanitizer.Statement("warm up password = 'x'"); AuditSanitizer.Text("warm up password = 'x'");
        var watch = Stopwatch.StartNew();
        AuditSanitizer.Text(text);
        var asText = watch.ElapsedMilliseconds;
        watch.Restart();
        AuditSanitizer.Statement(text);
        var asTsql = watch.ElapsedMilliseconds;
        watch.Restart();
        AuditSanitizer.Statement(text, postgres: true);
        var asPg = watch.ElapsedMilliseconds;
        output.WriteLine($"{shape}: text {asText} ms, SQL Server {asTsql} ms, PostgreSQL {asPg} ms");
        // A quadratic scan of a megabyte takes minutes; the bound is wide because other suites share the machine.
        Assert.True(asText < 5000 && asTsql < 5000 && asPg < 5000, $"{shape}: text {asText} ms, SQL Server {asTsql} ms, PostgreSQL {asPg} ms");
    }

    /// <summary>
    /// R10: a property named for a secret goes unless its value cannot be one. A flag or a setting about passwords is what a
    /// reviewer needs to see (a weaker minimum length, a connection that gained a stored password).
    /// </summary>
    [Theory]
    [InlineData("""{"before":{"PasswordMinLength":14,"LockoutThreshold":5},"after":{"PasswordMinLength":8,"LockoutThreshold":5}}""",
        """{"before":{"PasswordMinLength":14,"LockoutThreshold":5},"after":{"PasswordMinLength":8,"LockoutThreshold":5}}""")]
    [InlineData("""{"HasPassword":true,"MustChangePassword":false,"passwordReplaced":true,"TokenTtlDays":30,"credentialsReplaced":true}""",
        """{"HasPassword":true,"MustChangePassword":false,"passwordReplaced":true,"TokenTtlDays":30,"credentialsReplaced":true}""")]
    [InlineData("""{"Password":"x","NewPassword":"x","CurrentPassword":"x","TemporaryPassword":"x","OwnerPassword":"x","pwd":"kept: not a details name","safe":"kept"}""",
        """{"pwd":"kept: not a details name","safe":"kept"}""")]
    [InlineData("""{"Token":"x","SessionToken":"x","NewBearerToken":"x","Passphrase":"x","BackupPassphrase":"x","Secret":"x","clientSecret":"x","safe":"kept"}""",
        """{"safe":"kept"}""")]
    [InlineData("""{"Password":123456,"token":42,"Secret":1.5,"Passphrase":7,"count":3}""", """{"count":3}""")]
    [InlineData("""{"password":{"a":1},"tokens":["a"],"secret":null,"passwordHash":"abc","PasswordChangedUtc":"2026-01-01","ok":true}""", """{"ok":true}""")]
    [InlineData("""[{"after":{"HasPassword":false,"Password":"x","note":"Password=abc;Server=s"}}]""", """[{"after":{"HasPassword":false,"note":"Password=[redacted];Server=s"}}]""")]
    public void Details_keep_flags_and_settings_about_a_secret_and_lose_the_secret(string details, string expected) =>
        Assert.Equal(expected, AuditSanitizer.Details(details));

    [Fact]
    public void Sensitive_details_properties_are_removed_recursively_including_arrays_and_invalid_json_is_not_preserved()
    {
        using var kit = new TeamTestKit();
        kit.SetState(TeamStates.On);
        var log = kit.Services.Audit;
        Assert.True(log.Write(new() { Event = AuditEvents.UserUpdated, Outcome = AuditOutcomes.Succeeded,
            Details = "{\"before\":{\"Password\":\"needle-1\",\"secret\":\"needle-2\",\"name\":\"Ana\"},\"after\":[{\"sessionToken\":\"needle-3\",\"Passphrase\":\"needle-4\"}]}" }) > 0);
        log.Write(new() { Event = AuditEvents.UserUpdated, Outcome = AuditOutcomes.Succeeded, Details = "{bad-json-with-needle-5" });
        var response = Search(log);
        var text = System.Text.Json.JsonSerializer.Serialize(response);
        Assert.DoesNotContain("needle-", text);
        Assert.Contains("Ana", text);
    }
}
