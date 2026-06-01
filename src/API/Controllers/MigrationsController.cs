using Microsoft.AspNetCore.Mvc;
using MCProHistoryMigration.API.DTOs.Requests;
using MCProHistoryMigration.API.DTOs.Responses;
using MCProHistoryMigration.Core.Interfaces.Orchestration;
using MCProHistoryMigration.Core.Interfaces.Repositories;
using MCProHistoryMigration.Core.Models.Domain;
using MCProHistoryMigration.Extraction.Publisher;
using MCProHistoryMigration.Infrastructure.Configuration;
using Microsoft.Extensions.Options;

namespace MCProHistoryMigration.API.Controllers;
/// <summary>
/// Controller for managing data migration operations
/// </summary>
[ApiController]
[Route("api/v1/[controller]")]
public class MigrationsController(
    IMigrationOrchestrator orchestrator,
    IBulkMigrationOrchestrator bulkOrchestrator,
    IMigrationRepository repository,
    IBulkMigrationRepository bulkRepository,
    IMigrationJobPublisher jobPublisher,
    IOptions<BulkMigrationOptions> bulkOptions,
    ILogger<MigrationsController> logger) : ControllerBase
{

    /// <summary>
    /// Initiate a new migration job
    /// </summary>
    [HttpPost("initiate")]
    [ApiKeyAuthorize("initiate")]
    [ProducesResponseType(typeof(MigrationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<MigrationResponse>> InitiateMigration(
        [FromBody] InitiateMigrationRequest request,
        CancellationToken cancellationToken)
    {
        var validationResult = ValidateInitiateMigrationRequest(request);
        if (validationResult != null)
            return validationResult;

        logger.LogInformation(
            "Initiating migration for client {ClientId} with entities: {Entities}",
            request.ClientId, string.Join(", ", request.Entities));

        try
        {
            var migrationId = await orchestrator.InitiateMigrationAsync(
                request.ClientId,
                request.Entities,
                request.FilterStartDate,
                request.FilterEndDate,
                cancellationToken: cancellationToken);

            return Ok(new MigrationResponse
            {
                MigrationId = migrationId,
                Status = MigrationStatus.InProgress,
                Message = "Migration initiated successfully"
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "An error occurred while initiating the migration");
            return StatusCode(500, "An error occurred while initiating the migration");
        }
    }

    /// <summary>
    /// Get migration status and statistics
    /// </summary>
    [HttpGet("status/{migrationId}")]
    [ApiKeyAuthorize("initiate")]
    [ProducesResponseType(typeof(MigrationStatusResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<MigrationStatusResponse>> GetMigrationStatus(
        Guid migrationId,
        CancellationToken cancellationToken)
    {
        logger.LogInformation("Getting migration status for {MigrationId}", migrationId);
        try
        {
            var statistics = await orchestrator.GetMigrationStatusAsync(migrationId, cancellationToken);
            return Ok(new MigrationStatusResponse
            {
                MigrationId = statistics.MigrationId,
                TotalRecords = statistics.TotalRecords,
                ProcessedRecords = statistics.ProcessedRecords,
                SuccessfulRecords = statistics.SuccessfulRecords,
                FailedRecords = statistics.FailedRecords,
                PendingRecords = statistics.PendingRecords,
                ProgressPercentage = statistics.ProgressPercentage,
                SuccessRate = statistics.SuccessRate,
                StartedAt = statistics.StartedAt,
                CompletedAt = statistics.CompletedAt,
                Duration = statistics.Duration
            });
        }
        catch (InvalidOperationException ex)
        {
            return NotFound(ex.Message);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error getting migration status for {MigrationId}", migrationId);
            return StatusCode(500, "An error occurred while retrieving migration status");
        }
    }

    /// <summary>
    /// Stop an ongoing migration
    /// </summary>
    [HttpPost("stop")]
    [ApiKeyAuthorize("initiate")]
    [ProducesResponseType(typeof(MigrationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<MigrationResponse>> StopMigration(
        [FromBody] StopMigrationRequest request,
        CancellationToken cancellationToken)
    {
        logger.LogInformation("Stopping migration {MigrationId}", request.MigrationId);
        try
        {
            await orchestrator.StopMigrationAsync(request.MigrationId, cancellationToken);
            return Ok(new MigrationResponse
            {
                MigrationId = request.MigrationId,
                Status = MigrationStatus.Stopped,
                Message = "Migration stopped successfully"
            });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "An error occurred while stopping the migration");
            return StatusCode(500, "An error occurred while stopping the migration");
        }
    }

    /// <summary>
    /// Retry failed records for a migration
    /// </summary>
    [HttpPost("retry")]
    [ApiKeyAuthorize("initiate")]
    [ProducesResponseType(typeof(RetryResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<RetryResponse>> RetryFailedRecords(
        [FromBody] RetryMigrationRequest request,
        CancellationToken cancellationToken)
    {
        logger.LogInformation("Retrying failed records for migration {MigrationId}", request.MigrationId);
        var validationResult = ValidateRetryMigrationRequest(request);
        if (validationResult != null)
            return validationResult;

        try
        {
            bool hasMigrationId = request.MigrationId != Guid.Empty;
            List<MigrationRecord> failedRecords;
            if (hasMigrationId)
            {
                logger.LogInformation("Retrying failed records for entity migration {MigrationId}", request.MigrationId);
                failedRecords = await repository.GetFailedRecordsAsync(request.MigrationId, null, cancellationToken);
                await orchestrator.RetryFailedRecordsAsync(request.MigrationId, null, cancellationToken);
            }
            else
            {
                logger.LogInformation("Retrying for specific failed records");
                failedRecords = await repository.GetFailedRecordsAsync(Guid.Empty, request.FailedRecordIds, cancellationToken);
                if (failedRecords.Count == 0)
                {
                    return NotFound("No matching failed records found for the provided IDs");
                }
                await orchestrator.RetryFailedRecordsAsync(Guid.Empty, request.FailedRecordIds, cancellationToken);
            }
            return Ok(new RetryResponse
            {
                MigrationId = request.MigrationId,
                RecordsToRetry = failedRecords.Count,
                Message = $"Retry initiated for {failedRecords.Count} failed records"
            });
        }
        catch (InvalidOperationException ex)
        {
            return NotFound(ex.Message);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "An error occurred while retrying failed records");
            return StatusCode(500, "An error occurred while retrying failed records");
        }
    }

    /// <summary>
    /// Get list of active migrations
    /// </summary>
    [HttpGet("active")]
    [ApiKeyAuthorize("initiate")] 
    [ProducesResponseType(typeof(List<MigrationResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<List<MigrationResponse>>> GetActiveMigrations(
        CancellationToken cancellationToken)
    {
        logger.LogInformation("Getting active migrations");
        try
        {
            var migrations = await repository.GetActiveMigrationsAsync(cancellationToken);
            var response = migrations.Select(m => new MigrationResponse
            {
                MigrationId = m.MigrationId,
                Status = m.Status,
                Message = $"Client: {m.ClientId}, Entities: {string.Join(", ", m.Entities)}",
                Timestamp = m.CreatedAt
            }).ToList();
            return Ok(response);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "An error occurred while retrieving active migrations");
            return StatusCode(500, "An error occurred while retrieving active migrations");
        }
    }

    /// <summary>
    /// Start a phased bulk migration for a batch of up to 100 McPro client IDs.
    ///
    /// Phase 1 (Person, Event, Product, Client, Article) starts immediately.
    /// Phase 2 (Invoice, Order, Membership, EventRegistration) triggers automatically
    /// once all Phase 1 jobs complete.
    /// Phase 3 (Payment) triggers automatically once all Phase 2 jobs complete.
    ///
    /// All jobs within each phase run in parallel across all provided clients.
    /// </summary>
    [HttpPost("bulk-initiate")]
    [ApiKeyAuthorize("initiate")]
    [ProducesResponseType(typeof(BulkRunStatusResponse), StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<BulkRunStatusResponse>> BulkInitiateMigration(
        [FromBody] BulkInitiateRequest request,
        CancellationToken cancellationToken)
    {
        var maxClients = bulkOptions.Value.MaxClientsPerBatch;

        if (request.ClientIds == null || request.ClientIds.Count == 0)
            return BadRequest("ClientIds list is required");

        if (request.ClientIds.Count > maxClients)
            return BadRequest($"Maximum {maxClients} client IDs per bulk request. " +
                              $"Split into multiple calls for larger sets.");

        if (request.FilterStartDate >= request.FilterEndDate)
            return BadRequest("FilterStartDate must be before FilterEndDate");

        logger.LogInformation(
            "Bulk migration requested for {Count} clients. Range: {Start:yyyy-MM-dd} → {End:yyyy-MM-dd}",
            request.ClientIds.Count, request.FilterStartDate, request.FilterEndDate);

        try
        {
            var run = await bulkOrchestrator.BulkInitiateAsync(
                request.ClientIds,
                request.FilterStartDate,
                request.FilterEndDate,
                cancellationToken);

            return Accepted(BuildBulkRunResponse(run,
                $"Phase 1 submitted: {run.Phase1JobCount} jobs across {run.ClientIds.Count} clients. " +
                "Phases 2 and 3 will trigger automatically once each phase completes."));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error initiating bulk migration");
            return StatusCode(500, "An error occurred while initiating bulk migration");
        }
    }

    /// <summary>
    /// Get the current status of a bulk migration run (phases, job counts, completion).
    /// </summary>
    [HttpGet("bulk-runs/{bulkRunId:guid}/status")]
    [ApiKeyAuthorize("initiate")]
    [ProducesResponseType(typeof(BulkRunStatusResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<BulkRunStatusResponse>> GetBulkRunStatus(
        Guid bulkRunId,
        CancellationToken cancellationToken)
    {
        try
        {
            var run = await bulkOrchestrator.GetBulkRunStatusAsync(bulkRunId, cancellationToken);
            if (run == null)
                return NotFound($"Bulk run {bulkRunId} not found");

            return Ok(BuildBulkRunResponse(run, GetBulkRunMessage(run)));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error retrieving bulk run status for {BulkRunId}", bulkRunId);
            return StatusCode(500, "An error occurred while retrieving bulk run status");
        }
    }

    /// <summary>
    /// M2: Get all failed jobs for a bulk run with per-job error details.
    /// </summary>
    [HttpGet("bulk-runs/{bulkRunId:guid}/failures")]
    [ApiKeyAuthorize("initiate")]
    [ProducesResponseType(typeof(BulkRunFailuresResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<BulkRunFailuresResponse>> GetBulkRunFailures(
        Guid bulkRunId,
        CancellationToken cancellationToken)
    {
        try
        {
            var run = await bulkOrchestrator.GetBulkRunStatusAsync(bulkRunId, cancellationToken);
            if (run == null)
                return NotFound($"Bulk run {bulkRunId} not found");

            var failedJobs = await bulkRepository.GetFailedJobsByBulkRunAsync(bulkRunId, cancellationToken);

            var response = new BulkRunFailuresResponse
            {
                BulkRunId = bulkRunId,
                TotalFailedJobs = failedJobs.Count,
                FailedJobs = failedJobs.Select(j => new FailedJobSummary
                {
                    MigrationId     = j.MigrationId,
                    ClientId        = j.ClientId,
                    Entities        = j.Entities,
                    Phase           = j.Phase ?? 0,
                    ErrorMessage    = j.ErrorMessage,
                    FailedRecordCount = j.FailedCount,
                    FailedAt        = j.CompletedAt ?? j.UpdatedAt
                }).ToList()
            };

            return Ok(response);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error retrieving failures for bulk run {BulkRunId}", bulkRunId);
            return StatusCode(500, "An error occurred while retrieving bulk run failures");
        }
    }

    /// <summary>
    /// M2: Re-run all failed jobs in a bulk run.
    /// Resets each Failed job back to Pending and republishes it to Kafka.
    /// Safe to call multiple times — the job processor's idempotency check skips
    /// any job that is no longer Pending by the time it is consumed.
    /// </summary>
    [HttpPost("bulk-runs/{bulkRunId:guid}/rerun")]
    [ApiKeyAuthorize("initiate")]
    [ProducesResponseType(typeof(BulkRunFailuresResponse), StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<BulkRunFailuresResponse>> RerunBulkRunFailures(
        Guid bulkRunId,
        CancellationToken cancellationToken)
    {
        try
        {
            var run = await bulkOrchestrator.GetBulkRunStatusAsync(bulkRunId, cancellationToken);
            if (run == null)
                return NotFound($"Bulk run {bulkRunId} not found");

            var failedJobs = await bulkRepository.GetFailedJobsByBulkRunAsync(bulkRunId, cancellationToken);
            if (failedJobs.Count == 0)
                return Accepted(new BulkRunFailuresResponse { BulkRunId = bulkRunId, TotalFailedJobs = 0 });

            logger.LogInformation(
                "Re-running {Count} failed jobs for bulk run {BulkRunId}",
                failedJobs.Count, bulkRunId);

            var requeued = new List<FailedJobSummary>();
            foreach (var job in failedJobs)
            {
                try
                {
                    job.Status    = MigrationStatus.Pending;
                    job.UpdatedAt = DateTime.UtcNow;
                    await repository.UpdateMigrationJobAsync(job, cancellationToken);

                    await jobPublisher.PublishMigrationJobAsync(new MigrationJobMessage
                    {
                        MigrationId     = job.MigrationId,
                        ClientId        = job.ClientId,
                        Entities        = job.Entities,
                        FilterStartDate = job.FilterStartDate,
                        FilterEndDate   = job.FilterEndDate,
                        RequestedAt     = DateTime.UtcNow
                    }, cancellationToken);

                    requeued.Add(new FailedJobSummary
                    {
                        MigrationId = job.MigrationId,
                        ClientId    = job.ClientId,
                        Entities    = job.Entities,
                        Phase       = job.Phase ?? 0
                    });
                }
                catch (Exception ex)
                {
                    logger.LogError(ex,
                        "Failed to requeue job {MigrationId} (client={ClientId}) — skipping",
                        job.MigrationId, job.ClientId);
                }
            }

            logger.LogInformation(
                "Bulk run {BulkRunId}: {Requeued}/{Total} failed jobs re-queued",
                bulkRunId, requeued.Count, failedJobs.Count);

            return Accepted(new BulkRunFailuresResponse
            {
                BulkRunId      = bulkRunId,
                TotalFailedJobs = requeued.Count,
                FailedJobs      = requeued
            });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error re-running failures for bulk run {BulkRunId}", bulkRunId);
            return StatusCode(500, "An error occurred while re-running bulk run failures");
        }
    }

    private static BulkRunStatusResponse BuildBulkRunResponse(
        Core.Models.Domain.BulkMigrationRun run,
        string message) => new()
    {
        BulkRunId      = run.BulkRunId,
        Status         = run.Status.ToString(),
        CurrentPhase   = run.CurrentPhase,
        TotalClients   = run.ClientIds.Count,
        Phase1JobCount = run.Phase1JobCount,
        Phase2JobCount = run.Phase2JobCount,
        Phase3JobCount = run.Phase3JobCount,
        CreatedAt      = run.CreatedAt,
        CompletedAt    = run.CompletedAt,
        Message        = message
    };

    private static string GetBulkRunMessage(Core.Models.Domain.BulkMigrationRun run) =>
        run.Status switch
        {
            Core.Models.Domain.BulkRunStatus.Phase1Running =>
                $"Phase 1 in progress (Person, Event, Product, Client, Article) — {run.Phase1JobCount} jobs",
            Core.Models.Domain.BulkRunStatus.Phase2Running =>
                $"Phase 2 in progress (Invoice, Order, Membership, EventRegistration) — {run.Phase2JobCount} jobs",
            Core.Models.Domain.BulkRunStatus.Phase3Running =>
                $"Phase 3 in progress (Payment) — {run.Phase3JobCount} jobs",
            Core.Models.Domain.BulkRunStatus.Completed =>
                $"All phases complete. Total jobs: {run.Phase1JobCount + run.Phase2JobCount + run.Phase3JobCount}",
            Core.Models.Domain.BulkRunStatus.Failed =>
                "Bulk run failed — check migration job statuses for details",
            _ => run.Status.ToString()
        };

    private ActionResult? ValidateInitiateMigrationRequest(InitiateMigrationRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.ClientId))
        {
            return BadRequest("ClientId is required");
        }

        if (request.Entities == null)
        {
            return StatusCode(500, "An error occurred while initiating the migration");
        }

        if (request.Entities.Count == 0)
        {
            return BadRequest("At least one entity type is required");
        }

        // Reject any entity name that is not registered in the EntityType enum.
        // Unknown entities (e.g. "Donation") have no extractor and would crash the
        // migration job mid-run. Fail fast here with a clear 400 instead.
        var unsupported = request.Entities
            .Where(e => !Enum.TryParse<EntityType>(e, ignoreCase: true, out _))
            .ToList();

        if (unsupported.Count > 0)
        {
            var supported = string.Join(", ", Enum.GetNames<EntityType>());
            return BadRequest(
                $"Unsupported entity type(s): {string.Join(", ", unsupported)}. " +
                $"Supported values are: {supported}");
        }

        if (request.FilterStartDate >= request.FilterEndDate)
        {
            return BadRequest("FilterStartDate must be before FilterEndDate");
        }

        return null;
    }

    private ActionResult? ValidateRetryMigrationRequest(RetryMigrationRequest request)
    {
        bool hasMigrationId = request.MigrationId != Guid.Empty;
        bool hasFailedRecordIds = request.FailedRecordIds?.Count > 0;

        if (!hasMigrationId && !hasFailedRecordIds)
        {
            return BadRequest("Either MigrationId or FailedRecordIds is required");
        }

        if (hasMigrationId && hasFailedRecordIds)
        {
            return BadRequest("Only one of MigrationId or FailedRecordIds should be provided, not both");
        }

        return null;
    }
}
