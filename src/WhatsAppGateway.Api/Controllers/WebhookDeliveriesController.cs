using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhatsAppGateway.Api.Extensions;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;

namespace WhatsAppGateway.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/webhook-deliveries")]
public class WebhookDeliveriesController : TenantController
{
    private readonly IWebhookDeliveryService _deliveryService;

    public WebhookDeliveriesController(IWebhookDeliveryService deliveryService)
    {
        _deliveryService = deliveryService;
    }

    /// <summary>Retrieves a single webhook delivery attempt by id.</summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(WebhookDeliveryDto), 200)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct) =>
        (await _deliveryService.GetAsync(UserId, id, ct)).ToActionResult();

    /// <summary>Lists deliveries that are currently due for a retry attempt.</summary>
    [HttpGet("retryable")]
    [ProducesResponseType(typeof(IReadOnlyList<WebhookDeliveryDto>), 200)]
    public async Task<IActionResult> ListRetryable([FromQuery] int take = 50, CancellationToken ct = default) =>
        (await _deliveryService.GetRetryableAsync(UserId, Math.Clamp(take, 1, 200), ct)).ToActionResult();
}
