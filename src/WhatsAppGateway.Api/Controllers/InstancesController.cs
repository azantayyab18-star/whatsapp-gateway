using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhatsAppGateway.Api.Extensions;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;

namespace WhatsAppGateway.Api.Controllers;

// Thin by design: every method just validates via the framework's model
// binding, calls the Application service, and translates Result<T> to HTTP.
// No business logic, no direct repository/DbContext access — see
// InstanceService (Application layer) for everything that actually decides
// outcomes.
[ApiController]
[Authorize]
[Route("api/v1/instances")]
public class InstancesController : TenantController
{
    private readonly IInstanceService _instanceService;

    public InstancesController(IInstanceService instanceService)
    {
        _instanceService = instanceService;
    }

    /// <summary>Creates a new WhatsApp gateway instance.</summary>
    [HttpPost]
    [ProducesResponseType(typeof(InstanceDto), 201)]
    [ProducesResponseType(400)] // validation failed
    [ProducesResponseType(409)] // name already exists
    public async Task<IActionResult> Create([FromBody] CreateInstanceRequest request, CancellationToken ct) =>
        (await _instanceService.CreateAsync(UserId, request, ct)).ToActionResult(201);

    /// <summary>Lists the current user's instances.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<InstanceDto>), 200)]
    public async Task<IActionResult> List(CancellationToken ct) =>
        (await _instanceService.ListAsync(UserId, ct)).ToActionResult();

    /// <summary>Retrieves a single instance by id.</summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(InstanceDto), 200)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct) =>
        (await _instanceService.GetAsync(UserId, id, ct)).ToActionResult();

    /// <summary>Deletes an instance.</summary>
    [HttpDelete("{id:guid}")]
    [ProducesResponseType(204)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) =>
        (await _instanceService.DeleteAsync(UserId, id, ct)).ToActionResult(204);

    /// <summary>Starts pairing the current user's instance with WhatsApp.</summary>
    [HttpPost("{id:guid}/connect")]
    [ProducesResponseType(200)]
    [ProducesResponseType(404)]
    [ProducesResponseType(503)]
    public async Task<IActionResult> Connect(Guid id, CancellationToken ct) =>
        (await _instanceService.ConnectAsync(UserId, id, ct)).ToActionResult();

    /// <summary>Retrieves the current pairing QR code.</summary>
    [HttpGet("{id:guid}/qr")]
    [ProducesResponseType(typeof(QrDto), 200)]
    [ProducesResponseType(404)]
    [ProducesResponseType(503)]
    public async Task<IActionResult> GetQr(Guid id, CancellationToken ct) =>
        (await _instanceService.GetQrAsync(UserId, id, ct)).ToActionResult();

    /// <summary>Logs the instance out of WhatsApp.</summary>
    [HttpPost("{id:guid}/logout")]
    [ProducesResponseType(200)]
    [ProducesResponseType(404)]
    [ProducesResponseType(503)]
    public async Task<IActionResult> Logout(Guid id, CancellationToken ct) =>
        (await _instanceService.LogoutAsync(UserId, id, ct)).ToActionResult();

    /// <summary>Synchronizes the current connection status with the engine.</summary>
    [HttpGet("{id:guid}/status")]
    [ProducesResponseType(typeof(InstanceStatusDto), 200)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> GetStatus(Guid id, CancellationToken ct) =>
        (await _instanceService.GetStatusAsync(UserId, id, ct)).ToActionResult();
}
