using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;

namespace WhatsAppGateway.Application.Interfaces;

public interface IInstanceService
{
    Task<Result<InstanceDto>> CreateAsync(CreateInstanceRequest request, CancellationToken ct);
    Task<Result<IReadOnlyList<InstanceDto>>> ListAsync(CancellationToken ct);
    Task<Result<InstanceDto>> GetAsync(Guid instanceId, CancellationToken ct);
    Task<Result<bool>> DeleteAsync(Guid instanceId, CancellationToken ct);

    Task<Result<bool>> ConnectAsync(Guid instanceId, CancellationToken ct);
    Task<Result<QrDto>> GetQrAsync(Guid instanceId, CancellationToken ct);
    Task<Result<bool>> LogoutAsync(Guid instanceId, CancellationToken ct);
    Task<Result<InstanceStatusDto>> GetStatusAsync(Guid instanceId, CancellationToken ct);
}
