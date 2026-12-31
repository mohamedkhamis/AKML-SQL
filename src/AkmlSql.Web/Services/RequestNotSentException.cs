using System;

namespace AkmlSql.Web.Services;

/// <summary>
/// UI test 2026-12-29, GR-6: the link to the engine was already gone when a request was handed to it, so the engine never saw it. A
/// request that was sent and got no answer is another matter: the engine may have done what it asks.
/// </summary>
public sealed class RequestNotSentException(Exception cause)
    : InvalidOperationException("The connection is closed, so the request was not sent.", cause);
