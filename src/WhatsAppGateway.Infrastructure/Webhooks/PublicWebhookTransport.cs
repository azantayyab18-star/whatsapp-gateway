using System.Net;
using System.Net.Sockets;
using WhatsAppGateway.Application.Common;

namespace WhatsAppGateway.Infrastructure.Webhooks;

public static class PublicWebhookTransport
{
    public static HttpMessageHandler Create() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        ConnectCallback = async (context, ct) =>
        {
            var endpoint = context.DnsEndPoint;
            var addresses = await Dns.GetHostAddressesAsync(endpoint.Host, ct);
            if (addresses.Length == 0 || addresses.Any(SsrfGuard.IsDisallowedAddress))
                throw new HttpRequestException("Webhook requires a public network address.");

            // Connect to the validated addresses directly, preserving the hostname for TLS.
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(addresses, endpoint.Port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
    };
}
