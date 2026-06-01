using Polly;
using Polly.CircuitBreaker;
using Polly.Retry;

namespace MCProHistoryMigration.Infrastructure.Http;

/// <summary>
/// Generic Polly-based resilience handler for Source / Aggregator API HTTP calls.
///
/// Designed to be reusable across any entity source API (Person, Event, etc.).
/// Each registered HttpClient gets its own transient instance and therefore its own
/// independent Polly pipeline, keeping circuit-breaker state isolated per API.
///
/// Strategy (outer-to-inner — circuit breaker evaluated after retries):
///   Retry:           3 attempts, exponential back-off (2 s → 4 s → 8 s) with jitter.
///                    Triggers on: network errors, 5xx responses, 429 (rate-limited).
///                    Does NOT retry 4xx validation errors — those are data issues.
///
///   Circuit Breaker: Opens after ≥50 % failure rate over a 30 s window (min 5 sampled).
///                    Stays open for 60 s to allow the upstream API to recover.
/// </summary>
public sealed class SourceApiResilienceHandler : DelegatingHandler
{
    private readonly ResiliencePipeline<HttpResponseMessage> _pipeline;
    private readonly ILogger<SourceApiResilienceHandler> _logger;
    private readonly string _apiName;

    /// <param name="logger">Injected logger.</param>
    /// <param name="apiName">
    /// Human-readable label used in log messages (e.g., "PersonSourceApi").
    /// Defaults to "SourceApi" when resolved directly from DI without a factory override.
    /// </param>
    public SourceApiResilienceHandler(
        ILogger<SourceApiResilienceHandler> logger,
        string apiName = "SourceApi")
    {
        _logger  = logger;
        _apiName = apiName;

        var shouldHandle = new PredicateBuilder<HttpResponseMessage>()
            .Handle<HttpRequestException>()
            .Handle<TaskCanceledException>()
            .HandleResult(r =>
                (int)r.StatusCode >= 500 ||
                r.StatusCode == System.Net.HttpStatusCode.TooManyRequests);

        _pipeline = new ResiliencePipelineBuilder<HttpResponseMessage>()
            .AddRetry(new RetryStrategyOptions<HttpResponseMessage>
            {
                MaxRetryAttempts = 3,
                Delay            = TimeSpan.FromSeconds(2),
                BackoffType      = DelayBackoffType.Exponential,
                UseJitter        = true,
                ShouldHandle     = shouldHandle,
                OnRetry = args =>
                {
                    _logger.LogWarning(
                        "{ApiName} HTTP retry {Attempt}/{Max} after {DelayMs:0}ms — Outcome: {Outcome}",
                        _apiName,
                        args.AttemptNumber + 1, 3,
                        args.RetryDelay.TotalMilliseconds,
                        args.Outcome.Exception?.Message ?? args.Outcome.Result?.StatusCode.ToString());
                    return ValueTask.CompletedTask;
                }
            })
            .AddCircuitBreaker(new CircuitBreakerStrategyOptions<HttpResponseMessage>
            {
                FailureRatio      = 0.5,
                SamplingDuration  = TimeSpan.FromSeconds(30),
                MinimumThroughput = 5,
                BreakDuration     = TimeSpan.FromSeconds(60),
                ShouldHandle      = shouldHandle,
                OnOpened = args =>
                {
                    _logger.LogError(
                        "{ApiName} circuit breaker OPENED — failing fast for {Duration}s. Last failure: {Reason}",
                        _apiName,
                        args.BreakDuration.TotalSeconds,
                        args.Outcome.Exception?.Message ?? args.Outcome.Result?.StatusCode.ToString());
                    return ValueTask.CompletedTask;
                },
                OnClosed = _ =>
                {
                    _logger.LogInformation(
                        "{ApiName} circuit breaker CLOSED — API appears healthy again", _apiName);
                    return ValueTask.CompletedTask;
                },
                OnHalfOpened = _ =>
                {
                    _logger.LogInformation(
                        "{ApiName} circuit breaker HALF-OPEN — probing with a single request", _apiName);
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
                "{ApiName} circuit breaker is OPEN — request to {Url} rejected. API is unavailable.",
                _apiName, request.RequestUri);
            throw new HttpRequestException(
                $"{_apiName} circuit breaker is open: {ex.Message}", ex);
        }
    }
}
