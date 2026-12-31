using System;
using System.Runtime.CompilerServices;
using Bunit;

namespace AkmlSql.Web.Tests;

/// <summary>
/// bUnit waits one second for a component to reach a state, too short on a busy machine: chat tests failed at random while other
/// suites ran. A longer limit costs nothing when a test passes, and a state that never comes still fails it.
/// </summary>
internal static class BunitWaits
{
    [ModuleInitializer]
    internal static void BePatient() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(15);
}
