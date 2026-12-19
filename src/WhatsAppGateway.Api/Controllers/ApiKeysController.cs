using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhatsAppGateway.Api.Extensions;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;

namespace WhatsAppGateway.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/api-keys")]
public class ApiKeysController : TenantController
{
    private readonly IApiKeyService _apiKeyService;

    public ApiKeysController(IApiKeyService apiKeyService)
    {
        _apiKeyService = apiKeyService;
    }

    /// <summary>
    /// Creates a new API key. The plaintext key is returned exactly once,
    /// in this response — it is never shown or logged again afterward.
    /// </summary>
    [HttpPost]
    [ProducesResponseType(typeof(CreateApiKeyResponse), 201)]
    [ProducesResponseType(400)]
    public async Task<IActionResult> Create([FromBody] CreateApiKeyRequest request, CancellationToken ct) =>
        (await _apiKeyService.CreateAsync(UserId, request, ct)).ToActionResult(201);

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) =>
        (await _apiKeyService.ListAsync(UserId, ct)).ToActionResult();

    /// <summary>Revokes an API key. Revoking an already-revoked key succeeds as a no-op.</summary>
    [HttpPost("{id:guid}/revoke")]
    [ProducesResponseType(typeof(bool), 200)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> Revoke(Guid id, CancellationToken ct) =>
        (await _apiKeyService.RevokeAsync(UserId, id, ct)).ToActionResult();
}
