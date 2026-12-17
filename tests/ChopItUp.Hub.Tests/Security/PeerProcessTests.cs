using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using ChopItUp.Hub.Security;

namespace ChopItUp.Hub.Tests.Security;

/// <summary>Which local processes hold the client end of a loopback TCP connection, read through
/// libproc. The IPv6 case and the child-process case are what bind <c>MacProcesses</c>'s measured
/// struct offsets.</summary>
[Collection(ProcessStateCollection.Name)]
public sealed class PeerProcessTests
{
    private static (TcpListener listener, TcpClient client, TcpClient accepted) Connect(IPAddress loopback)
    {
        var listener = new TcpListener(loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var client = new TcpClient(loopback.AddressFamily);
        client.Connect(loopback, port);
        var accepted = listener.AcceptTcpClient();
        return (listener, client, accepted);
    }

    private static PeerProcess.Endpoints EndpointsFor(Socket accepted)
    {
        var remote = (IPEndPoint)accepted.RemoteEndPoint!;
        var local = (IPEndPoint)accepted.LocalEndPoint!;
        return new PeerProcess.Endpoints(remote.Address, remote.Port, local.Address, local.Port);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    public void The_client_end_of_an_IPv4_or_IPv6_loopback_connection_resolves_to_this_process(string loopback)
    {
        var (listener, client, accepted) = Connect(IPAddress.Parse(loopback));
        try
        {
            Assert.Equal([Environment.ProcessId], PeerProcess.OwningPids(EndpointsFor(accepted.Client)));
        }
        finally { client.Dispose(); accepted.Dispose(); listener.Stop(); }
    }

    [Fact]
    public async Task A_connection_from_another_process_resolves_to_that_process()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var psi = new ProcessStartInfo("/usr/bin/nc") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true };
        foreach (var a in new[] { "127.0.0.1", port.ToString() }) psi.ArgumentList.Add(a);
        using var nc = Process.Start(psi)!;
        try
        {
            using var accepted = await listener.AcceptSocketAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal([nc.Id], PeerProcess.OwningPids(EndpointsFor(accepted)));
        }
        finally
        {
            nc.Kill();
            listener.Stop();
        }
    }

    [Fact]
    public void A_row_whose_hub_end_differs_is_not_matched()
    {
        var (listener, client, accepted) = Connect(IPAddress.Loopback);
        try
        {
            var e = EndpointsFor(accepted.Client);
            using var spare = new TcpListener(IPAddress.Loopback, 0);
            spare.Start();
            var otherPort = ((IPEndPoint)spare.LocalEndpoint).Port;
            var wrong = new PeerProcess.Endpoints(e.RemoteAddress, e.RemotePort, e.LocalAddress, otherPort);
            Assert.Empty(PeerProcess.OwningPids(wrong));
        }
        finally { client.Dispose(); accepted.Dispose(); listener.Stop(); }
    }

    [Fact]
    public void A_port_with_no_established_connection_resolves_to_nothing()
    {
        var (listener, client, accepted) = Connect(IPAddress.Loopback);
        var e = EndpointsFor(accepted.Client);
        client.Dispose();
        accepted.Dispose();
        listener.Stop();

        Assert.Empty(PeerProcess.OwningPids(e));
    }

    [Fact]
    public void An_IPv4_mapped_peer_is_mapped_before_lookup()
    {
        var (listener, client, accepted) = Connect(IPAddress.Loopback);
        try
        {
            var e = EndpointsFor(accepted.Client);
            var mapped = new PeerProcess.Endpoints(e.RemoteAddress.MapToIPv6(), e.RemotePort, e.LocalAddress.MapToIPv6(), e.LocalPort);
            Assert.Equal([Environment.ProcessId], PeerProcess.OwningPids(mapped));
        }
        finally { client.Dispose(); accepted.Dispose(); listener.Stop(); }
    }

    [Fact]
    public void A_process_that_cannot_be_read_is_skipped_not_matched()
    {
        var (listener, client, accepted) = Connect(IPAddress.Loopback);
        try
        {
            // pid 1 is launchd, owned by root: the kernel will not list its descriptors to this user.
            Assert.Empty(PeerProcess.OwningPids(EndpointsFor(accepted.Client), [1, int.MaxValue]));
        }
        finally { client.Dispose(); accepted.Dispose(); listener.Stop(); }
    }
}
