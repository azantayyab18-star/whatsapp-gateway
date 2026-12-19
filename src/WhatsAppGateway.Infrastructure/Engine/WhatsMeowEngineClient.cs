using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Logging;
using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;

namespace WhatsAppGateway.Infrastructure.Engine;

// The single HTTP boundary between the .NET gateway and the Go engine —
// every call the Application layer makes to IWhatsAppEngine ends up here,
// nowhere else. Registered as a typed HttpClient (AddHttpClient<...>) in
// Program.cs, so the HttpClient itself is DI-managed, never `new
// HttpClient()`'d inside a method.
//
// Phase 8, Step 10 — failure mapping is no longer a single collapsed code.
// Connection failures, timeouts, malformed/empty bodies, and engine 5xx
// responses all still map to WhatsAppEngineUnavailable (503) — genuinely
// transient, worth retrying. The engine's own 404 ("instance not found" —
// see the Go engine's writeEngineError) and 409 ("not connected") are
// distinguished from that, since neither is fixed by retrying the same
// request — see ErrorCodes.EngineSessionNotFound/EngineInstanceNotConnected's
// doc comments for what each now enables downstream (MessageService's retry
// classification, InstanceService.GetStatusAsync's stale-state recovery).
public class WhatsMeowEngineClient : IWhatsAppEngine
{
    private readonly HttpClient _http;
    private readonly ILogger<WhatsMeowEngineClient> _logger;

    public WhatsMeowEngineClient(HttpClient http, ILogger<WhatsMeowEngineClient> logger)
    {
        _http = http;
        _logger = logger;
    }

    public async Task<Result<EngineInstanceHandle>> CreateInstanceAsync(Guid instanceId, CancellationToken ct)
    {
        var response = await SendAsync(HttpMethod.Post, $"/internal/instances/{instanceId}/create", null, ct);
        return response.IsSuccess
            ? Result<EngineInstanceHandle>.Success(new EngineInstanceHandle(instanceId.ToString()))
            : response.Error!;
    }

    public async Task<Result<bool>> ConnectAsync(Guid instanceId, CancellationToken ct)
    {
        var response = await SendAsync(HttpMethod.Post, $"/internal/instances/{instanceId}/connect", null, ct);
        return response.IsSuccess ? Result<bool>.Success(true) : response.Error!;
    }

    public async Task<Result<EngineQrResult>> GetQrAsync(Guid instanceId, CancellationToken ct)
    {
        var result = await SendAndReadAsync<EngineQrBody>(
            HttpMethod.Get, $"/internal/instances/{instanceId}/qr", null, ct);
        return result.IsSuccess
            ? Result<EngineQrResult>.Success(new EngineQrResult(result.Value!.QrCode, result.Value.ExpiresAt, result.Value.Ready, result.Value.QrImage))
            : result.Error!;
    }

    public async Task<Result<EngineStatusResult>> GetStatusAsync(Guid instanceId, CancellationToken ct)
    {
        var result = await SendAndReadAsync<EngineStatusBody>(
            HttpMethod.Get, $"/internal/instances/{instanceId}/status", null, ct);
        return result.IsSuccess
            ? Result<EngineStatusResult>.Success(new EngineStatusResult(result.Value!.Status, result.Value.PhoneNumber))
            : result.Error!;
    }

    public async Task<Result<EngineSendResult>> SendTextAsync(
        Guid instanceId, string toJid, string text, CancellationToken ct)
    {
        // NEVER log `text` — it's the actual message content.
        var body = new EngineSendTextBody(toJid, text);
        var result = await SendAndReadAsync<EngineSendResponseBody>(
            HttpMethod.Post, $"/internal/instances/{instanceId}/send-text", body, ct);
        return result.IsSuccess
            ? Result<EngineSendResult>.Success(new EngineSendResult(result.Value!.ExternalMessageId, result.Value.Status))
            : result.Error!;
    }

    public async Task<Result<EngineSendResult>> SendMediaAsync(
        Guid instanceId, EngineSendMediaRequest request, CancellationToken ct)
    {
        var body = new EngineSendMediaBody(
            request.ToJid, request.MediaUrl, request.Caption, request.FileName, request.MimeType, request.AsDocument);
        var result = await SendAndReadAsync<EngineSendResponseBody>(
            HttpMethod.Post, $"/internal/instances/{instanceId}/send-media", body, ct);
        return result.IsSuccess
            ? Result<EngineSendResult>.Success(new EngineSendResult(result.Value!.ExternalMessageId, result.Value.Status))
            : result.Error!;
    }

    public async Task<Result<bool>> LogoutAsync(Guid instanceId, CancellationToken ct)
    {
        var response = await SendAsync(HttpMethod.Post, $"/internal/instances/{instanceId}/logout", null, ct);
        return response.IsSuccess ? Result<bool>.Success(true) : response.Error!;
    }

    public async Task<Result<IReadOnlyList<EngineEvent>>> GetPendingEventsAsync(int take, CancellationToken ct)
    {
        var result = await SendAndReadAsync<List<EngineEventBody>>(
            HttpMethod.Get, $"/internal/events?take={take}", null, ct);
        return result.IsSuccess
            ? Result<IReadOnlyList<EngineEvent>>.Success(result.Value!
                .Select(e => new EngineEvent(e.Id, e.InstanceId, e.Type, e.Payload.GetRawText(), e.OccurredAt))
                .ToList())
            : result.Error!;
    }

    // ---- shared plumbing ----

    public Task<Result<bool>> AckEventsAsync(string upToId, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, "/internal/events/ack", new { upToId }, ct);

    private async Task<Result<bool>> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        var raw = await SendAndReadRawAsync(method, path, body, ct);
        if (!raw.IsSuccess)
        {
            return raw.Error!;
        }

        raw.Value!.Dispose();
        return Result<bool>.Success(true);
    }

    private async Task<Result<T>> SendAndReadAsync<T>(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        var raw = await SendAndReadRawAsync(method, path, body, ct);
        if (!raw.IsSuccess)
        {
            return raw.Error!;
        }

        using var response = raw.Value!;
        try
        {
            var parsed = await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct);
            if (parsed is null)
            {
                _logger.LogWarning("WhatsApp engine returned an empty body for {Method} {Path}", method, path);
                return AppError.ServiceUnavailable(
                    ErrorCodes.WhatsAppEngineUnavailable, "The WhatsApp engine returned an empty response.");
            }

            return Result<T>.Success(parsed);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException)
        {
            // Never log the raw body here — it's an engine response, not
            // expected to hold secrets, but logging arbitrary unparsed
            // bytes is a bad habit worth not forming.
            _logger.LogWarning(ex, "WhatsApp engine returned a malformed response for {Method} {Path}", method, path);
            return AppError.ServiceUnavailable(
                ErrorCodes.WhatsAppEngineUnavailable, "The WhatsApp engine returned an invalid response.");
        }
    }

    private async Task<Result<HttpResponseMessage>> SendAndReadRawAsync(
        HttpMethod method, string path, object? body, CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            using var request = new HttpRequestMessage(method, path);
            if (body is not null)
            {
                request.Content = JsonContent.Create(body);
            }

            response = await _http.SendAsync(request, ct);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            // A TaskCanceledException NOT caused by the caller's own token
            // is HttpClient's own timeout firing (Options.TimeoutSeconds) —
            // distinct from the caller cancelling the request themselves.
            _logger.LogWarning("WhatsApp engine request timed out: {Method} {Path}", method, path);
            return AppError.ServiceUnavailable(
                ErrorCodes.WhatsAppEngineUnavailable, "The WhatsApp engine did not respond in time.");
        }
        catch (HttpRequestException ex)
        {
            // Connection refused, DNS failure, etc. — never include ex or
            // the request URI's full details beyond the path in the
            // message returned to API consumers; that's logged here, not
            // surfaced in the AppError.
            _logger.LogWarning(ex, "WhatsApp engine request failed: {Method} {Path}", method, path);
            return AppError.ServiceUnavailable(
                ErrorCodes.WhatsAppEngineUnavailable, "The WhatsApp engine is unavailable.");
        }

        if (response.IsSuccessStatusCode)
        {
            return Result<HttpResponseMessage>.Success(response);
        }

        var statusCode = response.StatusCode;
        response.Dispose();

        // Never surface the engine's actual response body to API
        // consumers or logs (Step 10/20) — only its status code, which is
        // enough to classify the failure. The Go engine's writeEngineError
        // is what actually produces 404/409 for these two specific cases;
        // everything else (including any other 4xx it might someday
        // return, and all 5xx) stays WhatsAppEngineUnavailable.
        switch (statusCode)
        {
            case HttpStatusCode.NotFound:
                _logger.LogWarning(
                    "WhatsApp engine has no session for this instance ({Method} {Path})", method, path);
                return AppError.ServiceUnavailable(
                    ErrorCodes.EngineSessionNotFound,
                    "The WhatsApp engine has no active session for this instance. Reconnect the instance.");

            case HttpStatusCode.Conflict:
                _logger.LogWarning(
                    "WhatsApp engine reports the instance is not connected ({Method} {Path})", method, path);
                return AppError.Conflict(
                    ErrorCodes.EngineInstanceNotConnected, "The WhatsApp engine reports this instance is not connected.");

            default:
                _logger.LogWarning("WhatsApp engine returned {StatusCode} for {Method} {Path}", (int)statusCode, method, path);
                // 5xx and any other unexpected non-success status: treated
                // as transient/unavailable (worth retrying) except the one
                // case that's clearly a rejected request, not an engine
                // problem — a 4xx the two cases above didn't already
                // handle.
                return statusCode is >= HttpStatusCode.BadRequest and < HttpStatusCode.InternalServerError
                    ? AppError.BadRequest(ErrorCodes.EngineRequestRejected, "The WhatsApp engine rejected the request.")
                    : AppError.ServiceUnavailable(
                        ErrorCodes.WhatsAppEngineUnavailable, "The WhatsApp engine could not complete the request.");
        }
    }
}
