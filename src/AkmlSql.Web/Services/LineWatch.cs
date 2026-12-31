using System;

namespace AkmlSql.Web.Services;

/// <summary>
/// UI test 2026-12-29, LN-2: when a line without a sign of life counts as lost. A socket that nothing comes through any more stays "open"
/// for minutes, or for good: pages waited for ever, and the status bar said Live. While something waits for an answer and nothing at all
/// arrives, the engine is asked for a sign of life; when that brings nothing either, the line is dead.
/// Counted is time in which the page was awake. A computer that slept, a page in the background whose timers the browser slows down, or
/// one that was busy itself has not listened, so a pass counts for little however long ago the last one was.
/// </summary>
internal sealed class LineWatch
{
    /// <summary>Between two passes.</summary>
    public TimeSpan Every { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Nothing arrived for so long: ask.</summary>
    public TimeSpan AskAfter { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>And nothing after the question either.</summary>
    public TimeSpan LostAfter { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>The slowest line a big frame is waited for on: 256 kbit/s.</summary>
    private const int BytesPerSecond = 32 * 1024;

    private readonly object _lock = new();
    private TimeSpan _quiet, _allowed;
    private bool _asked;

    /// <summary>The question is out.</summary>
    public bool Asked { get { lock (_lock) return _asked; } }

    /// <summary>A frame arrived. <paramref name="comingBytes"/>: the engine said that a frame of this size follows.</summary>
    public void Heard(int comingBytes = 0)
    {
        lock (_lock)
        {
            _quiet = TimeSpan.Zero;
            _allowed = TimeSpan.FromSeconds(Math.Max(0, comingBytes) / (double)BytesPerSecond);
            _asked = false;
        }
    }

    /// <summary>A frame of this size was handed over. Nothing can come back before the line has taken it, and the operating system holds the last
    /// part of it, about 600 KB, where the page cannot see it: a big save on a slow line was cut at every try. It is no sign of life.</summary>
    public void Sent(int bytes)
    {
        lock (_lock) _allowed += TimeSpan.FromSeconds(bytes / (double)BytesPerSecond);
    }

    /// <summary>Bytes of a big request are still going out.</summary>
    public void Moving()
    {
        lock (_lock) (_quiet, _asked) = (TimeSpan.Zero, false);
    }

    /// <summary>Another pass without a frame, <paramref name="time"/> after the one before.</summary>
    public LineVerdict Pass(TimeSpan time)
    {
        lock (_lock)
        {
            var most = Every * 2;
            _quiet += time < most ? time : most;
            if (_quiet < AskAfter + _allowed) return LineVerdict.Fine;
            if (!_asked)
            {
                _asked = true;
                return LineVerdict.Ask;
            }
            return _quiet < AskAfter + _allowed + LostAfter ? LineVerdict.Fine : LineVerdict.Lost;
        }
    }
}

internal enum LineVerdict { Fine, Ask, Lost }
