using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using AkmlSql.Engine.Team.Access;
using Xunit;

namespace AkmlSql.Engine.Tests.Team;

/// <summary>
/// Spec 048 (T026, research R23): "on the AKML server" means the connection's peer is one of this computer's addresses —
/// loopback or a unicast address of one of its interfaces. The test seam <c>AKML_TEST_PEERS_ARE_REMOTE=1</c> only ever
/// makes a peer remote.
/// </summary>
public class LocalAddressesTests
{
    private static readonly IPAddress Lan = IPAddress.Parse("10.20.30.40");
    private static readonly IPAddress LinkLocal = IPAddress.Parse("fe80::1234:5678:9abc:def0");

    private static LocalAddresses With(params IPAddress[] interfaceAddresses) => new(() => interfaceAddresses);

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.10.20.30")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    public void Loopback_is_local(string address)
    {
        Assert.True(With().IsLocal(IPAddress.Parse(address)));
    }

    [Fact]
    public void An_address_of_one_of_this_computers_interfaces_is_local()
    {
        var addresses = With(Lan, LinkLocal);

        Assert.True(addresses.IsLocal(IPAddress.Parse("10.20.30.40")));
        Assert.True(addresses.IsLocal(IPAddress.Parse("::ffff:10.20.30.40")));
    }

    [Fact]
    public void A_link_local_address_matches_whatever_its_scope_id()
    {
        var addresses = With(new IPAddress(LinkLocal.GetAddressBytes(), 7));

        Assert.True(addresses.IsLocal(new IPAddress(LinkLocal.GetAddressBytes(), 12)));
        Assert.True(addresses.IsLocal(LinkLocal));
    }

    [Theory]
    [InlineData("10.20.30.41")]
    [InlineData("203.0.113.5")]
    [InlineData("fe80::1")]
    [InlineData("0.0.0.0")]
    [InlineData("::")]
    public void Any_other_address_is_remote(string address)
    {
        Assert.False(With(Lan, LinkLocal).IsLocal(IPAddress.Parse(address)));
    }

    [Fact]
    public void No_address_is_remote()
    {
        Assert.False(With(Lan).IsLocal(null));
    }

    [Fact]
    public void The_test_seam_makes_every_peer_remote_even_loopback()
    {
        var addresses = new LocalAddresses(() => new[] { Lan }, peersAreRemote: true);

        Assert.False(addresses.IsLocal(IPAddress.Loopback));
        Assert.False(addresses.IsLocal(IPAddress.IPv6Loopback));
        Assert.False(addresses.IsLocal(Lan));
    }

    [Theory]
    [InlineData("1", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("0", false)]
    [InlineData("true", false)]
    public void The_seam_is_read_from_the_environment_variable_and_only_restricts(string? value, bool remote)
    {
        var addresses = LocalAddresses.FromEnvironment(name =>
            name == LocalAddresses.PeersAreRemoteVariable ? value : null);

        Assert.Equal(!remote, addresses.IsLocal(IPAddress.Loopback));
    }

    [Fact]
    public void The_default_source_reads_this_computers_interfaces()
    {
        var own = NetworkInterface.GetAllNetworkInterfaces()
            .SelectMany(i => i.GetIPProperties().UnicastAddresses)
            .Select(u => u.Address)
            .FirstOrDefault(a => !IPAddress.IsLoopback(a) && a.AddressFamily == AddressFamily.InterNetwork);
        if (own == null) return;   // a machine with loopback only has nothing more to prove

        Assert.True(LocalAddresses.FromEnvironment(_ => null).IsLocal(own));
    }
}
