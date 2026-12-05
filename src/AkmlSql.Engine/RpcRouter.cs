using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Transports;
using MessagePack;
using Serilog;

namespace AkmlSql.Engine
{
    /// <summary>
    /// Spec 021 (web edition) — M0 transport abstraction.
    /// Per-process router that owns the message-type → handler map. Transports forward inbound
    /// <see cref="RpcMessage"/> frames here via <see cref="RouteAsync"/>; the router
    /// deserialises the payload, invokes the handler, and re-serialises the response.
    ///
    /// Registration is explicit via <see cref="Register{TReq,TResp}"/>. A future task (T021)
    /// adds reflection-based scanning that mirrors the analyser's <c>RuleRegistry</c> pattern;
    /// for now M0.1 leaves registration manual so handlers are migrated incrementally without
    /// hidden side effects.
    ///
    /// Threading: handler entries are stored in a <see cref="ConcurrentDictionary{TKey,TValue}"/>
    /// so concurrent transports may dispatch in parallel. Registration is expected to happen
    /// once during engine startup (single-threaded), but the dictionary tolerates concurrent
    /// writes too.
    /// </summary>
    public sealed class RpcRouter
    {
        private readonly ConcurrentDictionary<int, IHandlerAdapter> _adapters = new();

        public void Register<TReq, TResp>(IRpcRequestHandler<TReq, TResp> handler)
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            var adapter = new TypedHandlerAdapter<TReq, TResp>(handler);
            if (!_adapters.TryAdd(handler.RequestMessageType, adapter))
            {
                throw new InvalidOperationException(
                    $"RpcRouter: a handler for MessageType {handler.RequestMessageType} is already registered.");
            }
        }

        public bool IsRegistered(int requestMessageType) => _adapters.ContainsKey(requestMessageType);

        /// <summary>
        /// Spec 042 (FR-092): an optional check that runs before the handler is looked up. It returns a ready
        /// response to answer the request itself (a PostgreSQL session asking for a surface that has no PostgreSQL
        /// implementation) or <see langword="null"/> to let the request through. Null by default, so a router
        /// built without it behaves exactly as before.
        /// </summary>
        public Func<RpcMessage, RpcContext, RpcMessage?>? DialectGuard { get; set; }

        /// <summary>
        /// Spec 048 (contracts/authorization.md §1): who may make this request with Team mode on, and, with Team mode not on,
        /// the refusal of the requests that exist only for Team mode ("Team mode is off."). Asked before
        /// <see cref="DialectGuard"/> and the handler; returns the refusal to send, or <see langword="null"/> to go on. Null by
        /// default, so a router built without it behaves exactly as before.
        /// </summary>
        public Func<RpcMessage, RpcContext, RpcMessage?>? AccessGuard { get; set; }

        /// <summary>
        /// Spec 022 (M0 closure) -- P2 / US2. Register a raw-envelope handler that processes the
        /// inbound <see cref="RpcMessage"/> directly and produces the full response envelope. Used
        /// for delegating handlers (session save/restore/delete, history, productivity, navigation,
        /// the AI bridge, AiStreamCancel, the spec-014 stubs) that already package their own
        /// response envelopes and do not benefit from the typed <see cref="Register{TReq,TResp}"/>
        /// path's MessagePack deserialise/serialise loop.
        ///
        /// <para>Throws <see cref="InvalidOperationException"/> if a handler -- typed or raw -- is
        /// already registered for <paramref name="messageType"/>. Same semantics as
        /// <see cref="Register{TReq,TResp}"/>.</para>
        /// </summary>
        public void RegisterRaw(int messageType, Func<RpcMessage, CancellationToken, Task<RpcMessage?>> handler)
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            if (!_adapters.TryAdd(messageType, new RawHandlerAdapter(handler)))
            {
                throw new InvalidOperationException(
                    $"RpcRouter: a handler for MessageType {messageType} is already registered.");
            }
        }

        /// <summary>The set of message-type codes currently registered with this router.</summary>
        public IReadOnlyCollection<int> RegisteredMessageTypes => (IReadOnlyCollection<int>)_adapters.Keys;

        /// <summary>Spec 048: the request DTO a typed handler takes for <paramref name="messageType"/>; null for raw and unregistered types.</summary>
        public Type? RequestTypeOf(int messageType) =>
            _adapters.TryGetValue(messageType, out var adapter) ? adapter.RequestType : null;

        /// <summary>
        /// Spec 021 (web edition) -- M0 task T021. Reflectively discover and register every
        /// concrete <see cref="IRpcRequestHandler{TReq,TResp}"/> in <paramref name="assembly"/>
        /// (or the calling assembly when null) that has a public parameterless constructor.
        /// Mirrors the <c>RuleRegistry</c> pattern used by the analyser.
        ///
        /// <para>
        /// Handlers with constructor dependencies (e.g. <c>CompletionHandler</c> which needs a
        /// <c>CompletionEngine</c>) are silently skipped -- they must be registered via the
        /// explicit <see cref="Register{TReq,TResp}"/> path. <c>RegisterAllInAssembly</c> is
        /// therefore additive: callers typically call it first for the dependency-free
        /// handlers, then explicitly register the rest.
        /// </para>
        ///
        /// <para>
        /// Already-registered message-types are NOT overwritten: a subsequent explicit
        /// <see cref="Register{TReq,TResp}"/> call for the same code will throw, but an
        /// earlier explicit registration wins over this method silently.
        /// </para>
        /// </summary>
        /// <returns>The number of handlers actually registered.</returns>
        public int RegisterAllInAssembly(Assembly? assembly = null)
        {
            assembly ??= Assembly.GetCallingAssembly();
            var handlerOpenGeneric = typeof(IRpcRequestHandler<,>);
            var registerMethod = typeof(RpcRouter)
                .GetMethod(nameof(Register), BindingFlags.Public | BindingFlags.Instance)!;

            int registered = 0;
            foreach (var type in assembly.GetTypes())
            {
                if (type.IsAbstract || type.IsInterface || !type.IsClass) continue;
                if (type.GetConstructor(Type.EmptyTypes) == null) continue;

                // Find the closed IRpcRequestHandler<TReq,TResp> the type implements (if any).
                var handlerInterface = type.GetInterfaces().FirstOrDefault(i =>
                    i.IsGenericType && i.GetGenericTypeDefinition() == handlerOpenGeneric);
                if (handlerInterface == null) continue;

                object instance;
                try { instance = Activator.CreateInstance(type)!; }
                catch { continue; }

                // Read RequestMessageType up front to decide whether to clobber.
                var requestType = (int)handlerInterface.GetProperty(nameof(IRpcRequestHandler<int, int>.RequestMessageType))!
                    .GetValue(instance)!;
                if (_adapters.ContainsKey(requestType)) continue;

                var typeArgs = handlerInterface.GetGenericArguments();
                registerMethod.MakeGenericMethod(typeArgs).Invoke(this, new[] { instance });
                registered++;
            }
            return registered;
        }

        /// <summary>
        /// Resolve the message-type, deserialise the payload, dispatch to the handler, and
        /// return the response frame (or <see langword="null"/> if the request has no handler
        /// or the handler is notification-only).
        /// </summary>
        public async Task<RpcMessage?> RouteAsync(RpcMessage msg, RpcContext ctx, CancellationToken ct)
        {
            if (msg == null) throw new ArgumentNullException(nameof(msg));
            if (ctx == null) throw new ArgumentNullException(nameof(ctx));

            // Spec 048 (authorization.md §1): with Team mode on, a type no handler serves is refused too, not left unanswered.
            var denied = AccessGuard?.Invoke(msg, ctx);
            if (denied != null)
            {
                return denied;
            }

            if (!_adapters.TryGetValue(msg.MessageType, out var adapter))
            {
                return null;
            }

            var refusal = DialectGuard?.Invoke(msg, ctx);
            if (refusal != null)
            {
                return refusal;
            }
            return await adapter.RouteAsync(msg, ctx, ct).ConfigureAwait(false);
        }

        // ------------------------------------------------------------------
        // Internal adapters — keep dictionary value type non-generic so all
        // registered handlers can sit in one map.
        // ------------------------------------------------------------------

        private interface IHandlerAdapter
        {
            Task<RpcMessage?> RouteAsync(RpcMessage msg, RpcContext ctx, CancellationToken ct);

            /// <summary>The request DTO a typed handler deserialises; null for a raw handler.</summary>
            Type? RequestType { get; }
        }

        /// <summary>
        /// Spec 022 (M0 closure) -- P2 / US2. Raw-envelope handler adapter. Bypasses the
        /// MessagePack deserialise / serialise loop; the registered function processes the
        /// inbound <see cref="RpcMessage"/> and returns the response (or <see langword="null"/>
        /// for notification-only handlers) directly.
        /// </summary>
        private sealed class RawHandlerAdapter : IHandlerAdapter
        {
            private readonly Func<RpcMessage, CancellationToken, Task<RpcMessage?>> _handler;
            public RawHandlerAdapter(Func<RpcMessage, CancellationToken, Task<RpcMessage?>> handler)
                => _handler = handler;
            public Task<RpcMessage?> RouteAsync(RpcMessage msg, RpcContext ctx, CancellationToken ct)
                => _handler(msg, ct);

            public Type? RequestType => null;
        }

        private sealed class TypedHandlerAdapter<TReq, TResp> : IHandlerAdapter
        {
            private readonly IRpcRequestHandler<TReq, TResp> _handler;
            public TypedHandlerAdapter(IRpcRequestHandler<TReq, TResp> handler) => _handler = handler;

            public Type? RequestType => typeof(TReq);

            public async Task<RpcMessage?> RouteAsync(RpcMessage msg, RpcContext ctx, CancellationToken ct)
            {
                var payload = msg.Payload ?? Array.Empty<byte>();
                TReq request;
                if (payload.Length == 0)
                {
                    // Spec 022 (M0 closure) -- P3 / US3. Mirror the legacy Server/TypedHandlerAdapter
                    // behaviour: when the handler doesn't opt into empty payloads, reject the request
                    // with a typed error envelope instead of passing default(TReq) into a handler
                    // that would then crash on a null dereference.
                    if (!_handler.AllowsEmptyPayload)
                    {
                        return RpcResponseFactory.CreateErrorResponse("Payload required", msg.RequestId);
                    }
                    request = default!;
                }
                else
                {
                    request = MessagePackSerializer.Deserialize<TReq>(payload, cancellationToken: ct);
                }

                // Spec 048 (authorization.md §5): another user's engine session is absent to this caller. The refusal is the
                // same whether it exists or not; a notification (request id 0) is dropped.
                if (request is ISessionScoped scoped && !Team.Access.SessionAccess.Allows(ctx.Sessions, scoped.SessionId))
                {
                    Log.Information("RpcRouter: refused MessageType={Type}: the session it names is not the caller's", msg.MessageType);
                    return msg.RequestId == 0
                        ? null
                        : RpcResponseFactory.CreateErrorResponse(Team.Access.SessionAccess.NotAvailableText, msg.RequestId);
                }

                TResp response;
                try
                {
                    response = await _handler.HandleAsync(request, ctx, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (_handler.SwallowCancellation)
                {
                    // Spec 022 (M0 closure) -- P3 / US3. Refactoring handlers + AI ghost-text rely
                    // on SwallowCancellation to convert a superseded request into "no response"
                    // rather than tearing down the transport accept loop.
                    return null;
                }

                if (_handler.ResponseMessageType == 0)
                {
                    // Notification-style — handler ran but no response frame is written.
                    return null;
                }

                var respPayload = MessagePackSerializer.Serialize(response, cancellationToken: ct);
                return new RpcMessage
                {
                    MessageType = _handler.ResponseMessageType,
                    RequestId = msg.RequestId,
                    Payload = respPayload,
                };
            }
        }
    }
}
