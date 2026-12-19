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
    private readonly IWebhookService _webhookService;

    public InstanceService(
        IInstanceRepository repository,
        IWhatsAppEngine engine,
        IValidator<CreateInstanceRequest> createValidator,
        IWebhookService webhookService)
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

        var instance = new Instance { UserId = userId, Name = request.Name };
        var result = await _repository.CreateWithinLimitAsync(userId, instance, ct);
        return result.IsSuccess ? Result<InstanceDto>.Success(ToDto(instance)) : result.Error!;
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

    private Task DispatchInstanceEventAsync(Guid userId, string eventType, Instance instance, CancellationToken ct) =>
        _webhookService.DispatchEventAsync(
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
            ct);

    private static InstanceDto ToDto(Instance i) => new(
        i.Id, i.Name, i.PhoneNumber, i.Status.ToString(), i.CreatedAt, i.UpdatedAt, i.LastConnectedAt, i.LastError);
}
