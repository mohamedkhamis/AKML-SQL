using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Audit;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Audit;

public sealed class AuditSanitizerTests
{
    [Theory]
    [InlineData("Password=unique-secret;Server=sql01")]
    [InlineData("PWD='unique-secret';Database=Sales")]
    [InlineData("password=\"unique-secret;quoted\";User Id=ana")]
    [InlineData("CREATE LOGIN test WITH PASSWORD = 'unique-secret';")]
    public void Credential_values_are_removed_from_every_text_field(string text)
    {
        using var kit = new TeamTestKit();
        kit.SetState(TeamStates.On);
        var log = kit.Services.Audit;
        Assert.True(log.Write(new() { Event = AuditEvents.StatementRun, Outcome = AuditOutcomes.Succeeded,
            StatementText = text, Details = "{\"message\":" + System.Text.Json.JsonSerializer.Serialize(text) + "}",
            Target = text, ConnectionName = text, Server = text, Database = text, SourceAddress = text, Username = text }) > 0);
        var response = (AuditSearchResponse)log.GetType().GetMethod("Search")!.Invoke(log, new object[] { new AuditSearchRequest() })!;
        Assert.DoesNotContain("unique-secret", System.Text.Json.JsonSerializer.Serialize(response));
    }

    [Fact]
    public void Sensitive_details_properties_are_removed_recursively_including_arrays_and_invalid_json_is_not_preserved()
    {
        using var kit = new TeamTestKit();
        kit.SetState(TeamStates.On);
        var log = kit.Services.Audit;
        Assert.True(log.Write(new() { Event = AuditEvents.UserUpdated, Outcome = AuditOutcomes.Succeeded,
            Details = "{\"before\":{\"Password\":\"needle-1\",\"secret\":\"needle-2\",\"name\":\"Ana\"},\"after\":[{\"sessionToken\":\"needle-3\",\"Passphrase\":\"needle-4\"}]}" }) > 0);
        log.Write(new() { Event = AuditEvents.UserUpdated, Outcome = AuditOutcomes.Succeeded, Details = "{bad-json-with-needle-5" });
        var response = (AuditSearchResponse)log.GetType().GetMethod("Search")!.Invoke(log, new object[] { new AuditSearchRequest() })!;
        var text = System.Text.Json.JsonSerializer.Serialize(response);
        Assert.DoesNotContain("needle-", text);
        Assert.Contains("Ana", text);
    }
}
