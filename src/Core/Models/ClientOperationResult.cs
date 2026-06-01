using System.Net;

namespace MCProHistoryMigration.Core.Models;

public class ClientOperationResult
{
    public bool Success { get; init; }
    public int StatusCode { get; init; }
    public string? MdpClientId { get; init; }
    public string? Error { get; init; }

    public int? ProcessedCount { get; init; }
    public int? FailureCount { get; init; }
    public int? CreatedCount { get; init; }
    public int? ExistingCount { get; init; }
    public int? SkippedCount { get; init; }

    public static ClientOperationResult Ok(string? mdpClientId = null)
        => new() { Success = true, StatusCode = (int)HttpStatusCode.OK, MdpClientId = mdpClientId };

    public static ClientOperationResult Created(string mdpClientId)
        => new() { Success = true, StatusCode = (int)HttpStatusCode.Created, MdpClientId = mdpClientId };

    public static ClientOperationResult NotFound(string message)
        => new() { Success = false, StatusCode = (int)HttpStatusCode.NotFound, Error = message };

    public static ClientOperationResult BadRequest(string message)
        => new() { Success = false, StatusCode = (int)HttpStatusCode.BadRequest, Error = message };

    public static ClientOperationResult Failure(HttpStatusCode statusCode, string message)
        => new() { Success = false, StatusCode = (int)statusCode, Error = message };

    public static ClientOperationResult Failure(int statusCode, string message)
        => new() { Success = false, StatusCode = statusCode, Error = message };
}
