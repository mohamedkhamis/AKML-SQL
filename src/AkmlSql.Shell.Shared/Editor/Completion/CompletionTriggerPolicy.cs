#nullable enable
using System;
using AkmlSql.Core.Config;

namespace AkmlSql.Shell.Shared.Editor.Completion
{
    /// <summary>What an automatic completion trigger should do.</summary>
    internal readonly struct TriggerDecision : IEquatable<TriggerDecision>
    {
        private TriggerDecision(TriggerKind kind, int delayMs)
        {
            Kind = kind;
            DelayMs = delayMs;
        }

        public TriggerKind Kind { get; }

        /// <summary>Milliseconds to wait after the last keystroke; only meaningful for <see cref="TriggerKind.Delayed"/>.</summary>
        public int DelayMs { get; }

        public static TriggerDecision None => new TriggerDecision(TriggerKind.None, 0);
        public static TriggerDecision Immediate => new TriggerDecision(TriggerKind.Immediate, 0);
        public static TriggerDecision Delayed(int delayMs) => new TriggerDecision(TriggerKind.Delayed, delayMs);

        public bool Equals(TriggerDecision other) => Kind == other.Kind && DelayMs == other.DelayMs;
        public override bool Equals(object? obj) => obj is TriggerDecision other && Equals(other);
        public override int GetHashCode() => ((int)Kind * 397) ^ DelayMs;
        public override string ToString() => Kind == TriggerKind.Delayed ? $"Delayed({DelayMs})" : Kind.ToString();
    }

    internal enum TriggerKind
    {
        None,
        Immediate,
        Delayed,
    }

    /// <summary>
    /// Spec 040 (OPT-01) — the one decision for whether typing opens the suggestions box, and when:
    /// <list type="bullet">
    /// <item>Ctrl+Space is always immediate (the IntelliSense master switch is checked by the caller).</item>
    /// <item>Typing needs IntelliSense on and "Auto-trigger completions while typing" on.</item>
    /// <item>A dot needs "Trigger after dot".</item>
    /// <item>Only identifier characters trigger, plus the caller's keyword contexts (a space after
    ///   FROM, JOIN, GROUP BY …), flagged with <c>contextTrigger</c>.</item>
    /// <item>"Trigger delay (ms)" 0 (the default) means immediate; otherwise the box opens that
    ///   long after the last keystroke. A dot is always immediate: the columns are what was asked for.</item>
    /// <item>Typing in a number opens nothing (<see cref="IsInNumber"/>).</item>
    /// </list>
    /// </summary>
    internal static class CompletionTriggerPolicy
    {
        public static TriggerDecision Decide(char typed, bool ctrlSpace, IntelliSenseSettings s, bool contextTrigger = false)
        {
            if (ctrlSpace) return TriggerDecision.Immediate;
            if (s == null || !s.Enabled || !s.AutoTrigger) return TriggerDecision.None;

            if (!contextTrigger)
            {
                if (typed == '.')
                {
                    return s.AfterDot ? TriggerDecision.Immediate : TriggerDecision.None;
                }
                else if (!IsIdentifierStart(typed))
                {
                    return TriggerDecision.None;
                }
            }

            return s.TriggerDelayMs <= 0 ? TriggerDecision.Immediate : TriggerDecision.Delayed(s.TriggerDelayMs);
        }

        private static bool IsIdentifierStart(char c) => char.IsLetter(c) || c == '_' || c == '@' || c == '#';

        /// <summary>
        /// True when the character that was just typed ends the name before it, so that the box has to close: a star, an
        /// operator, a closing bracket. In <c>SELECT o.*</c>, Enter wrote a column behind the star. An opening [ or " belongs
        /// to the name that follows, and the box stays for it. In [Sales-2019] the hyphen closes the box too, and the next letter
        /// opens it for the whole name.
        /// </summary>
        /// <param name="typed">The character that was just typed.</param>
        /// <param name="name">What is typed of the name so far.</param>
        public static bool EndsName(char typed, string name) =>
            !CompletionController.IsIdentifierChar(typed) && typed != '.' && typed != '[' && (typed != '"' || name.Length > 0);

        /// <summary>
        /// True when the last character before the caret, the one that was just typed, belongs to a number: <c>10.</c>,
        /// <c>.5</c>, <c>0x1F</c>, <c>1e3</c>. Nothing is to be completed there: <c>&gt; 1.1</c> and Enter wrote
        /// <c>&gt; 1.AddressLine1</c>.
        /// </summary>
        public static bool IsInNumber(Func<int, char> charAt, int caret)
        {
            var end = caret;
            var dot = end > 0 && charAt(end - 1) == '.';
            if (dot) end--;

            var start = end;
            while (start > 0 && CompletionController.IsIdentifierChar(charAt(start - 1))) start--;
            if (start < end) return char.IsDigit(charAt(start)) && !IsInQuotedName(charAt, start);

            if (!dot) return false;
            while (end > 0 && char.IsWhiteSpace(charAt(end - 1))) end--;
            if (end == 0) return true;

            // A name, ], ", ) or another dot (Northwind..) owns what follows. After an operator or a comma the dot starts a number.
            // A name can end in $ (Sheet1$, from Excel); on its own that is the sign of an amount.
            var before = charAt(end - 1);
            if (before == '$' && end > 1) before = charAt(end - 2);
            return !CompletionController.IsIdentifierChar(before)
                   && before != ']' && before != '"' && before != ')' && before != '.';
        }

        /// <summary>True when the text before <paramref name="start"/> is a name that was opened with [ or ": <c>[Sales 2019Q</c>.</summary>
        private static bool IsInQuotedName(Func<int, char> charAt, int start)
        {
            var i = start - 1;
            while (i >= 0 && CompletionController.IsBracketedNameChar(charAt(i))) i--;
            if (i < 0 || charAt(i) != '"') return i >= 0 && charAt(i) == '[';

            var opens = true;
            while (--i >= 0 && charAt(i) != '\n')
                if (charAt(i) == '"') opens = !opens;
            return opens;
        }
    }
}
