namespace CommerceCore.Outbox.Worker.Messaging;

public interface IEventPublisher : IAsyncDisposable
{
    Task PublishAsync(
        OutboundEvent message,
        CancellationToken cancellationToken);
}
