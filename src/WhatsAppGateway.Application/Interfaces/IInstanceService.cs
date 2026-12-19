using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;

namespace WhatsAppGateway.Application.Interfaces;

public interface IInstanceService
{
    Task<Result<InstanceDto>> CreateAsync(Guid userId, CreateInstanceRequest request, CancellationToken ct);
    Task<Result<IReadOnlyList<InstanceDto>>> ListAsync(Guid userId, CancellationToken ct);
    Task<Result<InstanceDto>> GetAsync(Guid userId, Guid instanceId, CancellationToken ct);
    Task<Result<bool>> DeleteAsync(Guid userId, Guid instanceId, CancellationToken ct);
    Task<Result<bool>> ConnectAsync(Guid userId, Guid instanceId, CancellationToken ct);
    Task<Result<QrDto>> GetQrAsync(Guid userId, Guid instanceId, CancellationToken ct);
    Task<Result<bool>> LogoutAsync(Guid userId, Guid instanceId, CancellationToken ct);
    Task<Result<InstanceStatusDto>> GetStatusAsync(Guid userId, Guid instanceId, CancellationToken ct);
}
