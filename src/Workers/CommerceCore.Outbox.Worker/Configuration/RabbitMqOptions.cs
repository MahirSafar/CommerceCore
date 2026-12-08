using System.ComponentModel.DataAnnotations;

namespace CommerceCore.Outbox.Worker.Configuration;

public sealed class RabbitMqOptions
{
    public const string SectionName = "RabbitMq";

    [Required]
    public string HostName { get; init; } = string.Empty;

    [Range(1, 65535)]
    public int Port { get; init; } = 5672;

    [Required]
    public string UserName { get; init; } = string.Empty;

    [Required]
    public string Password { get; init; } = string.Empty;

    [Required]
    public string VirtualHost { get; init; } = string.Empty;

    [Required]
    public string ExchangeName { get; init; } = string.Empty;

    public bool DispatcherEnabled { get; init; }

    // A bare number binds as days ("2" is two days), so the upper bound
    // also rejects a delay that was meant in seconds.
    [Range(
        typeof(TimeSpan),
        "00:00:00.001",
        "00:05:00",
        ParseLimitsInInvariantCulture = true)]
    public TimeSpan IdleDelay { get; init; } = TimeSpan.FromSeconds(2);

    [Range(
        typeof(TimeSpan),
        "00:00:00.001",
        "00:05:00",
        ParseLimitsInInvariantCulture = true)]
    public TimeSpan FailureDelay { get; init; } = TimeSpan.FromSeconds(5);
}