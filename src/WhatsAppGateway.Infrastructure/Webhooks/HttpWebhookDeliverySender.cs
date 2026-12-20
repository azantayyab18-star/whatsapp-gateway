using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;

namespace WhatsAppGateway.Infrastructure.Webhooks;

public class HttpWebhookDeliverySender : IWebhookDeliverySender
{
    private readonly HttpClient _http;
    private readonly ILogger<HttpWebhookDeliverySender> _logger;

    public HttpWebhookDeliverySender(HttpClient http, ILogger<HttpWebhookDeliverySender> logger)
    {
        _http = http;
        _logger = logger;
    }

    public async Task<WebhookDeliveryAttemptResult> SendAsync(
        string url, string secret, string eventId, string eventType, string payloadJson, CancellationToken ct)
    {
        var ssrfCheck = await CheckNotDisallowedTargetAsync(url, eventId, ct);
        if (ssrfCheck is not null)
        {
            return ssrfCheck;
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(payloadJson, Encoding.UTF8, "application/json")
        };

        request.Headers.TryAddWithoutValidation("X-Webhook-Event", eventType);
        request.Headers.TryAddWithoutValidation("X-Webhook-Delivery", eventId);
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        request.Headers.TryAddWithoutValidation("X-Webhook-Timestamp", timestamp);
        request.Headers.TryAddWithoutValidation("X-Webhook-Signature", $"sha256={Sign(secret, timestamp + "." + payloadJson)}");
        request.Headers.TryAddWithoutValidation("X-Webhook-Signature-Legacy", $"sha256={Sign(secret, payloadJson)}");

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, ct);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning("Webhook delivery {DeliveryId} timed out", eventId);
            return new WebhookDeliveryAttemptResult(false, IsTransient: true, null, "Request timed out.");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "Webhook delivery {DeliveryId} failed to connect", eventId);
            return new WebhookDeliveryAttemptResult(false, IsTransient: true, null, "Connection failed.");
        }

        using (response)
        {
            var status = (int)response.StatusCode;

            if (response.IsSuccessStatusCode)
            {
                return new WebhookDeliveryAttemptResult(true, IsTransient: false, status, null);
            }

            var isTransient = status is 408 or 429 || status >= 500;

            _logger.LogWarning(
                "Webhook delivery {DeliveryId} received HTTP {StatusCode} ({Classification})",
                eventId, status, isTransient ? "retryable" : "terminal");

            return new WebhookDeliveryAttemptResult(
                false, isTransient, status, $"Subscriber responded with HTTP {status}.");
        }
    }

    private async Task<WebhookDeliveryAttemptResult?> CheckNotDisallowedTargetAsync(
        string url, string eventId, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return new WebhookDeliveryAttemptResult(false, IsTransient: false, null, "Webhook URL is malformed.");
        }

        if (IPAddress.TryParse(uri.Host, out var literalIp))
        {
            return SsrfGuard.IsDisallowedAddress(literalIp)
                ? new WebhookDeliveryAttemptResult(
                    false, IsTransient: false, null, "Webhook URL targets a disallowed network address.")
                : null;
        }

        IPAddress[] resolved;
        try
        {
            resolved = await Dns.GetHostAddressesAsync(uri.Host, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Webhook delivery {DeliveryId} DNS resolution failed", eventId);
            return new WebhookDeliveryAttemptResult(false, IsTransient: true, null, "DNS resolution failed.");
        }

        if (resolved.Length == 0)
        {
            return new WebhookDeliveryAttemptResult(false, IsTransient: true, null, "DNS resolution returned no addresses.");
        }

        if (resolved.Any(SsrfGuard.IsDisallowedAddress))
        {
            _logger.LogWarning(
                "Webhook delivery {DeliveryId} blocked — target resolves to a disallowed network address", eventId);
            return new WebhookDeliveryAttemptResult(
                false, IsTransient: false, null, "Webhook URL resolves to a disallowed network address.");
        }

        return null;
    }

    private static string Sign(string secret, string payloadJson)
    {
        var keyBytes = Encoding.UTF8.GetBytes(secret);
        var payloadBytes = Encoding.UTF8.GetBytes(payloadJson);
        var hash = HMACSHA256.HashData(keyBytes, payloadBytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
