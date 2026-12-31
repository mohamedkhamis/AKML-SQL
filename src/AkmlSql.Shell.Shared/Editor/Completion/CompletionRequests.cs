#nullable enable
using System;
using AkmlSql.Core.Ipc.Messages;

namespace AkmlSql.Shell.Shared.Editor.Completion
{
    /// <summary>What to do with an answer of the engine.</summary>
    internal enum AnswerUse
    {
        /// <summary>Drop it: it is late, or a newer request is still on its way.</summary>
        Ignore,
        /// <summary>Put it into the suggestions box.</summary>
        Show,
        /// <summary>It is for the word as it was, and not enough for the word as it is now: ask again.</summary>
        AskAgain,
        /// <summary>Close the box: nothing that fits the caret is coming any more.</summary>
        Close,
    }

    /// <summary>
    /// Which answer of the engine the suggestions box may show.
    /// <para>
    /// An answer takes a fifth of a second or more, and the user types on. In <c>WHERE o.</c> the answer for <c>o</c> used to
    /// come after the dot and was shown as the list of <c>o.</c>; the right one, a moment later, was dropped. A request
    /// therefore belongs to a place: the offset at which the name at the caret starts. An answer is shown only while the
    /// caret is still in that name.
    /// </para>
    /// <para>Only used on the UI thread.</para>
    /// </summary>
    internal sealed class CompletionRequests
    {
        internal readonly struct Request
        {
            public Request(int number, int place, int caret, string? objectsAfter)
            {
                Number = number;
                Place = place;
                Caret = caret;
                ObjectsAfter = objectsAfter;
            }

            public int Number { get; }

            /// <summary>Where the name at the caret started when the request was made.</summary>
            public int Place { get; }

            /// <summary>Where the caret was when the request was made.</summary>
            public int Caret { get; }

            /// <summary>Typed after this keyword, FROM, JOIN …: the list is to hold objects and no keywords. Null: any other list.</summary>
            public string? ObjectsAfter { get; }
        }

        private Request _newest = new Request(0, -1, -1, null);
        private bool _waiting;
        private int _stoppedAt;
        private int _shownPlace = -1;

        /// <summary>The place that the box on the screen belongs to.</summary>
        public int Place => _newest.Place;

        /// <summary>Whether the box on the screen belongs to the text at the caret.</summary>
        /// <param name="place">Where the name at the caret starts now.</param>
        /// <param name="word">The part of that name in front of the caret.</param>
        /// <param name="filter">What the list is filtered by.</param>
        public bool FitsCaret(int place, string word, string filter) =>
            place == _newest.Place && string.Equals(word, filter, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Where the name at the caret starts. An opening [ or " is part of the name: the list for <c>dbo.</c> is also the one
        /// for <c>dbo.[</c>.
        /// </summary>
        public static int PlaceOf(Func<int, char> charAt, int caret)
        {
            var start = caret;
            while (start > 0 && CompletionController.IsIdentifierChar(charAt(start - 1))) start--;
            return start > 0 && (charAt(start - 1) == '[' || charAt(start - 1) == '"') ? start - 1 : start;
        }

        /// <summary>Notes a new request; an earlier one for another word is not wanted any more.</summary>
        public Request Start(int place, int caret, string? objectsAfter = null)
        {
            // The letters typed while the list after "FROM " is on its way belong to the same word.
            if (_waiting && place == _newest.Place) objectsAfter ??= _newest.ObjectsAfter;
            _newest = new Request(_newest.Number + 1, place, caret, objectsAfter);
            _waiting = true;
            return _newest;
        }

        /// <summary>True when the list that was shown last was the one for the word of this request.</summary>
        public bool WasShownFor(Request request) => request.Place == _shownPlace;

        /// <summary>The box was closed: no answer to a request made before is to open or fill it.</summary>
        public void Stop()
        {
            _waiting = false;
            _stoppedAt = _newest.Number;
            _shownPlace = -1;
        }

        /// <summary>An answer with suggestions is there.</summary>
        /// <param name="request">The request it belongs to.</param>
        /// <param name="place">Where the name at the caret starts now.</param>
        /// <param name="caret">Where the caret is now.</param>
        /// <param name="matches">Whether any of its suggestions fits what is typed now.</param>
        public AnswerUse Answered(Request request, int place, int caret, bool matches)
        {
            if (!_waiting || request.Number <= _stoppedAt) return AnswerUse.Ignore;

            var newest = request.Number == _newest.Number;
            if (request.Place != place) return newest ? Close() : AnswerUse.Ignore;

            // It holds what fitted the word when it was asked for. With letters typed since, that is still a list to choose
            // from; with letters taken out again, something would be missing.
            if (matches && caret >= request.Caret)
            {
                _waiting = false;
                _shownPlace = place;
                return AnswerUse.Show;
            }

            if (!newest) return AnswerUse.Ignore;
            return caret == request.Caret ? Close() : AnswerUse.AskAgain;
        }

        /// <summary>A request brought nothing: there are no suggestions, or it failed.</summary>
        public AnswerUse BroughtNothing(Request request) =>
            _waiting && request.Number == _newest.Number ? Close() : AnswerUse.Ignore;

        private AnswerUse Close()
        {
            Stop();
            return AnswerUse.Close;
        }

        /// <summary>
        /// The list after FROM, JOIN …: without its keywords, so that Tab does not write one by accident. They stay when no
        /// object fits what is typed. FROM stays after DELETE, and INTO after INSERT: in <c>INSERT in</c>, Tab wrote the view
        /// Invoices. After INTO itself it goes, or <c>INSERT INTO int</c> and Tab writes a second one.
        /// </summary>
        /// <param name="models">What the engine offers.</param>
        /// <param name="after">The keyword in front of the name.</param>
        /// <param name="word">What is typed of the name.</param>
        /// <param name="prefixOnly">Only what starts with the word fits it.</param>
        public static CompletionItemModel[] ObjectsOnly(CompletionItemModel[] models, string after, string word, bool prefixOnly)
        {
            var stays = after.ToUpperInvariant() switch { "DELETE" => "FROM", "INSERT" => "INTO", _ => null };
            bool Is(CompletionItemModel m, CompletionObjectType type) => m.ObjectType == (int)type;
            bool Leaves(CompletionItemModel m) => Is(m, CompletionObjectType.Keyword)
                && !string.Equals(m.DisplayText, stays, StringComparison.OrdinalIgnoreCase);

            return Array.Exists(models, m => !Is(m, CompletionObjectType.Keyword) && !Is(m, CompletionObjectType.Snippet)
                                             && m.MatchesFilter(word, prefixOnly))
                ? Array.FindAll(models, m => !Leaves(m))
                : models;
        }
    }
}
