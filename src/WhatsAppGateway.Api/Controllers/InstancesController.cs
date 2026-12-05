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
public class InstancesController : ControllerBase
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
        (await _instanceService.CreateAsync(request, ct)).ToActionResult(201);

    /// <summary>Lists every instance.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<InstanceDto>), 200)]
    public async Task<IActionResult> List(CancellationToken ct) =>
        (await _instanceService.ListAsync(ct)).ToActionResult();

    /// <summary>Retrieves a single instance by id.</summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(InstanceDto), 200)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct) =>
        (await _instanceService.GetAsync(id, ct)).ToActionResult();

    /// <summary>Deletes an instance.</summary>
    [HttpDelete("{id:guid}")]
    [ProducesResponseType(204)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) =>
        (await _instanceService.DeleteAsync(id, ct)).ToActionResult(204);

    /// <summary>
    /// Starts pairing this instance with WhatsApp. Currently returns 503 —
    /// the WhatsApp engine integration is Phase 6 — but this still confirms
    /// the instance itself exists first.
    /// </summary>
    [HttpPost("{id:guid}/connect")]
    [ProducesResponseType(200)]
    [ProducesResponseType(404)]
    [ProducesResponseType(503)]
    public async Task<IActionResult> Connect(Guid id, CancellationToken ct) =>
        (await _instanceService.ConnectAsync(id, ct)).ToActionResult();

    /// <summary>Retrieves the current pairing QR code. Returns 503 until Phase 6.</summary>
    [HttpGet("{id:guid}/qr")]
    [ProducesResponseType(typeof(QrDto), 200)]
    [ProducesResponseType(404)]
    [ProducesResponseType(503)]
    public async Task<IActionResult> GetQr(Guid id, CancellationToken ct) =>
        (await _instanceService.GetQrAsync(id, ct)).ToActionResult();

    /// <summary>Logs the instance out of WhatsApp. Returns 503 until Phase 6.</summary>
    [HttpPost("{id:guid}/logout")]
    [ProducesResponseType(200)]
    [ProducesResponseType(404)]
    [ProducesResponseType(503)]
    public async Task<IActionResult> Logout(Guid id, CancellationToken ct) =>
        (await _instanceService.LogoutAsync(id, ct)).ToActionResult();

    /// <summary>Returns the instance's current connection status — reads from the database, no engine call needed.</summary>
    [HttpGet("{id:guid}/status")]
    [ProducesResponseType(typeof(InstanceStatusDto), 200)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> GetStatus(Guid id, CancellationToken ct) =>
        (await _instanceService.GetStatusAsync(id, ct)).ToActionResult();
}
