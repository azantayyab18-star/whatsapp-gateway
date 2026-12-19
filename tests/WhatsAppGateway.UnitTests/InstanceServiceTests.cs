using FluentAssertions;
using Moq;
using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Application.Services;
using WhatsAppGateway.Application.Validators;
using WhatsAppGateway.Domain.Entities;
using WhatsAppGateway.Domain.Enums;
using Xunit;

namespace WhatsAppGateway.UnitTests;

public class InstanceServiceTests
{
    private readonly Mock<IInstanceRepository> _repository = new();
    private readonly Mock<IWhatsAppEngine> _engine = new();
    private readonly InstanceService _service;

    public InstanceServiceTests()
    {
        _service = new InstanceService(_repository.Object, _engine.Object, new CreateInstanceRequestValidator());
    }

    [Fact]
    public async Task CreateAsync_persists_and_returns_a_new_instance()
    {
        _repository.Setup(r => r.CreateWithinLimitAsync(Guid.Empty, It.IsAny<Instance>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, Instance instance, CancellationToken _) => Result<Instance>.Success(instance));

        var result = await _service.CreateAsync(Guid.Empty, new CreateInstanceRequest("bimbo"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Name.Should().Be("bimbo");
        _repository.Verify(r => r.CreateWithinLimitAsync(Guid.Empty, It.Is<Instance>(i => i.Name == "bimbo"), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CreateAsync_returns_the_duplicate_name_error()
    {
        _repository.Setup(r => r.CreateWithinLimitAsync(Guid.Empty, It.IsAny<Instance>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Instance>.Failure(AppError.Conflict(ErrorCodes.InstanceAlreadyExists, "Duplicate instance.")));

        var result = await _service.CreateAsync(Guid.Empty, new CreateInstanceRequest("bimbo"), default);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be(ErrorCodes.InstanceAlreadyExists);
    }

    [Fact]
    public async Task CreateAsync_rejects_invalid_input_before_touching_the_repository()
    {
        var result = await _service.CreateAsync(Guid.Empty, new CreateInstanceRequest(""), default);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be(ErrorCodes.ValidationFailed);
        _repository.Verify(r => r.CreateWithinLimitAsync(Guid.Empty, It.IsAny<Instance>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetAsync_returns_not_found_for_a_missing_instance()
    {
        _repository.Setup(r => r.GetByIdAsync(Guid.Empty, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Instance?)null);

        var result = await _service.GetAsync(Guid.Empty, Guid.NewGuid(), default);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be(ErrorCodes.InstanceNotFound);
        result.Error.HttpStatus.Should().Be(404);
    }

    [Fact]
    public async Task DeleteAsync_translates_repository_false_into_not_found()
    {
        _repository.Setup(r => r.DeleteAsync(Guid.Empty, It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var result = await _service.DeleteAsync(Guid.Empty, Guid.NewGuid(), default);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be(ErrorCodes.InstanceNotFound);
    }

    [Fact]
    public async Task ListAsync_maps_every_repository_result_regardless_of_status()
    {
        _repository.Setup(r => r.GetAllAsync(Guid.Empty, It.IsAny<CancellationToken>())).ReturnsAsync(new List<Instance>
        {
            new() { Name = "a", Status = InstanceStatus.Created },
            new() { Name = "b", Status = InstanceStatus.Connected }
        });

        var result = await _service.ListAsync(Guid.Empty, default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().HaveCount(2);
    }

    [Fact]
    public async Task ConnectAsync_marks_the_instance_Connecting_when_the_engine_confirms()
    {
        var instance = new Instance { Name = "bimbo", Status = InstanceStatus.Created };
        _repository.Setup(r => r.GetByIdAsync(Guid.Empty, instance.Id, It.IsAny<CancellationToken>())).ReturnsAsync(instance);
        _engine.Setup(e => e.CreateInstanceAsync(instance.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<EngineInstanceHandle>.Success(new EngineInstanceHandle(instance.Id.ToString())));
        _engine.Setup(e => e.ConnectAsync(instance.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<bool>.Success(true));

        var result = await _service.ConnectAsync(Guid.Empty, instance.Id, default);

        result.IsSuccess.Should().BeTrue();
        instance.Status.Should().Be(InstanceStatus.Connecting); // not Connected — the engine only confirmed pairing started
        _repository.Verify(r => r.UpdateAsync(Guid.Empty, instance, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ConnectAsync_marks_the_instance_Error_when_the_engine_fails_and_never_claims_success()
    {
        var instance = new Instance { Name = "bimbo", Status = InstanceStatus.Created };
        _repository.Setup(r => r.GetByIdAsync(Guid.Empty, instance.Id, It.IsAny<CancellationToken>())).ReturnsAsync(instance);
        _engine.Setup(e => e.CreateInstanceAsync(instance.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<EngineInstanceHandle>.Success(new EngineInstanceHandle(instance.Id.ToString())));
        _engine.Setup(e => e.ConnectAsync(instance.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AppError.ServiceUnavailable(ErrorCodes.WhatsAppEngineUnavailable, "engine down"));

        var result = await _service.ConnectAsync(Guid.Empty, instance.Id, default);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be(ErrorCodes.WhatsAppEngineUnavailable);
        instance.Status.Should().Be(InstanceStatus.Error); // never left claiming success or an unchanged stale status
        instance.LastError.Should().Be("engine down");
    }

    [Fact]
    public async Task ConnectAsync_still_checks_existence_before_calling_the_engine_at_all()
    {
        _repository.Setup(r => r.GetByIdAsync(Guid.Empty, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Instance?)null);

        var result = await _service.ConnectAsync(Guid.Empty, Guid.NewGuid(), default);

        result.Error!.Code.Should().Be(ErrorCodes.InstanceNotFound);
        _engine.Verify(e => e.CreateInstanceAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetStatusAsync_syncs_from_the_engine_when_it_reports_a_different_status()
    {
        var instance = new Instance { Name = "bimbo", Status = InstanceStatus.Connecting };
        _repository.Setup(r => r.GetByIdAsync(Guid.Empty, instance.Id, It.IsAny<CancellationToken>())).ReturnsAsync(instance);
        _engine.Setup(e => e.GetStatusAsync(instance.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<EngineStatusResult>.Success(new EngineStatusResult("Connected", "923001234567")));

        var result = await _service.GetStatusAsync(Guid.Empty, instance.Id, default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Status.Should().Be(nameof(InstanceStatus.Connected));
        instance.PhoneNumber.Should().Be("923001234567");
        _repository.Verify(r => r.UpdateAsync(Guid.Empty, instance, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetStatusAsync_falls_back_to_the_database_value_when_the_engine_call_fails()
    {
        var instance = new Instance { Name = "bimbo", Status = InstanceStatus.Connected, PhoneNumber = "923001234567" };
        _repository.Setup(r => r.GetByIdAsync(Guid.Empty, instance.Id, It.IsAny<CancellationToken>())).ReturnsAsync(instance);
        _engine.Setup(e => e.GetStatusAsync(instance.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AppError.ServiceUnavailable(ErrorCodes.WhatsAppEngineUnavailable, "engine down"));

        // A live-sync failure must not turn a status *read* into an error —
        // it should still succeed with whatever the database last knew.
        var result = await _service.GetStatusAsync(Guid.Empty, instance.Id, default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Status.Should().Be(nameof(InstanceStatus.Connected));
    }

    // --- Phase 8, Step 7: stale-state recovery ---

    [Fact]
    public async Task GetStatusAsync_corrects_a_stale_Connected_status_when_the_engine_confirms_the_session_is_gone()
    {
        var instance = new Instance { Name = "bimbo", Status = InstanceStatus.Connected, PhoneNumber = "923001234567" };
        _repository.Setup(r => r.GetByIdAsync(Guid.Empty, instance.Id, It.IsAny<CancellationToken>())).ReturnsAsync(instance);
        _engine.Setup(e => e.GetStatusAsync(instance.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AppError.ServiceUnavailable(ErrorCodes.EngineSessionNotFound, "no session"));

        var result = await _service.GetStatusAsync(Guid.Empty, instance.Id, default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Status.Should().Be(nameof(InstanceStatus.Disconnected),
            "a confirmed 'no session' response means the engine has genuinely lost this session (e.g. restarted) — the DB must not keep claiming Connected forever");
        _repository.Verify(r => r.UpdateAsync(Guid.Empty,
            It.Is<Instance>(i => i.Status == InstanceStatus.Disconnected), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetStatusAsync_a_merely_transient_engine_failure_does_not_trigger_the_same_correction()
    {
        // Distinguishes the new Step 7 behavior from the pre-existing
        // fall-back-to-DB test above: only a *confirmed* EngineSessionNotFound
        // corrects the DB — a plain WhatsAppEngineUnavailable (timeout,
        // connection refused, 5xx) must not, since that's not evidence the
        // session is actually gone.
        var instance = new Instance { Name = "bimbo", Status = InstanceStatus.Connected };
        _repository.Setup(r => r.GetByIdAsync(Guid.Empty, instance.Id, It.IsAny<CancellationToken>())).ReturnsAsync(instance);
        _engine.Setup(e => e.GetStatusAsync(instance.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AppError.ServiceUnavailable(ErrorCodes.WhatsAppEngineUnavailable, "timeout"));

        var result = await _service.GetStatusAsync(Guid.Empty, instance.Id, default);

        result.Value!.Status.Should().Be(nameof(InstanceStatus.Connected));
        _repository.Verify(r => r.UpdateAsync(Guid.Empty, It.IsAny<Instance>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetStatusAsync_does_not_touch_an_already_LoggedOut_instance_on_session_not_found()
    {
        // Nothing to "correct" here — LoggedOut already reflects no
        // session; this must not spuriously flip it to Disconnected or
        // fire an unwarranted instance.disconnected event.
        var instance = new Instance { Name = "bimbo", Status = InstanceStatus.LoggedOut };
        _repository.Setup(r => r.GetByIdAsync(Guid.Empty, instance.Id, It.IsAny<CancellationToken>())).ReturnsAsync(instance);
        _engine.Setup(e => e.GetStatusAsync(instance.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AppError.ServiceUnavailable(ErrorCodes.EngineSessionNotFound, "no session"));

        var result = await _service.GetStatusAsync(Guid.Empty, instance.Id, default);

        result.Value!.Status.Should().Be(nameof(InstanceStatus.LoggedOut));
        _repository.Verify(r => r.UpdateAsync(Guid.Empty, It.IsAny<Instance>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // --- GetQrAsync against an asynchronous (real) engine ---

    [Fact]
    public async Task GetQrAsync_returns_the_code_and_image_and_marks_QrRequired_when_ready()
    {
        var instance = new Instance { Name = "bimbo", Status = InstanceStatus.Connecting };
        _repository.Setup(r => r.GetByIdAsync(Guid.Empty, instance.Id, It.IsAny<CancellationToken>())).ReturnsAsync(instance);
        var expires = DateTime.UtcNow.AddSeconds(60);
        _engine.Setup(e => e.GetQrAsync(instance.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<EngineQrResult>.Success(
                new EngineQrResult("2@abc", expires, true, "data:image/png;base64,AAAA")));

        var result = await _service.GetQrAsync(Guid.Empty, instance.Id, default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.QrCode.Should().Be("2@abc");
        result.Value.QrImage.Should().Be("data:image/png;base64,AAAA");
        _repository.Verify(r => r.UpdateAsync(Guid.Empty,
            It.Is<Instance>(i => i.Status == InstanceStatus.QrRequired), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetQrAsync_reports_QrNotAvailable_and_leaves_status_alone_when_the_engine_has_no_code()
    {
        var instance = new Instance { Name = "bimbo", Status = InstanceStatus.Connected };
        _repository.Setup(r => r.GetByIdAsync(Guid.Empty, instance.Id, It.IsAny<CancellationToken>())).ReturnsAsync(instance);
        _engine.Setup(e => e.GetQrAsync(instance.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<EngineQrResult>.Success(new EngineQrResult("", default, false)));

        var result = await _service.GetQrAsync(Guid.Empty, instance.Id, default);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be(ErrorCodes.QrNotAvailable);
        instance.Status.Should().Be(InstanceStatus.Connected);
        _repository.Verify(r => r.UpdateAsync(Guid.Empty, It.IsAny<Instance>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
