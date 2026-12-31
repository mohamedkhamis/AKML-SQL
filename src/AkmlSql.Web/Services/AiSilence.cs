using System;
using System.Threading;
using System.Threading.Tasks;

namespace AkmlSql.Web.Services;

/// <summary>
/// UI test 2026-12-29 (AI-6): notices when a running answer has sent nothing for a while, before the first word or in the middle. The call
/// is not cut, for a slow local model may still answer; the panel only says that the wait may be useless.
/// </summary>
internal sealed class AiSilence : IDisposable
{
    public static readonly TimeSpan Default = TimeSpan.FromSeconds(60);

    public const string Text = "Nothing has arrived for a while. The service may still answer. Stop ends the wait.";

    private readonly TimeSpan _after;
    private readonly Func<Task>? _changed;
    private readonly Timer? _timer;
    private volatile bool _done;

    /// <summary>Nothing runs.</summary>
    public AiSilence() => _done = true;

    /// <param name="changed">Called when <see cref="IsLong"/> became true.</param>
    public AiSilence(TimeSpan after, Func<Task> changed)
    {
        _after = after;
        _changed = changed;
        _timer = new Timer(_ => OnSilent(), null, after, Timeout.InfiniteTimeSpan);
    }

    public bool IsLong { get; private set; }

    /// <summary>Something arrived.</summary>
    public void Heard()
    {
        if (_done) return;
        IsLong = false;
        _timer!.Change(_after, Timeout.InfiniteTimeSpan);
    }

    public void Dispose()
    {
        _done = true;
        IsLong = false;
        _timer?.Dispose();
    }

    private void OnSilent()
    {
        if (_done) return;
        IsLong = true;
        _ = _changed!();
    }
}
