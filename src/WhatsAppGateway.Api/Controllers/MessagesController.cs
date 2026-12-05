using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhatsAppGateway.Api.Extensions;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;

namespace WhatsAppGateway.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1")]
public class MessagesController : ControllerBase
{
    private readonly IMessageService _messageService;

    public MessagesController(IMessageService messageService)
    {
        _messageService = messageService;
    }

    /// <summary>
    /// Accepts a text message for sending. Validates the request and the
    /// instance's connection state, then persists it as Pending — actual
    /// WhatsApp transport is Phase 6.
    /// </summary>
    [HttpPost("instances/{instanceId:guid}/messages/text")]
    [ProducesResponseType(typeof(SendMessageResponse), 201)]
    [ProducesResponseType(400)] // invalid request
    [ProducesResponseType(404)] // instance not found
    public async Task<IActionResult> SendText(Guid instanceId, [FromBody] SendTextRequest request, CancellationToken ct) =>
        (await _messageService.SendTextAsync(instanceId, request, ct)).ToActionResult(201);

    /// <summary>Accepts a media (image) message for sending. See SendText for status semantics.</summary>
    [HttpPost("instances/{instanceId:guid}/messages/media")]
    [ProducesResponseType(typeof(SendMessageResponse), 201)]
    [ProducesResponseType(400)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> SendMedia(Guid instanceId, [FromBody] SendMediaRequest request, CancellationToken ct) =>
        (await _messageService.SendMediaAsync(instanceId, request, ct)).ToActionResult(201);

    /// <summary>Accepts a document message for sending. See SendText for status semantics.</summary>
    [HttpPost("instances/{instanceId:guid}/messages/document")]
    [ProducesResponseType(typeof(SendMessageResponse), 201)]
    [ProducesResponseType(400)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> SendDocument(Guid instanceId, [FromBody] SendMediaRequest request, CancellationToken ct) =>
        (await _messageService.SendDocumentAsync(instanceId, request, ct)).ToActionResult(201);

    /// <summary>Lists messages for an instance, most recent first.</summary>
    [HttpGet("instances/{instanceId:guid}/messages")]
    [ProducesResponseType(typeof(IReadOnlyList<MessageDto>), 200)]
    public async Task<IActionResult> ListByInstance(
        Guid instanceId, [FromQuery] int skip = 0, [FromQuery] int take = 50, CancellationToken ct = default) =>
        (await _messageService.GetByInstanceAsync(instanceId, skip, take, ct)).ToActionResult();

    /// <summary>Retrieves a single message by id.</summary>
    [HttpGet("messages/{messageId:guid}")]
    [ProducesResponseType(typeof(MessageDto), 200)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> Get(Guid messageId, CancellationToken ct) =>
        (await _messageService.GetAsync(messageId, ct)).ToActionResult();
}
