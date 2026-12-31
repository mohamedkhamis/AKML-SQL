using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core.Ipc;
using AkmlSql.Engine.Team.Sessions;
using Serilog;

namespace AkmlSql.Engine.Pairing
{
    /// <summary>
    /// Spec 043 follow-up (review): which web page a bridge request came from, as an ambient set by the transport for the life
    /// of the WebSocket connection (as <see cref="BridgeSourceIp"/> is). Null for named-pipe requests. A session's password is
    /// copied only into a request from the page that connected that session (<see cref="SessionPasswordCopy"/>).
    ///
    /// <para>
    /// The origin is the page, not the socket: after a link drop the page opens a new socket and its tabs keep their sessions,
    /// so the socket id alone would refuse every copy until a reload. The page makes one random id and sends it on each
    /// handshake (<c>HandshakeRequest.ClientInstanceId</c>); <see cref="Adopt"/> records it once the handshake is accepted. A
    /// client that sends none (an older build) stays the socket, as before.
    /// </para>
    ///
    /// <para>
    /// The ambient holds a mutable per-connection object: the handshake is answered in a child async context, where assigning
    /// an <see cref="AsyncLocal{T}"/> would not flow back to the transport's read loop. Setting a field on the shared object
    /// does, and every request the loop dispatches afterwards sees it.
    /// </para>
    /// </summary>
    internal static class BridgeConnection
    {
        private static readonly AsyncLocal<Holder?> Ambient = new();

        /// <summary>
        /// Spec 047 (ENG-001): the open connections, so a revoked pairing's connections can be closed at once.
        /// A connection is listed from <see cref="Set"/> until its scope is disposed.
        /// </summary>
        private static readonly ConcurrentDictionary<Holder, byte> Live = new(ReferenceEqualityComparer.Instance);

        /// <summary><c>page:{id}</c> once the page's id was adopted, otherwise <c>socket:{id}</c>; null outside the bridge.</summary>
        public static string? Current => Ambient.Value?.Origin;

        /// <summary>
        /// Spec 047 (ENG-001): the SHA-256 hash of the pairing token the connection authenticated with, recorded by the
        /// handshake (<see cref="SetTokenHash"/>); null outside the bridge and for a connection that needed no pairing.
        /// </summary>
        public static string? CurrentTokenHash => Ambient.Value?.TokenHash;

        /// <summary>The close reason of a revoked pairing (spec 047; contracts/ipc-team.md §2.3).</summary>
        public const string PairingRevokedReason = "pairing revoked";

        /// <summary>
        /// Spec 048 (T025): who this connection's requests act for: the owner with Team mode never or off (bound at the
        /// handshake), the signed-in user with Team mode on; null outside the bridge and before it is bound.
        /// </summary>
        public static TeamPrincipal? CurrentPrincipal => Ambient.Value?.Principal;

        /// <summary>
        /// Spec 048 (T025, contracts/ipc-team.md §2.2): the connection has passed the Team gate (an accepted handshake or
        /// sign-in). False outside the bridge.
        /// </summary>
        public static bool IsAuthenticated => Ambient.Value?.IsAuthenticated ?? false;

        /// <summary>
        /// Spec 048 (T025, research R23): the browser runs on this computer (its peer address is one of this computer's),
        /// so the owner may manage Team mode from it. Set by the transport at accept; false outside the bridge.
        /// </summary>
        public static bool IsOnServer => Ambient.Value?.IsOnServer ?? false;

        /// <summary>Starts a connection's scope with its socket id; disposing it restores the previous value.</summary>
        public static IDisposable Set(string? socketId)
        {
            var previous = Ambient.Value;
            var holder = string.IsNullOrEmpty(socketId) ? null : new Holder(socketId!);
            Ambient.Value = holder;
            if (holder != null) Live[holder] = 0;
            return new Scope(previous, holder);
        }

        /// <summary>
        /// Spec 047 (ENG-001): records the pairing an accepted handshake used. Ignored outside a connection's scope. The
        /// handshake answers in a child async context; the shared holder makes it visible to the transport's loop.
        /// </summary>
        public static void SetTokenHash(string? tokenHash)
        {
            if (Ambient.Value is { } holder) holder.TokenHash = tokenHash;
        }

        /// <summary>
        /// Spec 047 (ENG-001), spec 048: how the transport closes this connection; the argument is the close reason the
        /// browser reads (contracts/ipc-team.md §2.3).
        /// </summary>
        public static void SetCloser(Func<string, Task>? close)
        {
            if (Ambient.Value is { } holder) holder.Close = close;
        }

        /// <summary>Spec 048 (T025): binds (or, with null, clears) the principal. Ignored outside a connection's scope.</summary>
        public static void SetPrincipal(TeamPrincipal? principal)
        {
            if (Ambient.Value is { } holder) holder.Principal = principal;
        }

        /// <summary>Spec 048 (T025): marks the connection as past the Team gate. Ignored outside a connection's scope.</summary>
        public static void SetAuthenticated(bool authenticated)
        {
            if (Ambient.Value is { } holder) holder.IsAuthenticated = authenticated;
        }

        /// <summary>
        /// Spec 048 (T125, FR-032): the browser's process runs as the engine's own Windows user, so signing in as the engine's
        /// account is signing in as the browser's user (a Debug or hand-started engine, which cannot read another session's token,
        /// and its browser). Set by the transport at accept; false outside the bridge.
        /// </summary>
        public static bool IsBrowserTheEngineUser => Ambient.Value?.IsBrowserTheEngineUser ?? false;

        public static void SetBrowserIsTheEngineUser(bool same)
        {
            if (Ambient.Value is { } holder) holder.IsBrowserTheEngineUser = same;
        }

        /// <summary>
        /// Spec 048 (T125): the browser's Windows user is known — resolved to a token (<see cref="BridgeCaller"/>), or the
        /// engine's own user.
        /// </summary>
        public static bool BrowserUserResolved => BridgeCaller.Current != null || IsBrowserTheEngineUser;

        /// <summary>Spec 048 (T025): records whether the browser runs on this computer. Ignored outside a connection's scope.</summary>
        public static void SetOnServer(bool onServer)
        {
            if (Ambient.Value is { } holder) holder.IsOnServer = onServer;
        }

        /// <summary>
        /// Spec 048 (T025): how the transport sends this connection a notification (request id 0) under its send lock.
        /// Ignored outside a connection's scope.
        /// </summary>
        public static void SetNotifier(Func<RpcMessage, Task>? notify)
        {
            if (Ambient.Value is { } holder) holder.Notify = notify;
        }

        /// <summary>
        /// Spec 048 (T025): closes every open connection whose principal's sign-in session is one of
        /// <paramref name="signInSessionIds"/>, with <paramref name="reason"/>, and returns how many were asked to close.
        /// </summary>
        public static int CloseConnectionsForSignInSessions(IReadOnlyCollection<string> signInSessionIds, string reason)
        {
            if (signInSessionIds == null || signInSessionIds.Count == 0) return 0;
            var ids = new HashSet<string>(signInSessionIds, StringComparer.Ordinal);
            return CloseWhere(h => h.Principal?.SessionId is { } sid && ids.Contains(sid), reason);
        }

        /// <summary>
        /// Spec 048 (T030): closes the caller's own connection with <paramref name="reason"/> (the access guard found its
        /// session ended). False outside a connection's scope.
        /// </summary>
        public static bool CloseCurrent(string reason)
        {
            var current = Ambient.Value;
            return current != null && CloseWhere(h => ReferenceEquals(h, current), reason) > 0;
        }

        /// <summary>
        /// Spec 048 (T025): closes every open connection with <paramref name="reason"/> (Team mode turned on or off); with
        /// <paramref name="exceptCurrent"/> the caller's own connection stays open. Returns how many were asked to close.
        /// </summary>
        public static int CloseAll(string reason, bool exceptCurrent)
        {
            var current = exceptCurrent ? Ambient.Value : null;
            return CloseWhere(h => !ReferenceEquals(h, current), reason);
        }

        /// <summary>
        /// Spec 048 (T025): sends <paramref name="message"/> to every open connection that acts for <paramref name="userId"/>
        /// and returns how many were sent to. A notifier that fails is logged and still counted.
        /// </summary>
        public static int NotifyUser(string userId, RpcMessage message) =>
            string.IsNullOrEmpty(userId) ? 0 : NotifyWhere(p => string.Equals(p.UserId, userId, StringComparison.Ordinal), message, readsFollow: true);

        /// <summary>The same for the connections of one sign-in session, the windows of one browser (UI test 2026-12-29, SI-21). These
        /// messages are about the idle time; a page reads nothing after them.</summary>
        public static int NotifySignInSession(string signInSessionId, RpcMessage message) =>
            string.IsNullOrEmpty(signInSessionId) ? 0 : NotifyWhere(p => string.Equals(p.SessionId, signInSessionId, StringComparison.Ordinal), message, readsFollow: false);

        private static int NotifyWhere(Func<TeamPrincipal, bool> match, RpcMessage message, bool readsFollow)
        {
            if (message == null) return 0;
            var sent = 0;
            foreach (var holder in Live.Keys)
            {
                if (holder.Principal is not { } principal || !match(principal)) continue;
                var notify = holder.Notify;
                if (notify == null) continue;
                sent++;
                if (readsFollow) holder.NotifiedAt = Environment.TickCount64;   // before it is sent: the page answers at once
                try
                {
                    notify(message).ContinueWith(t => Log.Warning(t.Exception, "BridgeConnection: a notification could not be sent"),
                        TaskContinuationOptions.OnlyOnFaulted);
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "BridgeConnection: a notification could not be sent");
                }
            }
            return sent;
        }

        private static int CloseWhere(Func<Holder, bool> match, string reason)
        {
            var closed = 0;
            foreach (var holder in Live.Keys)
            {
                if (!match(holder)) continue;
                closed++;
                var close = holder.Close;
                if (close == null) continue;
                try
                {
                    var task = close(reason);
                    task.ContinueWith(t => Log.Warning(t.Exception, "BridgeConnection: closing a connection ({Reason}) failed", reason),
                        TaskContinuationOptions.OnlyOnFaulted);
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "BridgeConnection: closing a connection ({Reason}) failed", reason);
                }
            }
            return closed;
        }

        /// <summary>
        /// Spec 047 (ENG-001): closes every open connection that authenticated with <paramref name="tokenHash"/> and returns
        /// how many were asked to close. A closer that fails is logged and still counted: its connection is being torn down.
        /// </summary>
        public static int CloseConnectionsWithToken(string tokenHash)
        {
            if (string.IsNullOrEmpty(tokenHash)) return 0;
            return CloseWhere(h => string.Equals(h.TokenHash, tokenHash, StringComparison.Ordinal), PairingRevokedReason);
        }

        /// <summary>
        /// Records the page id an accepted handshake sent. Ignored outside a connection's scope, when the id does not look like
        /// one (16 to 64 characters of letters, digits, '-' and '_'), and once the connection already has one: a socket belongs
        /// to one page.
        /// </summary>
        public static void Adopt(string? clientInstanceId)
        {
            if (Ambient.Value is { } holder && IsValidId(clientInstanceId))
                holder.Adopt(clientInstanceId!);
        }

        /// <summary>
        /// UI test 2026-12-29, SI-21: the page id a handshake sent that must be followed by a sign-in. It is not the
        /// connection's origin (<see cref="Adopt"/>); the sign-in only tells its session which page it came from.
        /// </summary>
        public static string? SignInPage => Ambient.Value?.SignInPage;

        public static void SetSignInPage(string? clientInstanceId)
        {
            if (Ambient.Value is { } holder && IsValidId(clientInstanceId)) holder.SignInPage = clientInstanceId;
        }

        /// <summary>SI-21: how long after a page connected again by itself, or was told of a change (CD-4), its requests are still the
        /// reads that this caused.</summary>
        internal static readonly TimeSpan ReconnectReads = TimeSpan.FromSeconds(15);

        /// <summary>
        /// SI-21: a page that was already there connected again a moment ago and reads its state anew, which nobody asked it to.
        /// False outside the bridge.
        /// </summary>
        public static bool IsReconnecting => IsRecent(Ambient.Value?.ReconnectedAt);

        /// <summary>
        /// UI test 2026-12-29, CD-4: an administrator changed something of this user a moment ago and the page was told
        /// (<see cref="NotifyUser"/>). What each open page reads anew then is the page's own affair, so it is told by the moment and
        /// not by a list of requests. False outside the bridge.
        /// </summary>
        public static bool IsReadingAfterNotice => IsRecent(Ambient.Value?.NotifiedAt);

        private static bool IsRecent(long? at) =>
            at is { } then && then != 0 && Environment.TickCount64 - then < (long)ReconnectReads.TotalMilliseconds;

        /// <param name="ago">For tests: the reconnect was this long ago.</param>
        public static void SetReconnected(TimeSpan ago = default)
        {
            if (Ambient.Value is { } holder) holder.ReconnectedAt = Environment.TickCount64 - (long)ago.TotalMilliseconds;
        }

        /// <summary>For tests: the last notice was this long ago.</summary>
        internal static void SetNotified(TimeSpan ago)
        {
            if (Ambient.Value is { } holder) holder.NotifiedAt = Environment.TickCount64 - (long)ago.TotalMilliseconds;
        }

        internal static bool IsValidId(string? id)
        {
            if (id is null || id.Length < 16 || id.Length > 64) return false;
            foreach (var c in id)
            {
                if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_')) return false;
            }
            return true;
        }

        private sealed class Holder
        {
            private string? _pageId;    // written once, read from any thread-pool thread answering a request
            private string? _tokenHash;
            private Func<string, Task>? _close;
            private TeamPrincipal? _principal;
            private Func<RpcMessage, Task>? _notify;
            private int _authenticated;
            private int _onServer;

            public Holder(string socketId) => SocketId = socketId;

            public string SocketId { get; }

            public string Origin => Volatile.Read(ref _pageId) is { } page ? "page:" + page : "socket:" + SocketId;

            public string? TokenHash
            {
                get => Volatile.Read(ref _tokenHash);
                set => Volatile.Write(ref _tokenHash, value);
            }

            public Func<string, Task>? Close
            {
                get => Volatile.Read(ref _close);
                set => Volatile.Write(ref _close, value);
            }

            public TeamPrincipal? Principal
            {
                get => Volatile.Read(ref _principal);
                set => Volatile.Write(ref _principal, value);
            }

            public Func<RpcMessage, Task>? Notify
            {
                get => Volatile.Read(ref _notify);
                set => Volatile.Write(ref _notify, value);
            }

            public bool IsAuthenticated
            {
                get => Volatile.Read(ref _authenticated) != 0;
                set => Volatile.Write(ref _authenticated, value ? 1 : 0);
            }

            public bool IsOnServer
            {
                get => Volatile.Read(ref _onServer) != 0;
                set => Volatile.Write(ref _onServer, value ? 1 : 0);
            }

            private string? _signInPage;
            private long _reconnectedAt;

            public string? SignInPage
            {
                get => Volatile.Read(ref _signInPage);
                set => Volatile.Write(ref _signInPage, value);
            }

            /// <summary><see cref="Environment.TickCount64"/> at the reconnect, 0 for a connection that is none.</summary>
            public long ReconnectedAt
            {
                get => Interlocked.Read(ref _reconnectedAt);
                set => Interlocked.Exchange(ref _reconnectedAt, value);
            }

            private long _notifiedAt;

            /// <summary><see cref="Environment.TickCount64"/> when this user's pages were last told of a change, 0 for never.</summary>
            public long NotifiedAt
            {
                get => Interlocked.Read(ref _notifiedAt);
                set => Interlocked.Exchange(ref _notifiedAt, value);
            }

            private int _engineUser;

            public bool IsBrowserTheEngineUser
            {
                get => Volatile.Read(ref _engineUser) != 0;
                set => Volatile.Write(ref _engineUser, value ? 1 : 0);
            }

            public void Adopt(string pageId) => Interlocked.CompareExchange(ref _pageId, pageId, null);
        }

        private sealed class Scope : IDisposable
        {
            private readonly Holder? _previous;
            private readonly Holder? _own;
            private bool _disposed;

            public Scope(Holder? previous, Holder? own)
            {
                _previous = previous;
                _own = own;
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                if (_own != null) Live.TryRemove(_own, out _);
                Ambient.Value = _previous;
            }
        }
    }
}
