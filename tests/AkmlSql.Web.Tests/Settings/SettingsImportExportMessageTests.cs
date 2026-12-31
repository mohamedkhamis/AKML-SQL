using AkmlSql.Web.Services;
using Bunit;
using Microsoft.AspNetCore.Components.Forms;
using Xunit;

namespace AkmlSql.Web.Tests.Settings;

/// <summary>
/// UI test 2026-12-29 (AI-12, AI-15, AI-16) — what an import or export of settings left out or took away is told in a dialog that
/// stays; with nothing to tell there is only the notification.
/// </summary>
public sealed class SettingsImportExportMessageTests : IDisposable
{
    private readonly SettingsPageHost _host = new();

    public void Dispose() => _host.Dispose();

    private static AiProviderConfig Agent(string id, string name, string endpoint = "http://localhost:8000/v1") =>
        new() { Id = id, ProviderId = "custom", DisplayName = name, Model = "m", Endpoint = endpoint };

    [Fact]
    public async Task Agents_left_out_of_an_import_are_named_in_a_dialog()
    {
        var source = new SettingsStoresHost();
        for (int i = 1; i <= 20; i++) await source.Vault.SaveAgentAsync(Agent($"new-{i:00}", $"New {i:00}"), null);
        await _host.Stores.Vault.SaveAgentAsync(Agent("mine-1", "Mine 1"), null);
        await _host.Stores.Vault.SaveAgentAsync(Agent("mine-2", "Mine 2"), null);
        var cut = _host.Open("settings");

        cut.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText(await source.Portability.ExportAsync(DateTimeOffset.UtcNow), "s.json"));

        cut.WaitForAssertion(() => Assert.Single(_host.Dialogs.AlertRequests));
        Assert.Contains(_host.Notifications.Sent, n => n.Text == "Imported 7 sections.");
        var line = Assert.Single(_host.Dialogs.AlertRequests[0].Details!);
        Assert.StartsWith("2 AI agents were left out, because the list holds at most 20: “New 19”, “New 20”.", line);
        Assert.Equal(20, (await _host.Stores.Vault.ListAsync()).Count);
    }

    [Fact]
    public async Task A_shortened_address_is_named_after_the_export()
    {
        await _host.Stores.Vault.SaveAgentAsync(Agent("a1", "Local", "http://localhost:8000/v1?api_key=TOPSECRET"), null);
        var cut = _host.Open("settings");

        cut.Find("[data-testid=settings-export]").Click();

        cut.WaitForAssertion(() => Assert.Single(_host.Dialogs.AlertRequests));
        Assert.Contains("“Local”", Assert.Single(_host.Dialogs.AlertRequests[0].Details!));
        Assert.EndsWith("Stored keys, passwords and connections are not in the file; the addresses of AI agents are.", Assert.Single(_host.Notifications.Sent).Text);
    }

    [Fact]
    public async Task With_nothing_to_tell_there_is_no_dialog()
    {
        await _host.Stores.Vault.SaveAgentAsync(Agent("a1", "Local"), "k");
        var cut = _host.Open("settings");

        cut.Find("[data-testid=settings-export]").Click();
        cut.WaitForAssertion(() => Assert.Single(_host.Notifications.Sent));
        cut.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText(await _host.Stores.Portability.ExportAsync(DateTimeOffset.UtcNow), "s.json"));
        cut.WaitForAssertion(() => Assert.Equal(2, _host.Notifications.Sent.Count));

        Assert.Empty(_host.Dialogs.AlertRequests);
    }
}
