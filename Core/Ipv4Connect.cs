using System.Net;
using System.Net.Sockets;

namespace ItemPrices.Core;

/// <summary>
/// SocketsHttpHandler <c>ConnectCallback</c> shared by both HttpClients. It connects over IPv4 only,
/// which avoids VPN/IPv6 routing issues (error 10049). With the WireGuard tunnel on, the host it gets
/// is the SOCKS5 proxy (127.0.0.1), not the target; the target resolves at the far end of the tunnel.
/// </summary>
internal static class Ipv4Connect
{
    public static ValueTask<Stream> CallbackAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken) =>
        ConnectAsync(context.DnsEndPoint.Host, context.DnsEndPoint.Port, cancellationToken);

    public static async ValueTask<Stream> ConnectAsync(string host, int port, CancellationToken cancellationToken)
    {
        // GetHostAddressesAsync returns an IP literal as-is. Don't use GetHostEntryAsync: for an IP it
        // reverse-resolves to the machine name and returns the machine's LAN addresses. That turned the
        // tunnel's 127.0.0.1 SOCKS5 port into 192.168.x.x, and every proxied request was refused.
        var addresses = await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, cancellationToken).ConfigureAwait(false);
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };

        try
        {
            await socket.ConnectAsync(addresses, port, cancellationToken).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
