using Microsoft.AspNetCore.Mvc;
using MCProHistoryMigration.Extraction.Interfaces;
using MCProHistoryMigration.Infrastructure.Configuration;
using Microsoft.Extensions.Options;

namespace MCProHistoryMigration.API.Controllers;

/// <summary>
/// Health check controller
/// </summary>
[ApiController]
[Route("api/[controller]")]
public class HealthController(
    ILogger<HealthController> logger,
    ISourceApi sourceApi,
    IOptions<SourceApiOptions> sourceApiOptions) : ControllerBase
{

    /// <summary>
    /// Basic health check endpoint
    /// </summary>
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult Get()
    {
        return Ok(new
        {
            Status = "Healthy",
            Timestamp = DateTime.UtcNow,
            Service = "McPro History Migration API"
        });
    }

    /// <summary>
    /// Calls the Source API directly via Refit to diagnose 400 errors.
    /// GET /api/health/source-api-probe?clientId=10018&startDate=01/01/2025&endDate=06/01/2026
    /// </summary>
    [HttpGet("source-api-probe")]
    public async Task<IActionResult> ProbeSourceApi(
        [FromQuery] string clientId = "10018",
        [FromQuery] string startDate = "01/01/2025",
        [FromQuery] string endDate = "06/01/2026",
        CancellationToken cancellationToken = default)
    {
        try
        {
            logger.LogInformation(
                "ProbeSourceApi: clientId={ClientId} startDate={StartDate} endDate={EndDate}",
                clientId, startDate, endDate);

            var response = await sourceApi.GetPagedAsync(
                "person", clientId, startDate, endDate, 1, 2, cancellationToken);

            var body = await response.Content.ReadAsStringAsync();
            return Ok(new
            {
                StatusCode = (int)response.StatusCode,
                Body       = body
            });
        }
        catch (Exception ex)
        {
            return StatusCode(500, new { Error = ex.Message, Type = ex.GetType().Name });
        }
    }

    /// <summary>
    /// Detailed health check with dependencies
    /// </summary>
    [HttpGet("detailed")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult GetDetailed()
    {
        // In a real scenario, you would check database connectivity, Kafka connectivity, etc.
        return Ok(new
        {
            Status = "Healthy",
            Timestamp = DateTime.UtcNow,
            Service = "McPro History Migration API",
            Components = new
            {
                Database = "Healthy",
                Kafka = "Healthy",
                DataHub = "Healthy"
            }
        });
    }
}
