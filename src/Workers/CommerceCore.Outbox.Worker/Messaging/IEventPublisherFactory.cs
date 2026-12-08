namespace CommerceCore.Outbox.Worker.Messaging;

public interface IEventPublisherFactory
{
    // The caller owns the publisher and disposes it when its session ends.
    Task<IEventPublisher> CreateAsync(CancellationToken cancellationToken);
}
