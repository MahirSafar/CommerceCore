using System.Collections.Concurrent;
using CommerceCore.Api.Common.Errors;
using CommerceCore.Application.Catalog.Products.Queries.ListStorefrontProducts;
using CommerceCore.Modules.Catalog.Application.Common.Abstractions.Persistence;
using CommerceCore.Platform.Contracts;
using CommerceCore.Platform.ControlPlane;
using CommerceCore.Platform.ControlPlane.Entities;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace CommerceCore.Api.UnitTests;

// A client that disconnects mid-request is not a server error.
// ExceptionHandlerMiddleware answers the abort itself: it logs it at Debug,
// sets status 499 and calls no IExceptionHandler, so GlobalExceptionHandler
// neither logs nor writes a problem. This test pins that through the real
// pipeline, with a storefront read that waits until the request is aborted.
public sealed class AbortedRequestTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task AbortedRequest_DoesNotLogErrorOrWriteProblem()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        var reader = new BlockingProductReader();
        var recorder = new ResponseRecorder();
        var logs = new CapturingLoggerProvider();

        IPlatformTenantStore tenantStore = Substitute.For<IPlatformTenantStore>();
        tenantStore.GetStorefrontByHostAsync("localhost", Arg.Any<CancellationToken>())
            .Returns(Storefront.Create(
                StorefrontId.New(),
                TenantId.New(),
                "localhost",
                MarketId.From("AZ"),
                "az-AZ"));

        await using WebApplicationFactory<Program> application =
            factory.WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseSetting("AllowedHosts", "*");
                builder.UseSetting(
                    "ConnectionStrings:CommerceCoreDatabase",
                    "Host=localhost;Database=unused;Username=unused;Password=unused");

                // A rule for this provider alone, so it gets Debug entries
                // whatever levels the configuration sets for the others.
                builder.ConfigureLogging(logging =>
                {
                    logging.AddProvider(logs);
                    logging.AddFilter<CapturingLoggerProvider>(null, LogLevel.Debug);
                });

                builder.ConfigureTestServices(services =>
                {
                    services.AddSingleton<IStartupFilter>(recorder);
                    services.AddScoped<IPlatformTenantStore>(_ => tenantStore);
                    services.AddScoped<IStorefrontProductReader>(_ => reader);
                });
            });

        using HttpClient client = application.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false
            });

        using var requestCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        Task<HttpResponseMessage> request = client.GetAsync(
            "/api/storefront/products",
            requestCancellation.Token);

        await reader.Started.WaitAsync(WaitTimeout, cancellationToken);
        await requestCancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);

        // The abort reached the server: the read saw the request token cancelled.
        await reader.Cancelled.WaitAsync(WaitTimeout, cancellationToken);

        RecordedResponse response = await recorder.Completed.WaitAsync(
            WaitTimeout,
            cancellationToken);

        Assert.Equal(StatusCodes.Status499ClientClosedRequest, response.StatusCode);
        Assert.Null(response.ContentType);
        Assert.Equal(0, response.BodyLength);

        LogEntry[] entries = logs.GetEntries();

        // The provider got the framework's Debug entry for the abort, so the
        // checks below do not pass merely because nothing was captured.
        Assert.Contains(entries, entry =>
            entry.Category == "Microsoft.AspNetCore.Diagnostics.ExceptionHandlerMiddleware" &&
            entry.EventName == "RequestAborted");

        Assert.DoesNotContain(entries, entry => entry.Level >= LogLevel.Error);
        Assert.DoesNotContain(entries, entry =>
            entry.Category == typeof(GlobalExceptionHandler).FullName);
    }

    // Waits until the request token is cancelled, like a database read that
    // is still running when the client disconnects.
    private sealed class BlockingProductReader : IStorefrontProductReader
    {
        private readonly TaskCompletionSource _started =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly TaskCompletionSource _cancelled =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => _started.Task;

        public Task Cancelled => _cancelled.Task;

        public async Task<StorefrontProductPage> ReadAsync(
            ListStorefrontProductsQuery query,
            CancellationToken cancellationToken)
        {
            using CancellationTokenRegistration registration =
                cancellationToken.Register(() => _cancelled.TrySetResult());

            _started.TrySetResult();

            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);

            throw new InvalidOperationException(
                "The read must end by cancellation.");
        }
    }

    // Wraps the app's pipeline and records the response it leaves. The body
    // is buffered, so the test can count the bytes the app wrote after the
    // client had gone.
    private sealed class ResponseRecorder : IStartupFilter
    {
        private readonly TaskCompletionSource<RecordedResponse> _completed =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<RecordedResponse> Completed => _completed.Task;

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
        {
            return app =>
            {
                app.Use(async (context, nextMiddleware) =>
                {
                    Stream body = context.Response.Body;
                    using var buffer = new MemoryStream();
                    context.Response.Body = buffer;

                    try
                    {
                        await nextMiddleware(context);
                    }
                    finally
                    {
                        context.Response.Body = body;
                        _completed.TrySetResult(new RecordedResponse(
                            context.Response.StatusCode,
                            context.Response.ContentType,
                            buffer.Length));
                    }
                });

                next(app);
            };
        }
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<LogEntry> _entries = new();

        public LogEntry[] GetEntries()
        {
            return [.. _entries];
        }

        public ILogger CreateLogger(string categoryName)
        {
            return new CapturingLogger(categoryName, _entries);
        }

        public void Dispose()
        {
        }
    }

    private sealed class CapturingLogger(
        string categoryName,
        ConcurrentQueue<LogEntry> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return logLevel != LogLevel.None;
        }

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            entries.Enqueue(new LogEntry(categoryName, logLevel, eventId.Name));
        }
    }

    private sealed record RecordedResponse(
        int StatusCode,
        string? ContentType,
        long BodyLength);

    private sealed record LogEntry(
        string Category,
        LogLevel Level,
        string? EventName);
}
