using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhatsAppGateway.Api.Extensions;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;

namespace WhatsAppGateway.Api.Controllers;

// [Authorize] here creates a real bootstrap gap — see the Phase 5 report:
// there is currently no way to create the very first API key without
// already holding a valid one. Protecting key management by default is the
// safer choice than leaving it open on the public internet, but this needs
// an explicit resolution (a seed script, a bootstrap CLI command, or an
// admin master-secret env var) before Phase 6 — not invented here.
//
// No GetAsync/ListAsync here: IApiKeyService deliberately doesn't expose
// them (see Phase 4 report) — returning ApiKey rows over HTTP would mean
// exposing KeyHash, which is unnecessary and a bad habit even if the hash
// itself isn't the secret.
[ApiController]
[Authorize]
[Route("api/v1/api-keys")]
public class ApiKeysController : ControllerBase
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
        (await _apiKeyService.CreateAsync(request, ct)).ToActionResult(201);

    /// <summary>Revokes an API key. Revoking an already-revoked key succeeds as a no-op.</summary>
    [HttpPost("{id:guid}/revoke")]
    [ProducesResponseType(typeof(bool), 200)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> Revoke(Guid id, CancellationToken ct) =>
        (await _apiKeyService.RevokeAsync(id, ct)).ToActionResult();
}
