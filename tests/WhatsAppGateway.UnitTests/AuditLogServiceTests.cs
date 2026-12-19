using FluentAssertions;
using Moq;
using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Application.Services;
using WhatsAppGateway.Domain.Entities;
using Xunit;

namespace WhatsAppGateway.UnitTests;

public class AuditLogServiceTests
{
    private readonly Mock<IAuditLogRepository> _repository = new();
    private readonly AuditLogService _service;

    public AuditLogServiceTests()
    {
        _service = new AuditLogService(_repository.Object);
    }

    [Fact]
    public async Task RecordAsync_persists_the_entry()
    {
        var result = await _service.RecordAsync(Guid.Empty,
            new RecordAuditEntryRequest("instance.created", "api-key:ci", "name=bimbo"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Action.Should().Be("instance.created");
        _repository.Verify(r => r.AddAsync(Guid.Empty,
            It.Is<AuditLog>(a => a.Action == "instance.created" && a.Actor == "api-key:ci"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RecordAsync_rejects_an_empty_action_without_touching_the_repository()
    {
        var result = await _service.RecordAsync(Guid.Empty, new RecordAuditEntryRequest("", null, null), default);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be(ErrorCodes.ValidationFailed);
        _repository.Verify(r => r.AddAsync(Guid.Empty, It.IsAny<AuditLog>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetRecentAsync_maps_repository_results_to_dtos()
    {
        _repository.Setup(r => r.GetRecentAsync(Guid.Empty, 5, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<AuditLog> { new() { Action = "instance.created" } });

        var result = await _service.GetRecentAsync(Guid.Empty, 5, default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().ContainSingle(a => a.Action == "instance.created");
    }
}
