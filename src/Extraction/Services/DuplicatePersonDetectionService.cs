using Microsoft.Extensions.Options;
using MCProHistoryMigration.Common;
using MCProHistoryMigration.Core.Interfaces.Repositories;
using MCProHistoryMigration.Core.Models.Domain;
using MCProHistoryMigration.Extraction.Extractors;
using MCProHistoryMigration.Infrastructure.Configuration;

namespace MCProHistoryMigration.Extraction.Services;

/// <summary>
/// Service for detecting and storing duplicate person records from source database
/// Duplicates are identified based on firstName, lastName, and email
/// </summary>
public class DuplicatePersonDetectionService
{
    private readonly PersonExtractor _personExtractor;
    private readonly IMigrationRepository _repository;
    private readonly ILogger<DuplicatePersonDetectionService> _logger;
    private readonly Guid _productId;
    private readonly CommonHelper _commonHelper;

    public DuplicatePersonDetectionService(
        PersonExtractor personExtractor,
        IMigrationRepository repository,
        ILogger<DuplicatePersonDetectionService> logger,
        IOptions<DataHubOptions> dataHubOptions,
        CommonHelper commonHelper)
    {
        _personExtractor = personExtractor;
        _repository = repository;
        _logger = logger;
        _productId = Guid.TryParse(dataHubOptions?.Value?.ProductId, out var pid) ? pid : Guid.Empty;
        _commonHelper = commonHelper;
    }

    /// <summary>
    /// Detect and store duplicate person records for a specific client
    /// Duplicates are marked with IsDuplicate = true and DataHubId = null
    /// </summary>
    /// <param name="clientId">Client ID (intClientID_fk)</param>
    /// <param name="startDate">Filter start date</param>
    /// <param name="endDate">Filter end date</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>Number of duplicate records stored</returns>
    public async Task<int> DetectAndStoreDuplicatesAsync(
        string clientId,
        DateTime startDate,
        DateTime endDate,
        CancellationToken cancellationToken = default)
    {
        try
        {
            _logger.LogInformation(
                "Starting duplicate person detection for ClientId: {ClientId}, Date range: {StartDate} - {EndDate}",
                clientId, startDate, endDate);

            // Get MDP Client GUID from CommonHelper (with caching)
            var mdpClientGuid = await _commonHelper.GetMdpClientGuidAsync(clientId, cancellationToken);
            if (mdpClientGuid == Guid.Empty)
            {
                _logger.LogError(
                    "MDP Client GUID not found for ClientId {ClientId} — skipping duplicate person detection. Ensure VPN is active and tblMDPClientConfig has a record for this client.",
                    clientId);
            }

            // Get count of duplicates
            var duplicateCount = await _personExtractor.GetDuplicateCountAsync(
                clientId,
                startDate,
                endDate,
                cancellationToken);

            if (duplicateCount == 0)
            {
                _logger.LogInformation("No duplicate person records found for ClientId: {ClientId}", clientId);
                return 0;
            }

            _logger.LogInformation(
                "Found {DuplicateCount} duplicate person records for ClientId: {ClientId}. Fetching details...",
                duplicateCount, clientId);

            // Get duplicate records
            var duplicateRecords = await _personExtractor.GetDuplicatePersonRecordsAsync(
                clientId,
                startDate,
                endDate,
                cancellationToken);

            if (!duplicateRecords.Any())
            {
                _logger.LogWarning("No duplicate records returned despite count being {Count}", duplicateCount);
                return 0;
            }

            _logger.LogInformation(
                "Retrieved {Count} duplicate person records from database for ClientId: {ClientId}",
                duplicateRecords.Count, clientId);

            // Convert to PersonDataHubIdMapping with IsDuplicate = true
            var duplicateMappings = duplicateRecords.Select(person => new PersonDataHubIdMapping
            {
                ProductId = _productId,
                MdpClientId = mdpClientGuid,  // Use cached GUID from CommonHelper
                ExternalKey = person.ExternalId.ToString(),
                FirstName = person.FirstName,
                LastName = person.LastName,
                Email = person.PrimaryEmail,
                IsDuplicate = true,
                DataHubId = null, // No DataHub ID for duplicates
                CreatedOn = DateTime.UtcNow
            }).ToList();

            _logger.LogInformation(
                "Converted {Count} duplicate records to PersonDataHubIdMapping objects. Attempting to insert...",
                duplicateMappings.Count);

            // Store duplicate mappings in database
            await _repository.InsertDuplicatePersonMappingsAsync(duplicateMappings, cancellationToken);

            _logger.LogInformation(
                "Successfully completed InsertDuplicatePersonMappingsAsync for {Count} duplicate person records for ClientId: {ClientId}",
                duplicateMappings.Count, clientId);

            return duplicateMappings.Count;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Error detecting and storing duplicate person records for ClientId: {ClientId}",
                clientId);
            throw;
        }
    }
}
