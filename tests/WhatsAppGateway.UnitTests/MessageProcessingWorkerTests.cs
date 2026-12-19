using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using WhatsAppGateway.Application.Interfaces;
using WhatsAppGateway.Application.Repositories;
using WhatsAppGateway.Domain.Entities;
using WhatsAppGateway.Domain.Enums;
using WhatsAppGateway.Infrastructure.BackgroundServices;
using WhatsAppGateway.Infrastructure.Configuration;
using Xunit;

namespace WhatsAppGateway.UnitTests;

// Phase 8, Steps 3/4/6 — same shape as WebhookDeliveryWorkerTests (Phase 7):
// exercises MessageProcessingWorker's one poll cycle through its public
// ExecuteAsync/StartAsync surface, using a real minimal DI container with
// mocked leaf services rather than hand-mocking IServiceScopeFactory.
public class MessageProcessingWorkerTests
{
    private static (MessageProcessingWorker Worker, Mock<IMessageRepository> Messages, Mock<IMessageService> MessageService)
        Build(MessageWorkerOptions? options = null)
    {
        var messages = new Mock<IMessageRepository>();
        var messageService = new Mock<IMessageService>();

        var services = new ServiceCollection();
        services.AddSingleton(messages.Object);
        services.AddSingleton(messageService.Object);
        var provider = services.BuildServiceProvider();

        var worker = new MessageProcessingWorker(
            provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(options ?? new MessageWorkerOptions { PollIntervalSeconds = 1, BatchSize = 10, LockLeaseSeconds = 60 }),
            new WorkerHeartbeat(),
            NullLogger<MessageProcessingWorker>.Instance);

        return (worker, messages, messageService);
    }

    // Runs the worker for just long enough to guarantee at least one poll
    // tick has completed, then stops it — same rationale as
    // WebhookDeliveryWorkerTests' identical helper.
    private static async Task RunOnePollAsync(MessageProcessingWorker worker)
    {
        using var cts = new CancellationTokenSource();
        var runTask = worker.StartAsync(cts.Token);
        await Task.Delay(TimeSpan.FromSeconds(2));
        cts.Cancel();
        await worker.StopAsync(CancellationToken.None);
        await runTask;
    }

    [Fact]
    public async Task ExecuteAsync_when_nothing_is_due_it_never_touches_IMessageService()
    {
        var (worker, messages, messageService) = Build();
        messages.Setup(m => m.ClaimDueForRetryAsync(
                It.IsAny<DateTime>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Message>());

        await RunOnePollAsync(worker);

        messageService.Verify(s => s.RetryPendingAsync(Guid.Empty, It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ExecuteAsync_retries_every_claimed_message_exactly_once()
    {
        var (worker, messages, messageService) = Build();

        var first = new Message { RemoteJid = "a", MessageType = MessageType.Text, Status = MessageStatus.Queued };
        var second = new Message { RemoteJid = "b", MessageType = MessageType.Text, Status = MessageStatus.Queued };
        messages.SetupSequence(m => m.ClaimDueForRetryAsync(
                It.IsAny<DateTime>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Message> { first })
            .ReturnsAsync(new List<Message> { second })
            .ReturnsAsync(new List<Message>());

        await RunOnePollAsync(worker);

        messageService.Verify(s => s.RetryPendingAsync(Guid.Empty, first.Id, It.IsAny<CancellationToken>()), Times.Once);
        messageService.Verify(s => s.RetryPendingAsync(Guid.Empty, second.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_one_message_throwing_does_not_stop_the_rest_of_the_batch_or_crash_the_worker()
    {
        var (worker, messages, messageService) = Build();

        var bad = new Message { RemoteJid = "a", MessageType = MessageType.Text, Status = MessageStatus.Queued };
        var good = new Message { RemoteJid = "b", MessageType = MessageType.Text, Status = MessageStatus.Queued };
        messages.SetupSequence(m => m.ClaimDueForRetryAsync(
                It.IsAny<DateTime>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Message> { bad })
            .ReturnsAsync(new List<Message> { good })
            .ReturnsAsync(new List<Message>());
        messageService.Setup(s => s.RetryPendingAsync(Guid.Empty, bad.Id, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("boom"));

        // Must not throw out of ExecuteAsync/StartAsync (Step 3 — one bad
        // job can't kill the worker), and the second message must still
        // get its own retry attempt.
        var act = async () => await RunOnePollAsync(worker);
        await act.Should().NotThrowAsync();

        messageService.Verify(s => s.RetryPendingAsync(Guid.Empty, good.Id, It.IsAny<CancellationToken>()), Times.Once);
    }
}
