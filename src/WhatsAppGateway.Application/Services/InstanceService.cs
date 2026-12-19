using FluentValidation;
using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Domain.Entities;
using WhatsAppGateway.Domain.Enums;

namespace WhatsAppGateway.Application.Services;

public class InstanceService : IInstanceService
{
    private readonly IInstanceRepository _repository;
    private readonly IWhatsAppEngine _engine;
    private readonly IValidator<CreateInstanceRequest> _createValidator;
    private readonly IWebhookService? _webhookService;

    // webhookService is optional (defaults to null, and every call site
    // below no-ops when it's null) purely so this constructor stays
    // backward compatible with every existing 3-argument call —
    // InstanceServiceTests' Mock-based tests weren't written to expect a
    // webhook dependency, and there's no reason those existing tests'
    // constructor calls need to change just because Phase 7 adds
    // instance.* webhook dispatch (Step 10) as an additional side effect,
    // not a change to any of InstanceService's existing behavior. Program.cs
    // registers the real IWebhookService, so production always has it.
    public InstanceService(
        IInstanceRepository repository,
        IWhatsAppEngine engine,
        IValidator<CreateInstanceRequest> createValidator,
        IWebhookService? webhookService = null)
    {
        _repository = repository;
        _engine = engine;
        _createValidator = createValidator;
        _webhookService = webhookService;
    }

    public async Task<Result<InstanceDto>> CreateAsync(Guid userId, CreateInstanceRequest request, CancellationToken ct)
    {
        var validation = await _createValidator.ValidateAsync(request, ct);
        if (!validation.IsValid)
        {
            return AppError.BadRequest(ErrorCodes.ValidationFailed, validation.ToString());
        }

        if (await _repository.ExistsByNameAsync(userId, request.Name, ct))
        {
            return AppError.Conflict(ErrorCodes.InstanceAlreadyExists,
                $"An instance named '{request.Name}' already exists.");
        }

        var instance = new Instance { UserId = userId, Name = request.Name };
        await _repository.AddAsync(userId, instance, ct);

        return Result<InstanceDto>.Success(ToDto(instance));
    }

    public async Task<Result<IReadOnlyList<InstanceDto>>> ListAsync(Guid userId, CancellationToken ct)
    {
        var instances = await _repository.GetAllAsync(userId, ct);
        return Result<IReadOnlyList<InstanceDto>>.Success(instances.Select(ToDto).ToList());
    }

    public async Task<Result<InstanceDto>> GetAsync(Guid userId, Guid instanceId, CancellationToken ct)
    {
        var instance = await _repository.GetByIdAsync(userId, instanceId, ct);
        return instance is null
            ? AppError.NotFound(ErrorCodes.InstanceNotFound, $"Instance '{instanceId}' was not found.")
            : Result<InstanceDto>.Success(ToDto(instance));
    }

    public async Task<Result<bool>> DeleteAsync(Guid userId, Guid instanceId, CancellationToken ct)
    {
        var deleted = await _repository.DeleteAsync(userId, instanceId, ct);
        return deleted
            ? Result<bool>.Success(true)
            : AppError.NotFound(ErrorCodes.InstanceNotFound, $"Instance '{instanceId}' was not found.");
    }

    // Connect/QR/Logout now genuinely call IWhatsAppEngine (Phase 6). None
    // of them update Instance.Status until the engine confirms the
    // operation — per Phase 6's Step 5, the database must never claim a
    // state the engine hasn't actually confirmed. On engine failure, the
    // instance is marked Error with the failure recorded in LastError,
    // rather than left silently unchanged, so GetStatusAsync reflects
    // reality either way.

    public async Task<Result<bool>> ConnectAsync(Guid userId, Guid instanceId, CancellationToken ct)
    {
        var instance = await _repository.GetByIdAsync(userId, instanceId, ct);
        if (instance is null)
        {
            return AppError.NotFound(ErrorCodes.InstanceNotFound, $"Instance '{instanceId}' was not found.");
        }

        // Idempotent on the engine side — safe to call every time rather
        // than tracking whether this instance was already created there.
        var created = await _engine.CreateInstanceAsync(instanceId, ct);
        if (!created.IsSuccess)
        {
            return await MarkErrorAsync(userId, instance, created.Error!.Message, ct);
        }

        var connected = await _engine.ConnectAsync(instanceId, ct);
        if (!connected.IsSuccess)
        {
            return await MarkErrorAsync(userId, instance, connected.Error!.Message, ct);
        }

        // Connecting, not Connected: the engine has started pairing, not
        // finished it — GetQrAsync/GetStatusAsync reflect the real
        // Connected transition once the engine reports it.
        instance.Status = InstanceStatus.Connecting;
        instance.LastError = null;
        await _repository.UpdateAsync(userId, instance, ct);

        return Result<bool>.Success(true);
    }

    public async Task<Result<QrDto>> GetQrAsync(Guid userId, Guid instanceId, CancellationToken ct)
    {
        var instance = await _repository.GetByIdAsync(userId, instanceId, ct);
        if (instance is null)
        {
            return AppError.NotFound(ErrorCodes.InstanceNotFound, $"Instance '{instanceId}' was not found.");
        }

        var qr = await _engine.GetQrAsync(instanceId, ct);
        if (!qr.IsSuccess)
        {
            return qr.Error!;
        }

        // The real engine issues QR codes asynchronously after connect (and
        // has none at all once paired), so "no QR right now" is a normal
        // answer, not an engine failure. Only a code the engine actually
        // reports as ready moves the instance to QrRequired; otherwise the
        // stored status is left alone (overwriting a Connected instance here
        // would block its sends until the next status sync).
        if (!qr.Value!.Ready || string.IsNullOrEmpty(qr.Value.QrCode))
        {
            return AppError.Conflict(ErrorCodes.QrNotAvailable,
                "No QR code is available right now. If you just called connect, retry in a few seconds; " +
                "if the instance is already paired, check its status instead.");
        }

        if (instance.Status != InstanceStatus.QrRequired)
        {
            instance.Status = InstanceStatus.QrRequired;
            await _repository.UpdateAsync(userId, instance, ct);
        }

        return Result<QrDto>.Success(new QrDto(qr.Value.QrCode, qr.Value.ExpiresAt, qr.Value.QrImage));
    }

    public async Task<Result<bool>> LogoutAsync(Guid userId, Guid instanceId, CancellationToken ct)
    {
        var instance = await _repository.GetByIdAsync(userId, instanceId, ct);
        if (instance is null)
        {
            return AppError.NotFound(ErrorCodes.InstanceNotFound, $"Instance '{instanceId}' was not found.");
        }

        var logout = await _engine.LogoutAsync(instanceId, ct);
        if (!logout.IsSuccess)
        {
            return logout.Error!;
        }

        instance.Status = InstanceStatus.LoggedOut;
        instance.LastDisconnectedAt = DateTime.UtcNow;
        await _repository.UpdateAsync(userId, instance, ct);
        await DispatchInstanceEventAsync(userId, "instance.logged_out", instance, ct);

        return Result<bool>.Success(true);
    }

    public async Task<Result<InstanceStatusDto>> GetStatusAsync(Guid userId, Guid instanceId, CancellationToken ct)
    {
        var instance = await _repository.GetByIdAsync(userId, instanceId, ct);
        if (instance is null)
        {
            return AppError.NotFound(ErrorCodes.InstanceNotFound, $"Instance '{instanceId}' was not found.");
        }

        // Pulls and syncs from the engine on every read, rather than
        // trusting a possibly-stale database value. This engine has no real
        // background event source to push state changes from (see the Go
        // engine's manager.go doc comment — it's simulated, synchronous, no
        // asynchronous WhatsApp events actually occur) so pull-on-read is
        // the honest mechanism for this phase; a push-based event callback
        // (Step 9/10) would only be meaningful once a real, asynchronously-
        // updating engine exists behind IWhatsAppEngine — noted as a Phase
        // 7+ item, not built here against a source that can't produce it.
        var liveStatus = await _engine.GetStatusAsync(instanceId, ct);
        if (liveStatus.IsSuccess && Enum.TryParse<InstanceStatus>(liveStatus.Value!.Status, out var parsedStatus))
        {
            if (instance.Status != parsedStatus || instance.PhoneNumber != liveStatus.Value.PhoneNumber)
            {
                var previousStatus = instance.Status;
                instance.Status = parsedStatus;
                instance.PhoneNumber = liveStatus.Value.PhoneNumber;
                if (parsedStatus == InstanceStatus.Connected)
                {
                    instance.LastConnectedAt = DateTime.UtcNow;
                }

                await _repository.UpdateAsync(userId, instance, ct);

                // Step 10 — dispatch only on an actual status *transition*
                // detected by this sync, not on every poll: GetStatusAsync
                // is called far more often than the instance's real status
                // actually changes (every status-read request hits this
                // method), so gating on previousStatus != parsedStatus is
                // what keeps this from spamming a webhook subscriber once
                // per read instead of once per real event.
                if (previousStatus != parsedStatus)
                {
                    var eventType = parsedStatus switch
                    {
                        InstanceStatus.Connected => "instance.connected",
                        InstanceStatus.Error => "instance.error",
                        InstanceStatus.Disconnected => "instance.disconnected",
                        _ => null
                    };
                    if (eventType is not null)
                    {
                        await DispatchInstanceEventAsync(userId, eventType, instance, ct);
                    }
                }
            }
        }
        // Phase 8, Step 7 — a confirmed EngineSessionNotFound (the engine's
        // own 404 — see WhatsMeowEngineClient's Step 10 mapping) means the
        // engine genuinely has no memory of this instance right now, most
        // commonly because it restarted and lost all in-memory session
        // state (see the Go engine's manager.go doc comment — it holds
        // sessions in memory only). That's different from every other
        // engine-call failure below (timeout, connection refused, 5xx),
        // which stay silently ignored here precisely because they're
        // transient blips that shouldn't overwrite a DB status that's
        // probably still accurate. A confirmed "no session" is not a
        // blip — leaving the DB saying Connected forever after this would
        // be exactly the stale-state problem Step 7 calls out
        // ("instance marked Connected while engine session is gone"), so
        // it's corrected to Disconnected here rather than left stale.
        // Scoped to statuses where an active/pending session would
        // otherwise be implied — Created (never connected), LoggedOut and
        // Disconnected (already reflect no session) are left alone; there's
        // nothing to correct there.
        else if (!liveStatus.IsSuccess && liveStatus.Error!.Code == ErrorCodes.EngineSessionNotFound
            && instance.Status is InstanceStatus.Connected or InstanceStatus.Connecting
                or InstanceStatus.QrRequired or InstanceStatus.Error)
        {
            instance.Status = InstanceStatus.Disconnected;
            instance.LastDisconnectedAt = DateTime.UtcNow;
            await _repository.UpdateAsync(userId, instance, ct);
            await DispatchInstanceEventAsync(userId, "instance.disconnected", instance, ct);
        }
        // Any other engine-call failure here (timeout, connection refused,
        // 5xx/WhatsAppEngineUnavailable) still leaves the database exactly
        // as it was — a live-sync failure shouldn't turn a status *read*
        // into a 503, and a merely transient blip is not evidence the
        // session is actually gone; ConnectAsync/GetQrAsync/LogoutAsync
        // remain where a genuine engine failure is reported as such.

        return Result<InstanceStatusDto>.Success(new InstanceStatusDto(
            instance.Id, instance.Status.ToString(), instance.PhoneNumber, instance.LastConnectedAt));
    }

    private async Task<Result<bool>> MarkErrorAsync(
        Guid userId, Instance instance, string errorMessage, CancellationToken ct)
    {
        instance.Status = InstanceStatus.Error;
        instance.LastError = errorMessage;
        await _repository.UpdateAsync(userId, instance, ct);
        await DispatchInstanceEventAsync(userId, "instance.error", instance, ct);
        return AppError.ServiceUnavailable(ErrorCodes.WhatsAppEngineUnavailable, errorMessage);
    }

    // No-ops when _webhookService is null (see the constructor's doc
    // comment) — DispatchEventAsync itself only ever creates durable
    // WebhookDelivery rows (Step 8/9); it never performs the outbound HTTP
    // call itself, so this can't turn an instance-lifecycle operation into
    // one that's slow or fails because of a subscriber's endpoint.
    private Task DispatchInstanceEventAsync(Guid userId, string eventType, Instance instance, CancellationToken ct) =>
        _webhookService?.DispatchEventAsync(
            userId,
            eventType,
            instance.Id.ToString(),
            new
            {
                instanceId = instance.Id,
                name = instance.Name,
                status = instance.Status.ToString(),
                phoneNumber = instance.PhoneNumber,
                lastError = instance.LastError
            },
            ct) ?? Task.CompletedTask;

    private static InstanceDto ToDto(Instance i) => new(
        i.Id, i.Name, i.PhoneNumber, i.Status.ToString(), i.CreatedAt, i.UpdatedAt, i.LastConnectedAt, i.LastError);
}
