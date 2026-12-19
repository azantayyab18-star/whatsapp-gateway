using FluentAssertions;
using Moq;
using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Application.Services;
using WhatsAppGateway.Application.Validators;
using WhatsAppGateway.Domain.Entities;
using Xunit;

namespace WhatsAppGateway.UnitTests;

public class WebhookServiceTests
{
    private readonly Mock<IWebhookRepository> _webhooks = new();
    private readonly Mock<IWebhookDeliveryRepository> _deliveries = new();
    private readonly Mock<IWebhookSecretProtector> _secretProtector = new();
    private readonly WebhookService _service;

    public WebhookServiceTests()
    {
        // Deterministic stand-in for AES-GCM (never round-trips through
        // real crypto in a unit test) — just has to (a) never equal the
        // plaintext secret and (b) be reversible, matching the real
        // protector's contract closely enough for RegisterAsync's own
        // logic (which never calls Unprotect itself) to be exercised.
        _secretProtector.Setup(p => p.Protect(It.IsAny<string>()))
            .Returns((string s) => $"protected:{s}");

        _service = new WebhookService(
            _webhooks.Object, _deliveries.Object, new RegisterWebhookRequestValidator(), _secretProtector.Object);
    }

    private static RegisterWebhookRequest ValidRequest() => new(
        "https://bimbo.example.com/webhook", new[] { "message.received" }, "a-secret-at-least-16-chars");

    [Fact]
    public async Task RegisterAsync_persists_a_webhook_and_never_stores_the_plaintext_secret()
    {
        var result = await _service.RegisterAsync(Guid.Empty, ValidRequest(), default);

        result.IsSuccess.Should().BeTrue();
        _webhooks.Verify(r => r.AddAsync(Guid.Empty,
            It.Is<Webhook>(w => w.Url == "https://bimbo.example.com/webhook"
                                 && w.SecretHash != "a-secret-at-least-16-chars"
                                 && w.IsActive),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RegisterAsync_rejects_a_non_https_url()
    {
        var result = await _service.RegisterAsync(Guid.Empty,
            new RegisterWebhookRequest("http://insecure.example.com", new[] { "message.received" }, "a-secret-at-least-16-chars"),
            default);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be(ErrorCodes.ValidationFailed);
        _webhooks.Verify(r => r.AddAsync(Guid.Empty, It.IsAny<Webhook>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetAsync_returns_not_found_for_a_missing_webhook()
    {
        _webhooks.Setup(r => r.GetByIdAsync(Guid.Empty, It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync((Webhook?)null);

        var result = await _service.GetAsync(Guid.Empty, Guid.NewGuid(), default);

        result.Error!.Code.Should().Be(ErrorCodes.WebhookNotFound);
    }

    [Fact]
    public async Task SetActiveAsync_disables_an_existing_webhook()
    {
        var webhook = new Webhook { Url = "https://x.example.com", Events = "message.received", SecretHash = "h", IsActive = true };
        _webhooks.Setup(r => r.GetByIdAsync(Guid.Empty, webhook.Id, It.IsAny<CancellationToken>())).ReturnsAsync(webhook);

        var result = await _service.SetActiveAsync(Guid.Empty, webhook.Id, false, default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.IsActive.Should().BeFalse();
        _webhooks.Verify(r => r.UpdateAsync(Guid.Empty, It.Is<Webhook>(w => !w.IsActive), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task DeleteAsync_translates_repository_false_into_not_found()
    {
        _webhooks.Setup(r => r.DeleteAsync(Guid.Empty, It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var result = await _service.DeleteAsync(Guid.Empty, Guid.NewGuid(), default);

        result.Error!.Code.Should().Be(ErrorCodes.WebhookNotFound);
    }

    [Fact]
    public async Task DispatchEventAsync_creates_a_delivery_only_for_active_subscribed_webhooks()
    {
        var subscribedActive = new Webhook { Url = "https://a.example.com", Events = "message.received,message.sent", SecretHash = "h", IsActive = true };
        var unsubscribedActive = new Webhook { Url = "https://b.example.com", Events = "instance.error", SecretHash = "h", IsActive = true };
        _webhooks.Setup(r => r.GetActiveAsync(Guid.Empty, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Webhook> { subscribedActive, unsubscribedActive });

        await _service.DispatchEventAsync(Guid.Empty, "message.received", "bimbo", new { orderId = 1 }, default);

        _deliveries.Verify(r => r.AddAsync(Guid.Empty,
            It.Is<WebhookDelivery>(d => d.WebhookId == subscribedActive.Id && !d.Success),
            It.IsAny<CancellationToken>()), Times.Once);
        _deliveries.Verify(r => r.AddAsync(Guid.Empty,
            It.Is<WebhookDelivery>(d => d.WebhookId == unsubscribedActive.Id),
            It.IsAny<CancellationToken>()), Times.Never);
    }
}
