using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Pages.Admin;
using AkmlSql.Web.Services;
using AkmlSql.Web.Tests.Bridge;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>Shared set-up of the Administration page tests.</summary>
public abstract class AdminPageTestBase : IDisposable
{
    internal BunitContext Ctx { get; } = new();
    internal FakeTeamAccount Team { get; } = new();
    internal FakeTeamAdminClient Admin { get; } = new();
    internal FakeDialogService Dialogs { get; } = new();
    internal FakeEngineBridge Bridge { get; } = new();
    internal FakeNotificationService Notes { get; } = new();

    protected AdminPageTestBase()
    {
        Ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        Ctx.Services.AddSingleton<INotificationService>(Notes);
        Ctx.Services.AddSingleton<ITeamAccount>(Team);
        Ctx.Services.AddSingleton<ITeamAdminClient>(Admin);
        Ctx.Services.AddSingleton<IDialogService>(Dialogs);
        Ctx.Services.AddSingleton<IEngineBridge>(Bridge);
        Ctx.Services.AddSingleton<IFileDownloader>(new NoDownloads());
    }

    public void Dispose() => Ctx.Dispose();

    private sealed class NoDownloads : IFileDownloader
    {
        public Task DownloadTextAsync(string fileName, string mimeType, string text, bool withBom) => Task.CompletedTask;
    }
}
