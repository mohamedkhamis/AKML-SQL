using System.Net;
using System.Net.NetworkInformation;
using Serilog;

namespace AkmlSql.Engine.Team.Access;

/// <summary>
/// Spec 048 (T026, research R23): tells whether a connection's peer runs on this computer — the only place Team mode may be
/// turned on or off from, and what the handshake publishes as <c>CanManageTeamHere</c>.
/// </summary>
public interface ILocalAddresses
{
    /// <summary>True for loopback and for every unicast address of this computer's interfaces; false otherwise.</summary>
    bool IsLocal(IPAddress? address);
}

/// <summary>
/// The engine's <see cref="ILocalAddresses"/>. The interfaces are read on every call (once per connection), so an address the
/// computer gained after the engine started counts. <see cref="PeersAreRemoteVariable"/> set to <c>1</c> at start-up makes
/// every peer remote — a test seam that can only take the right away, never give it.
/// </summary>
public sealed class LocalAddresses : ILocalAddresses
{
    /// <summary>The test seam: <c>1</c> makes every peer remote.</summary>
    public const string PeersAreRemoteVariable = "AKML_TEST_PEERS_ARE_REMOTE";

    private readonly Func<IEnumerable<IPAddress>> _interfaceAddresses;
    private readonly bool _peersAreRemote;

    public LocalAddresses(Func<IEnumerable<IPAddress>>? interfaceAddresses = null, bool peersAreRemote = false)
    {
        _interfaceAddresses = interfaceAddresses ?? ReadInterfaceAddresses;
        _peersAreRemote = peersAreRemote;
    }

    /// <summary>The engine's instance: this computer's interfaces, with the seam read from the environment.</summary>
    public static LocalAddresses FromEnvironment(Func<string, string?>? getVariable = null)
    {
        var read = getVariable ?? Environment.GetEnvironmentVariable;
        var remote = string.Equals(read(PeersAreRemoteVariable), "1", StringComparison.Ordinal);
        if (remote) Log.Warning("LocalAddresses: {Variable}=1 — every browser is treated as remote", PeersAreRemoteVariable);
        return new LocalAddresses(peersAreRemote: remote);
    }

    public bool IsLocal(IPAddress? address)
    {
        if (address == null || _peersAreRemote) return false;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)) return false;

        var bytes = address.GetAddressBytes();
        IEnumerable<IPAddress> own;
        try
        {
            own = _interfaceAddresses();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "LocalAddresses: could not read this computer's addresses; treating {Address} as remote", address);
            return false;
        }

        foreach (var candidate in own)
        {
            var c = candidate.IsIPv4MappedToIPv6 ? candidate.MapToIPv4() : candidate;
            // Compare the address bytes, not IPAddress.Equals: a link-local peer may carry another scope id than the interface.
            if (c.AddressFamily == address.AddressFamily && c.GetAddressBytes().AsSpan().SequenceEqual(bytes))
                return true;
        }
        return false;
    }

    private static IEnumerable<IPAddress> ReadInterfaceAddresses()
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            UnicastIPAddressInformationCollection unicast;
            try
            {
                unicast = nic.GetIPProperties().UnicastAddresses;
            }
            catch (NetworkInformationException)
            {
                continue;
            }
            foreach (var info in unicast) yield return info.Address;
        }
    }
}
