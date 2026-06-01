using Polly;
using Polly.CircuitBreaker;
using Polly.Retry;

namespace MCProHistoryMigration.Infrastructure.Http;

/// <summary>
/// H2 FIX: Polly-based resilience handler for all DataHub HTTP calls.
///
/// Problems addressed:
///   - If DataHub goes down, all concurrent job processors hit a 40s timeout simultaneously,
///     exhausting the thread pool and holding Source DB connections open.
///   - No backoff between retries means hammering a degraded DataHub endpoint.
///   - Rate-limit (429) responses need exponential backoff, not instant retry.
///
/// Strategy (outer to inner — circuit breaker evaluated after retries):
///   Retry:          3 attempts, exponential backoff (2s → 4s → 8s) with jitter.
///                   Triggers on: network errors, 5xx responses, 429 (rate-limited).
///                   Does NOT retry on: 4xx validation errors (400, 422) — these are
///                   data issues that won't be fixed by retrying.
///
///   Circuit Breaker: Opens after 50% failure rate over 30s (min 5 requests sampled).
///                   Stays open for 60s. Fails fast while open — releases Source DB
///                   connections and prevents cascading failures across all job processors.
///
/// Note: 422 UnprocessableEntity is DataHub's validation failure response. It must NOT
/// trigger the circuit breaker — bad data for one record should not block all other jobs.
/// </summary>
public sealed class DataHubResilienceHandler : DelegatingHandler
{
    private readonly ResiliencePipeline<HttpResponseMessage> _pipeline;
    private readonly ILogger<DataHubResilienceHandler> _logger;

    public DataHubResilienceHandler(ILogger<DataHubResilienceHandler> logger)
    {
        _logger = logger;

        // Faults that should trigger retry and count toward circuit breaker:
        // network errors (HttpRequestException), server faults (5xx), rate limits (429).
        // 422 is explicitly excluded — it is a data validation result, not a service fault.
        var shouldHandle = new PredicateBuilder<HttpResponseMessage>()
            .Handle<HttpRequestException>()
            .Handle<TaskCanceledException>()
            .HandleResult(r => (int)r.StatusCode >= 500 || r.StatusCode == System.Net.HttpStatusCode.TooManyRequests);

        _pipeline = new ResiliencePipelineBuilder<HttpResponseMessage>()
            .AddRetry(new RetryStrategyOptions<HttpResponseMessage>
            {
                MaxRetryAttempts = 3,
                Delay             = TimeSpan.FromSeconds(2),
                BackoffType       = DelayBackoffType.Exponential,
                UseJitter         = true,   // Prevents thundering herd across concurrent jobs
                ShouldHandle      = shouldHandle,
                OnRetry = args =>
                {
                    _logger.LogWarning(
                        "DataHub HTTP retry {Attempt}/{Max} after {Delay}ms — " +
                        "Outcome: {Outcome}",
                        args.AttemptNumber + 1, 3,
                        args.RetryDelay.TotalMilliseconds,
                        args.Outcome.Exception?.Message ?? args.Outcome.Result?.StatusCode.ToString());
                    return ValueTask.CompletedTask;
                }
            })
            .AddCircuitBreaker(new CircuitBreakerStrategyOptions<HttpResponseMessage>
            {
                // Open circuit when ≥50% of requests fail over a 30s window (min 5 sampled)
                FailureRatio      = 0.5,
                SamplingDuration  = TimeSpan.FromSeconds(30),
                MinimumThroughput = 5,
                // Stay open for 60s — long enough for DataHub to recover
                BreakDuration     = TimeSpan.FromSeconds(60),
                ShouldHandle      = shouldHandle,
                OnOpened = args =>
                {
                    _logger.LogError(
                        "DataHub circuit breaker OPENED — failing fast for {Duration}s. " +
                        "Failure ratio exceeded threshold. Last failure: {Reason}",
                        args.BreakDuration.TotalSeconds,
                        args.Outcome.Exception?.Message ?? args.Outcome.Result?.StatusCode.ToString());
                    return ValueTask.CompletedTask;
                },
                OnClosed = _ =>
                {
                    _logger.LogInformation("DataHub circuit breaker CLOSED — DataHub appears healthy again");
                    return ValueTask.CompletedTask;
                },
                OnHalfOpened = _ =>
                {
                    _logger.LogInformation("DataHub circuit breaker HALF-OPEN — probing DataHub with a single request");
                    return ValueTask.CompletedTask;
                }
            })
            .Build();
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _pipeline.ExecuteAsync(
                async ct => await base.SendAsync(request, ct),
                cancellationToken);
        }
        catch (BrokenCircuitException ex)
        {
            _logger.LogError(
                "DataHub circuit breaker is OPEN — request to {Url} rejected. " +
                "DataHub is currently unavailable. Job will be retried on next Kafka redeliver.",
                request.RequestUri);
            // Re-throw so the job processor marks the job as Failed and phase can still advance
            throw new HttpRequestException(
                $"DataHub circuit breaker is open: {ex.Message}", ex);
        }
    }
}
