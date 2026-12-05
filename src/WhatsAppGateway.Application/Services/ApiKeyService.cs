using System.Security.Cryptography;
using System.Text;
using FluentValidation;
using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Application.Services;

public class ApiKeyService : IApiKeyService
{
    private const int PrefixLength = 12; // well under ApiKeyConfiguration's KeyPrefix max length of 20 (Phase 2)

    private readonly IApiKeyRepository _repository;
    private readonly IValidator<CreateApiKeyRequest> _createValidator;

    public ApiKeyService(IApiKeyRepository repository, IValidator<CreateApiKeyRequest> createValidator)
    {
        _repository = repository;
        _createValidator = createValidator;
    }

    public async Task<Result<CreateApiKeyResponse>> CreateAsync(CreateApiKeyRequest request, CancellationToken ct)
    {
        var validation = await _createValidator.ValidateAsync(request, ct);
        if (!validation.IsValid)
        {
            return AppError.BadRequest(ErrorCodes.ValidationFailed, validation.ToString());
        }

        var (plaintextKey, prefix, secret) = GenerateKeyMaterial();

        var apiKey = new ApiKey
        {
            Name = request.Name,
            KeyPrefix = prefix,
            KeyHash = Hash(secret),
            ExpiresAt = request.ExpiresAt
        };

        await _repository.AddAsync(apiKey, ct);

        // The only place the plaintext key ever appears — never logged,
        // never stored, never returned by any other method.
        return Result<CreateApiKeyResponse>.Success(
            new CreateApiKeyResponse(apiKey.Id, apiKey.Name, plaintextKey, apiKey.CreatedAt, apiKey.ExpiresAt));
    }

    public async Task<Result<bool>> RevokeAsync(Guid apiKeyId, CancellationToken ct)
    {
        var existing = await _repository.GetByIdAsync(apiKeyId, ct);
        if (existing is null)
        {
            return AppError.NotFound(ErrorCodes.ApiKeyNotFound, $"API key '{apiKeyId}' was not found.");
        }

        // Existence is already confirmed above, so a false here can only
        // mean "was already revoked" — a successful no-op, not a 404.
        var revokedJustNow = await _repository.RevokeAsync(apiKeyId, ct);
        return Result<bool>.Success(revokedJustNow);
    }

    public async Task<Result<Guid>> ValidateAsync(string presentedKey, CancellationToken ct)
    {
        var parts = presentedKey.Split('.', 2);
        if (parts.Length != 2)
        {
            return AppError.Unauthorized();
        }

        var (prefix, secret) = (parts[0], parts[1]);
        var candidates = await _repository.GetActiveByPrefixAsync(prefix, ct);
        var presentedHashBytes = Convert.FromHexString(Hash(secret));

        // GetActiveByPrefixAsync can legitimately return more than one
        // candidate (KeyPrefix isn't unique — see Phase 3 report), so every
        // candidate is hash-compared, not just the first. Constant-time
        // comparison guards against a timing attack on the hash match.
        foreach (var candidate in candidates)
        {
            var candidateHashBytes = Convert.FromHexString(candidate.KeyHash);
            if (CryptographicOperations.FixedTimeEquals(candidateHashBytes, presentedHashBytes))
            {
                return Result<Guid>.Success(candidate.Id);
            }
        }

        return AppError.Unauthorized();
    }

    private static (string PlaintextKey, string Prefix, string Secret) GenerateKeyMaterial()
    {
        // RandomToken strips non-alphanumeric base64 characters, which can
        // shorten the string unpredictably — requesting extra bytes here
        // guarantees at least PrefixLength characters remain even in the
        // unlikely case several get stripped, so the [..PrefixLength] slice
        // below can't go out of range.
        var prefix = RandomToken(16)[..PrefixLength];
        var secret = RandomToken(32);
        return ($"{prefix}.{secret}", prefix, secret);
    }

    private static string RandomToken(int byteCount) =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(byteCount))
            .Replace("+", "").Replace("/", "").Replace("=", "");

    private static string Hash(string secret) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
}
