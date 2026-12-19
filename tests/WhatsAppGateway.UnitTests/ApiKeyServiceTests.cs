using FluentAssertions;
using Moq;
using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Application.Services;
using WhatsAppGateway.Application.Validators;
using WhatsAppGateway.Domain.Entities;
using Xunit;

namespace WhatsAppGateway.UnitTests;

public class ApiKeyServiceTests
{
    private readonly Mock<IApiKeyRepository> _repository = new();
    private readonly ApiKeyService _service;

    public ApiKeyServiceTests()
    {
        _service = new ApiKeyService(_repository.Object, new CreateApiKeyRequestValidator());
    }

    [Fact]
    public async Task CreateAsync_returns_a_plaintext_key_that_is_never_the_stored_hash()
    {
        ApiKey? persisted = null;
        _repository.Setup(r => r.AddAsync(Guid.Empty, It.IsAny<ApiKey>(), It.IsAny<CancellationToken>()))
            .Callback<Guid, ApiKey, CancellationToken>((_, k, _) => persisted = k)
            .Returns(Task.CompletedTask);

        var result = await _service.CreateAsync(Guid.Empty, new CreateApiKeyRequest("ci-server", null), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.PlaintextKey.Should().NotBeNullOrWhiteSpace();
        persisted.Should().NotBeNull();
        persisted!.KeyHash.Should().NotBe(result.Value.PlaintextKey); // never store the plaintext itself
        result.Value.PlaintextKey.Should().StartWith(persisted.KeyPrefix + ".");
    }

    [Fact]
    public async Task CreateAsync_rejects_an_expiry_date_in_the_past()
    {
        var result = await _service.CreateAsync(Guid.Empty,
            new CreateApiKeyRequest("ci-server", DateTime.UtcNow.AddDays(-1)), default);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be(ErrorCodes.ValidationFailed);
        _repository.Verify(r => r.AddAsync(Guid.Empty, It.IsAny<ApiKey>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ValidateAsync_accepts_a_key_whose_hash_matches_an_active_candidate()
    {
        // Create through the real service so the persisted ApiKey's KeyHash
        // is genuinely derived the same way, then feed that same entity
        // back as the repository's lookup result — a true round-trip
        // rather than asserting against a hand-computed hash.
        ApiKey? persisted = null;
        _repository.Setup(r => r.AddAsync(Guid.Empty, It.IsAny<ApiKey>(), It.IsAny<CancellationToken>()))
            .Callback<Guid, ApiKey, CancellationToken>((_, k, _) => persisted = k)
            .Returns(Task.CompletedTask);
        var created = await _service.CreateAsync(Guid.Empty, new CreateApiKeyRequest("ci-server", null), default);

        Assert.NotNull(persisted);
        _repository.Setup(r => r.GetActiveByPrefixAsync(persisted.KeyPrefix, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ApiKey> { persisted });

        var result = await _service.ValidateAsync(created.Value!.PlaintextKey, default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.ApiKeyId.Should().Be(persisted.Id);
    }

    [Fact]
    public async Task ValidateAsync_rejects_a_key_with_no_matching_candidate()
    {
        _repository.Setup(r => r.GetActiveByPrefixAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ApiKey>());

        var result = await _service.ValidateAsync("someprefix.somesecret", default);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be(ErrorCodes.Unauthorized);
    }

    [Fact]
    public async Task ValidateAsync_rejects_a_malformed_key_without_querying_the_repository()
    {
        var result = await _service.ValidateAsync("not-a-valid-key-format", default);

        result.IsSuccess.Should().BeFalse();
        _repository.Verify(r => r.GetActiveByPrefixAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task RevokeAsync_returns_not_found_when_the_key_does_not_exist()
    {
        _repository.Setup(r => r.GetByIdAsync(Guid.Empty, It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync((ApiKey?)null);

        var result = await _service.RevokeAsync(Guid.Empty, Guid.NewGuid(), default);

        result.Error!.Code.Should().Be(ErrorCodes.ApiKeyNotFound);
        _repository.Verify(r => r.RevokeAsync(Guid.Empty, It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task RevokeAsync_succeeds_as_a_no_op_when_the_key_was_already_revoked()
    {
        var key = new ApiKey { Name = "x", KeyPrefix = "p", KeyHash = "h", RevokedAt = DateTime.UtcNow };
        _repository.Setup(r => r.GetByIdAsync(Guid.Empty, key.Id, It.IsAny<CancellationToken>())).ReturnsAsync(key);
        _repository.Setup(r => r.RevokeAsync(Guid.Empty, key.Id, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var result = await _service.RevokeAsync(Guid.Empty, key.Id, default);

        result.IsSuccess.Should().BeTrue(); // not an error — 404 is reserved for "doesn't exist"
        result.Value.Should().BeFalse();
    }
}
