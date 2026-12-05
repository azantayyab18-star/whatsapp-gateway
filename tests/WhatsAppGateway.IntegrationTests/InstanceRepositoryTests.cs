using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using WhatsAppGateway.Domain.Entities;
using WhatsAppGateway.Domain.Enums;
using WhatsAppGateway.Infrastructure.Persistence;
using WhatsAppGateway.Infrastructure.Persistence.Repositories;
using Xunit;

namespace WhatsAppGateway.IntegrationTests;

[Collection(nameof(RepositoryTestCollection))]
public class InstanceRepositoryTests : IAsyncLifetime
{
    private readonly PostgresContainerFixture _fixture;
    private GatewayDbContext _context = default!;
    private InstanceRepository _repository = default!;

    public InstanceRepositoryTests(PostgresContainerFixture fixture)
    {
        _fixture = fixture;
    }

    public async Task InitializeAsync()
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseNpgsql(_fixture.Container.GetConnectionString())
            .Options;
        _context = new GatewayDbContext(options);
        await _context.Database.MigrateAsync();
        _repository = new InstanceRepository(_context);
    }

    public async Task DisposeAsync() => await _context.DisposeAsync();

    private static Instance NewInstance(string? name = null, InstanceStatus status = InstanceStatus.Created) =>
        new() { Name = name ?? $"test-{Guid.NewGuid():N}", Status = status };

    [Fact]
    public async Task Create_then_retrieve_by_id()
    {
        var instance = NewInstance();
        await _repository.AddAsync(instance, default);

        var retrieved = await _repository.GetByIdAsync(instance.Id, default);

        retrieved.Should().NotBeNull();
        retrieved!.Name.Should().Be(instance.Name);
    }

    [Fact]
    public async Task Retrieve_by_name()
    {
        var instance = NewInstance();
        await _repository.AddAsync(instance, default);

        var retrieved = await _repository.GetByNameAsync(instance.Name, default);

        retrieved.Should().NotBeNull();
        retrieved!.Id.Should().Be(instance.Id);
    }

    [Fact]
    public async Task GetActiveAsync_returns_only_connected_instances()
    {
        var connected = NewInstance(status: InstanceStatus.Connected);
        var created = NewInstance(status: InstanceStatus.Created);
        await _repository.AddAsync(connected, default);
        await _repository.AddAsync(created, default);

        var active = await _repository.GetActiveAsync(default);

        active.Should().Contain(i => i.Id == connected.Id);
        active.Should().NotContain(i => i.Id == created.Id);
    }

    [Fact]
    public async Task ExistsByNameAsync_reflects_duplicate_name_state()
    {
        var instance = NewInstance();
        (await _repository.ExistsByNameAsync(instance.Name, default)).Should().BeFalse();

        await _repository.AddAsync(instance, default);

        (await _repository.ExistsByNameAsync(instance.Name, default)).Should().BeTrue();
    }

    [Fact]
    public async Task Update_persists_changes()
    {
        var instance = NewInstance();
        await _repository.AddAsync(instance, default);

        instance.Status = InstanceStatus.Connected;
        instance.PhoneNumber = "923001234567";
        await _repository.UpdateAsync(instance, default);

        var retrieved = await _repository.GetByIdAsync(instance.Id, default);
        retrieved!.Status.Should().Be(InstanceStatus.Connected);
        retrieved.PhoneNumber.Should().Be("923001234567");
    }

    [Fact]
    public async Task Delete_removes_the_instance_and_reports_success()
    {
        var instance = NewInstance();
        await _repository.AddAsync(instance, default);

        var deleted = await _repository.DeleteAsync(instance.Id, default);

        deleted.Should().BeTrue();
        (await _repository.GetByIdAsync(instance.Id, default)).Should().BeNull();
    }

    [Fact]
    public async Task Delete_of_nonexistent_instance_returns_false()
    {
        var deleted = await _repository.DeleteAsync(Guid.NewGuid(), default);
        deleted.Should().BeFalse();
    }
}
