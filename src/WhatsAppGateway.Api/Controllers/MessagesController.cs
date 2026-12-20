using Microsoft.AspNetCore.RateLimiting;
using WhatsAppGateway.Api.Middleware;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhatsAppGateway.Api.Extensions;
using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;

namespace WhatsAppGateway.Api.Controllers;

[ApiController]
[Authorize]
[InstanceKeyScope]
[Route("api/v1")]
public class MessagesController : TenantController
{
    private readonly IMessageService _messageService;

    public MessagesController(IMessageService messageService)
    {
        _messageService = messageService;
    }

    /// <summary>Sends text immediately or queues it for the requested delivery time.</summary>
    [HttpPost("instances/{instanceId:guid}/messages/text")]
    [EnableRateLimiting(GatewayRateLimiting.SendMessage)]
    [ProducesResponseType(typeof(SendMessageResponse), 201)]
    [ProducesResponseType(400)] // invalid request
    [ProducesResponseType(404)] // instance not found
    public async Task<IActionResult> SendText(Guid instanceId, [FromBody] SendTextRequest request, CancellationToken ct) =>
        (await _messageService.SendTextAsync(UserId, instanceId, request, ct)).ToActionResult(201);

    /// <summary>Accepts a media (image) message for sending. See SendText for status semantics.</summary>
    [HttpPost("instances/{instanceId:guid}/messages/media")]
    [EnableRateLimiting(GatewayRateLimiting.SendMessage)]
    [ProducesResponseType(typeof(SendMessageResponse), 201)]
    [ProducesResponseType(400)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> SendMedia(Guid instanceId, [FromBody] SendMediaRequest request, CancellationToken ct) =>
        (await _messageService.SendMediaAsync(UserId, instanceId, request, ct)).ToActionResult(201);

    /// <summary>Accepts a document message for sending. See SendText for status semantics.</summary>
    [HttpPost("instances/{instanceId:guid}/messages/document")]
    [EnableRateLimiting(GatewayRateLimiting.SendMessage)]
    [ProducesResponseType(typeof(SendMessageResponse), 201)]
    [ProducesResponseType(400)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> SendDocument(Guid instanceId, [FromBody] SendMediaRequest request, CancellationToken ct) =>
        (await _messageService.SendDocumentAsync(UserId, instanceId, request, ct)).ToActionResult(201);

    /// <summary>Lists messages for an instance, most recent first.</summary>
    [HttpGet("instances/{instanceId:guid}/messages")]
    [ProducesResponseType(typeof(IReadOnlyList<MessageDto>), 200)]
    public async Task<IActionResult> ListByInstance(
        Guid instanceId, [FromQuery] int skip = 0, [FromQuery] int take = 50, CancellationToken ct = default) =>
        (await _messageService.GetByInstanceAsync(UserId, instanceId, Math.Max(0, skip), Math.Clamp(take, 1, 200), ct)).ToActionResult();

    /// <summary>Retrieves a single message by id.</summary>
    [HttpGet("messages/{messageId:guid}")]
    [ProducesResponseType(typeof(MessageDto), 200)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> Get(Guid messageId, CancellationToken ct) =>
        (await _messageService.GetAsync(UserId, messageId, ct)).ToActionResult();

    [HttpGet("instances/{instanceId:guid}/messages/{messageId:guid}")]
    public async Task<IActionResult> GetForInstance(Guid instanceId, Guid messageId, CancellationToken ct)
    {
        var result = await _messageService.GetAsync(UserId, messageId, ct);
        if (result.IsSuccess && result.Value!.InstanceId != instanceId)
        {
            return Result<MessageDto>.Failure(
                AppError.NotFound(ErrorCodes.MessageNotFound, "Message was not found.")).ToActionResult();
        }
        return result.ToActionResult();
    }
}
