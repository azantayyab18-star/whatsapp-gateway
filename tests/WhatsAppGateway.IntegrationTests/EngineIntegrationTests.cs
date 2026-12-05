using System.Net.Http.Json;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Images;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using WhatsAppGateway.Application.Common;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Infrastructure.Engine;
using Xunit;

namespace WhatsAppGateway.IntegrationTests;

// Builds and runs the ACTUAL Go engine (docker/engine.Dockerfile), then
// exercises WhatsMeowEngineClient against it over real HTTP — the one test
// class in this project that doesn't mock or stub the engine boundary.
// Everything else (InstanceServiceTests, MessageServiceTests) mocks
// IWhatsAppEngine; this is what actually proves the HTTP contract between
// the two processes works, matching Step 16's "use real integration tests
// where practical for the actual engine." No real WhatsApp account is
// involved: the container runs with ENGINE_MODE=simulated (see
// cmd/server/main.go), so the wire contract is tested deterministically and
// nothing here ever dials WhatsApp. The real whatsmeow manager's own logic
// is covered by the Go unit tests in internal/engine/real_manager_test.go.
public class EngineIntegrationTests : IAsyncLifetime
{
    private IFutureDockerImage _image = default!;
    private IContainer _container = default!;
    private WhatsMeowEngineClient _client = default!;
    private HttpClient _httpClient = default!;

    public async Task InitializeAsync()
    {
        _image = new ImageFromDockerfileBuilder()
            .WithDockerfileDirectory(CommonDirectoryPath.GetSolutionDirectory(), string.Empty)
            .WithDockerfile("docker/engine.Dockerfile")
            .WithCleanUp(true)
            .Build();
        await _image.CreateAsync();

        _container = new ContainerBuilder(_image)
            .WithImage(_image)
            .WithPortBinding(8081, assignRandomHostPort: true)
            .WithEnvironment("ENGINE_LISTEN_ADDR", ":8081")
            .WithEnvironment("ENGINE_MODE", "simulated")
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(
                r => r.ForPort(8081).ForPath("/internal/health")))
            .Build();
        await _container.StartAsync();

        _httpClient = new HttpClient
        {
            BaseAddress = new Uri($"http://{_container.Hostname}:{_container.GetMappedPublicPort(8081)}"),
            Timeout = TimeSpan.FromSeconds(10)
        };
        _client = new WhatsMeowEngineClient(_httpClient, NullLogger<WhatsMeowEngineClient>.Instance);
    }

    public async Task DisposeAsync()
    {
        _httpClient.Dispose();
        await _container.DisposeAsync();
        await _image.DisposeAsync();
    }

    [Fact]
    public async Task Full_pairing_and_send_round_trip_against_the_real_engine_process()
    {
        var instanceId = Guid.NewGuid();

        var created = await _client.CreateInstanceAsync(instanceId, default);
        created.IsSuccess.Should().BeTrue();

        var connected = await _client.ConnectAsync(instanceId, default);
        connected.IsSuccess.Should().BeTrue();

        var qr = await _client.GetQrAsync(instanceId, default);
        qr.IsSuccess.Should().BeTrue();
        qr.Value!.Ready.Should().BeTrue();
        qr.Value.QrCode.Should().NotBeNullOrWhiteSpace();

        // /simulate-scan is a testing-only endpoint the Go engine exposes
        // because this is a simulated engine with no real phone to scan a
        // real QR code — called directly, since it's deliberately not part
        // of IWhatsAppEngine's production contract (see manager.go).
        var scanResponse = await _httpClient.PostAsJsonAsync(
            $"/internal/instances/{instanceId}/simulate-scan", new { phoneNumber = "923001234567" });
        scanResponse.IsSuccessStatusCode.Should().BeTrue();

        var status = await _client.GetStatusAsync(instanceId, default);
        status.IsSuccess.Should().BeTrue();
        status.Value!.Status.Should().Be("Connected");
        status.Value.PhoneNumber.Should().Be("923001234567");

        var sendResult = await _client.SendTextAsync(instanceId, "923009999999@s.whatsapp.net", "hello", default);
        sendResult.IsSuccess.Should().BeTrue();
        sendResult.Value!.ExternalMessageId.Should().NotBeNullOrWhiteSpace();

        var logout = await _client.LogoutAsync(instanceId, default);
        logout.IsSuccess.Should().BeTrue();

        var statusAfterLogout = await _client.GetStatusAsync(instanceId, default);
        statusAfterLogout.Value!.Status.Should().Be("LoggedOut");
    }

    [Fact]
    public async Task SendText_before_connecting_fails_rather_than_reporting_false_success()
    {
        var instanceId = Guid.NewGuid();
        await _client.CreateInstanceAsync(instanceId, default);

        var sendResult = await _client.SendTextAsync(instanceId, "923009999999@s.whatsapp.net", "hello", default);

        sendResult.IsSuccess.Should().BeFalse();
        // Phase 8, Step 10 — the engine's own 409 ("not connected") is now
        // surfaced distinctly rather than collapsed into the generic
        // WhatsAppEngineUnavailable; this instance genuinely exists on the
        // engine (just created above) but was never connected.
        sendResult.Error!.Code.Should().Be(ErrorCodes.EngineInstanceNotConnected);
    }

    [Fact]
    public async Task GetStatus_for_an_unknown_instance_fails_cleanly()
    {
        var result = await _client.GetStatusAsync(Guid.NewGuid(), default);

        result.IsSuccess.Should().BeFalse();
        // Phase 8, Step 10 — the engine's own 404 is now surfaced distinctly
        // (this instance was never created on the engine at all, unlike the
        // "not connected" case above).
        result.Error!.Code.Should().Be(ErrorCodes.EngineSessionNotFound);
    }
}
