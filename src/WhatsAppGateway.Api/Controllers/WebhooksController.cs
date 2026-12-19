using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhatsAppGateway.Api.Extensions;
using WhatsAppGateway.Api.Models;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;

namespace WhatsAppGateway.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/webhooks")]
public class WebhooksController : TenantController
{
    private readonly IWebhookService _webhookService;

    public WebhooksController(IWebhookService webhookService)
    {
        _webhookService = webhookService;
    }

    /// <summary>Registers a new webhook subscription.</summary>
    [HttpPost]
    [ProducesResponseType(typeof(WebhookDto), 201)]
    [ProducesResponseType(400)]
    public async Task<IActionResult> Register([FromBody] RegisterWebhookRequest request, CancellationToken ct) =>
        (await _webhookService.RegisterAsync(UserId, request, ct)).ToActionResult(201);

    /// <summary>Lists every registered webhook (active and inactive).</summary>
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<WebhookDto>), 200)]
    public async Task<IActionResult> List(CancellationToken ct) =>
        (await _webhookService.ListAsync(UserId, ct)).ToActionResult();

    /// <summary>Retrieves a single webhook by id.</summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(WebhookDto), 200)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct) =>
        (await _webhookService.GetAsync(UserId, id, ct)).ToActionResult();

    /// <summary>Enables or disables a webhook without deleting it.</summary>
    [HttpPatch("{id:guid}")]
    [ProducesResponseType(typeof(WebhookDto), 200)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> SetActive(Guid id, [FromBody] SetActiveRequest request, CancellationToken ct) =>
        (await _webhookService.SetActiveAsync(UserId, id, request.IsActive, ct)).ToActionResult();

    /// <summary>Deletes a webhook.</summary>
    [HttpDelete("{id:guid}")]
    [ProducesResponseType(204)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) =>
        (await _webhookService.DeleteAsync(UserId, id, ct)).ToActionResult(204);
}
