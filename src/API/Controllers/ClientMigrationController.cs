using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using MCProHistoryMigration.Core.Interfaces;
using MCProHistoryMigration.Core.Models;

namespace MCProHistoryMigration.API.Controllers;

[ApiController]
[Route("api/v1/migrations/clients")] // updated base route
public class ClientMigrationController(IClientMigrationService migrateService, ILogger<ClientMigrationController> logger) : ControllerBase
{

    // Initiate full client migration sync across all schools
    [HttpPost("initiate")]
    [ApiKeyAuthorize("initiate")]
    public async Task<IActionResult> Initiate([FromQuery][BindRequired] string env, CancellationToken ct = default)
    {
        logger.LogInformation("Initiating migration for Client entities");
        return await HandleMigrationAsync(() => migrateService.SyncAllClientsAsync(env, ct),
            onSuccess: result => StatusCode(result.StatusCode, new
            {
                message = "Client migration completed",
                processed = result.ProcessedCount,
                created = result.CreatedCount,
                existing = result.ExistingCount,
                skipped = result.SkippedCount,
                failures = result.FailureCount
            }),
            onError: (result, ex) => StatusCode(500, new { message = "Client migration failed", error = ex?.Message ?? result?.Error })
        );
    }

    // Initiate client migration for a specific school id (int_schoolID)
    [HttpPost("initiate/{id:int}")]
    [ApiKeyAuthorize("initiate")]
    public async Task<IActionResult> InitiateByIdAsync([FromRoute] int id, [FromQuery][BindRequired] string env, CancellationToken ct = default)
    {
        logger.LogInformation("Initiating migration for Client entity with ClientId {Id}", id);
        return await HandleMigrationAsync(() => migrateService.SyncClientByIdAsync(env, id, ct),
            onSuccess: result =>
            {
                var message = result.StatusCode == 201 ? "Client created" : "Client found";
                return StatusCode(result.StatusCode, new { message, mdpclientId = result.MdpClientId });
            },
            onError: (result, ex) => StatusCode(500, new { message = "Client migration failed", id, error = ex?.Message ?? result?.Error })
        );
    }

    // Helper method for consistent migration handling
    private async Task<IActionResult> HandleMigrationAsync(
        Func<Task<ClientOperationResult>> migrationFunc,
        Func<ClientOperationResult, IActionResult> onSuccess,
        Func<ClientOperationResult?, Exception?, IActionResult> onError)
    {
        ClientOperationResult? result = null;
        try
        {
            result = await migrationFunc();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unhandled error during client migration");
            return onError(result, ex);
        }

        if (result != null && result.Success)
        {
            return onSuccess(result);
        }

        return onError(result, null);
    }
}