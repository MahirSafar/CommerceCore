using CommerceCore.Outbox.Worker.Configuration;
using CommerceCore.Outbox.Worker.Messaging;
using Microsoft.Extensions.Options;

namespace CommerceCore.Outbox.Worker.RabbitMq;

public sealed class RabbitMqEventPublisherFactory(
    IOptions<RabbitMqOptions> options) : IEventPublisherFactory
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(20);

    private readonly RabbitMqOptions _options = options.Value;

    public async Task<IEventPublisher> CreateAsync(
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken);
        timeout.CancelAfter(ConnectTimeout);

        return await RabbitMqEventPublisher.CreateAsync(
            _options,
            timeout.Token);
    }
}
