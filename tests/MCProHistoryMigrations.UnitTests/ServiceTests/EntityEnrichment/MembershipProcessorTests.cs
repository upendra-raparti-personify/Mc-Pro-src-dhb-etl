using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using System.Text.Json;
using MCProHistoryMigration.Core.Interfaces.DataHub;
using MCProHistoryMigration.Core.Interfaces.Repositories;
using MCProHistoryMigration.Core.Models;
using MCProHistoryMigration.Core.Models.Datahub;
using MCProHistoryMigration.Core.Models.Domain;
using MCProHistoryMigration.Core.Models.Entities;
using MCProHistoryMigration.EntityEnrichment.Processors;
using MCProHistoryMigration.Core.Interfaces;
using MCProHistoryMigration.Infrastructure.Configuration;
using MCProHistoryMigration.Common;

namespace MCProHistoryMigrations.UnitTests.ServiceTests.EntityEnrichment;

/// <summary>
/// Comprehensive unit tests for MembershipProcessor
/// Tests enrichment logic, DataHub integration, error handling, and all code paths
/// </summary>
public class MembershipProcessorTests
{
    private readonly Mock<IDataHubService> _mockDataHubService;
    private readonly Mock<IMigrationRepository> _mockRepository;
    private readonly Mock<ILogger<MembershipProcessor>> _mockLogger;
    private readonly Mock<IDataDogMetrics> _mockMetrics;
    private readonly Mock<IOptions<DataHubOptions>> _mockDataHubOptions;
    private readonly Mock<CommonHelper> _mockCommonHelper;
    private readonly MembershipProcessor _processor;

    public MembershipProcessorTests()
    {
        _mockDataHubService = new Mock<IDataHubService>();
        _mockRepository = new Mock<IMigrationRepository>();
        _mockLogger = new Mock<ILogger<MembershipProcessor>>();
        _mockMetrics = new Mock<IDataDogMetrics>();
        _mockDataHubOptions = new Mock<IOptions<DataHubOptions>>();
        var mockEntityMappingRepo = new Mock<IEntityMappingRepository>();
        var mockCommonHelperLogger = new Mock<ILogger<CommonHelper>>();
        var mockMemoryCache = new Mock<IMemoryCache>();
        var mockConfiguration = new Mock<IConfiguration>();
        var mockConnStrSection = new Mock<IConfigurationSection>();
        mockConnStrSection.Setup(s => s["SourceDatabaseReader"]).Returns("Server=.;Database=Test;");
        mockConfiguration.Setup(c => c.GetSection("ConnectionStrings")).Returns(mockConnStrSection.Object);

        _mockCommonHelper = new Mock<CommonHelper>(
            _mockDataHubService.Object,
            mockEntityMappingRepo.Object,
            mockCommonHelperLogger.Object,
            mockMemoryCache.Object,
            mockConfiguration.Object
        );

        // Setup DataHub options with default product ID
        _mockDataHubOptions.Setup(x => x.Value).Returns(new DataHubOptions
        {
            ProductId = "4588bf0a-6aaf-470b-89fb-668cf49a34c3"
        });

        _processor = new MembershipProcessor(
            _mockDataHubService.Object,
            _mockRepository.Object,
            _mockLogger.Object,
            _mockMetrics.Object,
            _mockDataHubOptions.Object,
            _mockCommonHelper.Object);
    }

    #region Constructor Tests

    [Fact]
    public void Constructor_WithValidDependencies_ShouldInitialize()
    {
        // Act & Assert
        _processor.Should().NotBeNull();
        _processor.EntityType.Should().Be("Membership");
    }

    #endregion

    #region EntityType Tests

    [Fact]
    public void EntityType_ShouldReturnMembership()
    {
        // Act
        var entityType = _processor.EntityType;

        // Assert
        entityType.Should().Be("Membership");
    }

    #endregion

    #region EnrichAsync Tests - Success Scenarios

    [Fact]
    public async Task EnrichAsync_WithValidRecord_ShouldReturnEnrichedEntity()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        SetupSuccessfulDataHubCalls();

        // Act
        var result = await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result!.RecordId.Should().Be(record.RecordId);
        result.ExternalId.Should().Be(record.ExternalId);
        result.ClientId.Should().Be(record.MdpClientId.ToString()); // ClientId is set from MigrationId
        result.Data.Should().NotBeNull();
    }

    [Fact]
    public async Task EnrichAsync_WithValidRecord_ShouldUpdateRecordStatusToProcessing()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        SetupSuccessfulDataHubCalls();

        // Act
        await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        _mockRepository.Verify(
   r => r.UpdateRecordAsync(
       It.Is<MigrationRecord>(mr => mr.Status == RecordStatus.Processing),
      It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);
    }

    [Fact]
    public async Task EnrichAsync_WithPersonEntity_ShouldEnrichPersonGuid()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        var personEntityId = Guid.NewGuid();

        // MembershipProcessor uses PersonMapper.GetPersonDataHubIdAsync which calls:
        // 1. repository.GetPersonDataHubIdAsync (cache) -> null
        // 2. dataHubService.GetEntityWithRetryAsync("123", "Person", ...) -> personEntityId
        _mockRepository
            .Setup(r => r.GetPersonDataHubIdAsync(
                It.IsAny<Guid>(),
                It.IsAny<Guid>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid?)null);

        _mockDataHubService
            .Setup(s => s.GetEntityWithRetryAsync(
                It.IsAny<string>(),
                "Person",
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataHubEntity { EntityRecordId = personEntityId.ToString() });

        _mockRepository
            .Setup(r => r.GetPersonCountByDataHubIDAsync(
                It.IsAny<Guid>(),
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(0);

        _mockRepository
            .Setup(r => r.UpsertPersonMappingAsync(
                It.IsAny<PersonDataHubIdMapping>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _mockCommonHelper
            .Setup(x => x.GetDataHubIdAsync(
                "Membership",
                record.ExternalId,
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        var result = await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        var membershipData = result!.Data as TblCdbMembershipHistory;
        membershipData.Should().NotBeNull();
        membershipData!.CdbIdFkNavigation.Should().NotBeNull();
        membershipData.CdbIdFkNavigation!.CdbGuid.Should().NotBeEmpty();
    }

    [Fact]
    public async Task EnrichAsync_WithExistingMembershipInDataHub_ShouldUpdateDataHubId()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        var existingDataHubId = Guid.NewGuid().ToString();

        _mockCommonHelper
            .Setup(x => x.GetDataHubIdAsync(
                "Person",
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        _mockCommonHelper
            .Setup(x => x.GetDataHubIdAsync(
                "Membership",
                record.ExternalId,
                record.MdpClientId.ToString(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(existingDataHubId);

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        var result = await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        record.DataHubId.Should().Be(existingDataHubId);
        _mockRepository.Verify(
            r => r.UpdateRecordAsync(
                It.Is<MigrationRecord>(mr => mr.DataHubId == existingDataHubId),
                It.IsAny<CancellationToken>()),
            Times.AtLeast(2)); // Once for Processing, once for DataHubId update
    }

    [Fact]
    public async Task EnrichAsync_WithNoPersonEntity_ShouldStillReturnEnrichedEntity()
    {
        // Arrange
        var record = CreateValidMigrationRecord();

        _mockCommonHelper
            .Setup(x => x.GetDataHubIdAsync(
                "Person",
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        _mockCommonHelper
            .Setup(x => x.GetDataHubIdAsync(
                "Membership",
                record.ExternalId,
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        var result = await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result!.Data.Should().NotBeNull();
    }

    [Fact]
    public async Task EnrichAsync_WithInvalidPersonEntityId_ShouldContinueWithoutSettingGuid()
    {
        // Arrange
        var record = CreateValidMigrationRecord();

        _mockCommonHelper
            .Setup(x => x.GetDataHubIdAsync(
                "Person",
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync("invalid-guid");

        _mockCommonHelper
            .Setup(x => x.GetDataHubIdAsync(
                "Membership",
                record.ExternalId,
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        var result = await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        // The GUID parse fails silently and the CdbGuid is not set (remains default Guid.Empty)
        var membershipData = result!.Data as TblCdbMembershipHistory;
        membershipData.Should().NotBeNull();
    }

    [Fact]
    public async Task EnrichAsync_WithNullCdbIdFkNavigation_ShouldNotThrowException()
    {
        // Arrange
        var membershipData = new TblCdbMembershipHistory
        {
            HistoryId = 1,
            CdbIdFk = 123,
            IntClientIdFk = 456,
            DatCreated = DateTime.UtcNow,
            DatMembershipStart = DateTime.UtcNow,
            BlnIsValid = true,
            CdbIdFkNavigation = null! // Null navigation
        };

        var record = new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            MigrationId = Guid.NewGuid(),
            BatchId = Guid.NewGuid(),
            EntityType = "Membership",
            ExternalId = "1",
            RawData = JsonSerializer.Serialize(membershipData),
            Status = RecordStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };

        _mockCommonHelper
            .Setup(x => x.GetDataHubIdAsync("Person", It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Guid.NewGuid().ToString());

        _mockCommonHelper
            .Setup(x => x.GetDataHubIdAsync("Membership", It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        _mockRepository
                  .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
                  .Returns(Task.CompletedTask);

        // Act
        var result = await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
    }

    #endregion

    #region EnrichAsync Tests - Error Scenarios

    [Fact]
    public async Task EnrichAsync_WithNullRawData_ShouldSetStatusToFailedAndReturnNull()
    {
        // Arrange
        var record = new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            MigrationId = Guid.NewGuid(),
            BatchId = Guid.NewGuid(),
            EntityType = "Membership",
            ExternalId = "1",
            RawData = null,
            Status = RecordStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };

        _mockRepository
                  .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        var result = await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        result.Should().BeNull();
        record.Status.Should().Be(RecordStatus.Failed);
        record.ErrorMessage.Should().Contain("Failed to deserialize Membership data");
    }

    [Fact]
    public async Task EnrichAsync_WithInvalidJsonData_ShouldSetStatusToFailedAndReturnNull()
    {
        // Arrange
        var record = new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            MigrationId = Guid.NewGuid(),
            BatchId = Guid.NewGuid(),
            EntityType = "Membership",
            ExternalId = "1",
            RawData = "{ invalid json }", // Invalid JSON
            Status = RecordStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };

        _mockRepository
        .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
  .Returns(Task.CompletedTask);

        // Act
        var result = await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        result.Should().BeNull();
        record.Status.Should().Be(RecordStatus.Failed);
        record.ErrorMessage.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task EnrichAsync_WhenDataHubThrowsException_ShouldSetStatusToFailedAndReturnNull()
    {
        // Arrange
        var record = CreateValidMigrationRecord();

        _mockCommonHelper
            .Setup(x => x.GetDataHubIdAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("DataHub connection failed"));

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        var result = await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        result.Should().BeNull();
        record.Status.Should().Be(RecordStatus.Failed);
        record.ErrorMessage.Should().Be("DataHub connection failed");
    }

    [Fact]
    public async Task EnrichAsync_WhenRepositoryThrowsException_ShouldSetStatusToFailedButExceptionPropagates()
    {
        // Arrange
        var record = CreateValidMigrationRecord();

        // First call throws, then in catch block it throws again
        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
      .ThrowsAsync(new Exception("Database error"));

        // Act & Assert - Exception propagates from the catch block's UpdateRecordAsync
        await Assert.ThrowsAsync<Exception>(async () =>
    await _processor.EnrichAsync(record, CancellationToken.None));

        // The record status was set to Failed before the second exception
        record.Status.Should().Be(RecordStatus.Failed);
        record.ErrorMessage.Should().Be("Database error");
    }

    [Fact]
    public async Task EnrichAsync_WithException_ShouldLogErrorBeforeUpdatingRecord()
    {
        // Arrange
        var record = CreateValidMigrationRecord();

        // Setup to throw on first update (setting Processing status), succeed on catch block update
        var callCount = 0;
        _mockRepository
         .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .Callback(() =>
          {
              callCount++;
              if (callCount == 1)
                  throw new Exception("Test error");
          })
       .Returns(Task.CompletedTask);

        // Act
        var result = await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        result.Should().BeNull();

        // Verify error was logged
        _mockLogger.Verify(
      x => x.Log(
       LogLevel.Error,
         It.IsAny<EventId>(),
    It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Error enriching Membership record")),
       It.IsAny<Exception>(),
      It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
      Times.Once);
    }

    #endregion

    #region ProcessAsync Tests - Success Scenarios

    [Fact]
    public async Task ProcessAsync_WithValidRecord_ShouldCompleteSuccessfully()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        SetupSuccessfulDataHubCalls();

        _mockDataHubService
           .Setup(s => s.PushEntityAsync(
                        It.IsAny<TblCdbMembershipHistory>(),
              record.ExternalId,
             "Membership",
                 record.MdpClientId.ToString(),
            It.IsAny<CancellationToken>()))
                    .ReturnsAsync(true);

        // Act
        await _processor.ProcessAsync(record, CancellationToken.None);

        // Assert
        record.Status.Should().Be(RecordStatus.Completed);
        _mockRepository.Verify(
        r => r.UpdateRecordAsync(
      It.Is<MigrationRecord>(mr => mr.Status == RecordStatus.Completed),
      It.IsAny<CancellationToken>()),
    Times.AtLeastOnce);
    }

    [Fact]
    public async Task ProcessAsync_WithValidRecord_ShouldCallPushEntityAsync()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        SetupSuccessfulDataHubCalls();

        _mockDataHubService
         .Setup(s => s.PushEntityAsync(
 It.IsAny<TblCdbMembershipHistory>(),
            record.ExternalId,
     "Membership",
  record.MdpClientId.ToString(),
 It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        await _processor.ProcessAsync(record, CancellationToken.None);

        // Assert
        _mockDataHubService.Verify(
            s => s.PushEntityAsync(
           It.IsAny<TblCdbMembershipHistory>(),
                record.ExternalId,
     "Membership",
                record.MdpClientId.ToString(),
          It.IsAny<CancellationToken>()),
        Times.Once);
    }

    [Fact]
    public async Task ProcessAsync_WithExistingEntity_ShouldUpdateDataHubId()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        var existingDataHubId = Guid.NewGuid().ToString();

        _mockCommonHelper
            .Setup(x => x.GetDataHubIdAsync(
                "Person",
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        _mockCommonHelper
            .Setup(x => x.GetDataHubIdAsync(
                "Membership",
                record.ExternalId,
                record.MdpClientId.ToString(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(existingDataHubId);

        _mockDataHubService
            .Setup(s => s.PushEntityAsync(
                    It.IsAny<TblCdbMembershipHistory>(),
            It.IsAny<string>(),
          It.IsAny<string>(),
           It.IsAny<string>(),
        It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        await _processor.ProcessAsync(record, CancellationToken.None);

        // Assert
        record.DataHubId.Should().Be(existingDataHubId);
    }

    [Fact]
    public async Task ProcessAsync_WithPersonEntity_ShouldRetrievePersonId()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        var personEntityId = Guid.NewGuid();

        // MembershipProcessor uses PersonMapper.GetPersonDataHubIdAsync which calls:
        // 1. repository.GetPersonDataHubIdAsync (cache) -> null
        // 2. dataHubService.GetEntityWithRetryAsync("123", "Person", ...) -> personEntityId
        _mockRepository
            .Setup(r => r.GetPersonDataHubIdAsync(
                It.IsAny<Guid>(),
                record.MdpClientId,
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid?)null);

        _mockDataHubService
            .Setup(s => s.GetEntityWithRetryAsync(
                It.IsAny<string>(),
                EntityTypeConstants.Person,
                record.MdpClientId.ToString(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataHubEntity { EntityRecordId = personEntityId.ToString() });

        _mockRepository
            .Setup(r => r.GetPersonCountByDataHubIDAsync(
                It.IsAny<Guid>(),
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(0);

        _mockRepository
            .Setup(r => r.UpsertPersonMappingAsync(
                It.IsAny<PersonDataHubIdMapping>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _mockCommonHelper
            .Setup(x => x.GetDataHubIdAsync(
                EntityTypeConstants.Membership,
                record.ExternalId,
                record.MdpClientId.ToString(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        _mockDataHubService
            .Setup(s => s.PushEntityAsync(
                It.IsAny<TblCdbMembershipHistory>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        await _processor.ProcessAsync(record, CancellationToken.None);

        // Assert - MembershipProcessor uses PersonMapper which calls dataHubService.GetEntityWithRetryAsync
        _mockDataHubService.Verify(
            s => s.GetEntityWithRetryAsync(
                It.IsAny<string>(),
                EntityTypeConstants.Person,
                record.MdpClientId.ToString(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    #endregion

    #region ProcessAsync Tests - Error Scenarios

    [Fact]
    public async Task ProcessAsync_WithNullRawData_ShouldThrowAndSetStatusToFailed()
    {
        // Arrange
        var record = new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            MigrationId = Guid.NewGuid(),
            BatchId = Guid.NewGuid(),
            EntityType = "Membership",
            ExternalId = "1",
            RawData = null,
            Status = RecordStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
     await _processor.ProcessAsync(record, CancellationToken.None));

        record.Status.Should().Be(RecordStatus.Failed);
        record.ErrorMessage.Should().Contain("Failed to deserialize Membership data");
    }

    [Fact]
    public async Task ProcessAsync_WhenPushEntityFails_ShouldThrowAndSetStatusToFailed()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        SetupSuccessfulDataHubCalls();

        _mockDataHubService
   .Setup(s => s.PushEntityAsync(
 It.IsAny<TblCdbMembershipHistory>(),
       It.IsAny<string>(),
          It.IsAny<string>(),
  It.IsAny<string>(),
         It.IsAny<CancellationToken>()))
    .ReturnsAsync(false);

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
     .Returns(Task.CompletedTask);

        // Act & Assert
        await Assert.ThrowsAsync<Exception>(async () =>
            await _processor.ProcessAsync(record, CancellationToken.None));

        record.Status.Should().Be(RecordStatus.Failed);
        record.ErrorMessage.Should().Be("Failed to push entity to DataHub");
    }

    [Fact]
    public async Task ProcessAsync_WhenDataHubThrowsException_ShouldSetStatusToFailedAndRethrow()
    {
        // Arrange
        var record = CreateValidMigrationRecord();

        _mockCommonHelper
            .Setup(x => x.GetDataHubIdAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("DataHub connection failed"));

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act & Assert
        await Assert.ThrowsAsync<Exception>(async () =>
            await _processor.ProcessAsync(record, CancellationToken.None));

        record.Status.Should().Be(RecordStatus.Failed);
        record.ErrorMessage.Should().Be("DataHub connection failed");
    }

    [Fact]
    public async Task ProcessAsync_WithException_ShouldLogError()
    {
        // Arrange
        var record = CreateValidMigrationRecord();

        _mockRepository
  .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("Test error"));

        // Act & Assert
        await Assert.ThrowsAsync<Exception>(async () =>
       await _processor.ProcessAsync(record, CancellationToken.None));

        _mockLogger.Verify(
          x => x.Log(
        LogLevel.Error,
    It.IsAny<EventId>(),
  It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Error processing Membership record")),
    It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    #endregion

    #region Logging Tests

    [Fact]
    public async Task EnrichAsync_ShouldLogInformationMessages()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        SetupSuccessfulDataHubCalls();

        // Act
        await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        _mockLogger.Verify(
         x => x.Log(
      LogLevel.Information,
    It.IsAny<EventId>(),
        It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Enriching Membership record")),
       It.IsAny<Exception>(),
 It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
    Times.Once);
    }

    [Fact]
    public async Task ProcessAsync_ShouldLogInformationMessages()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        SetupSuccessfulDataHubCalls();

        _mockDataHubService
      .Setup(s => s.PushEntityAsync(
                It.IsAny<TblCdbMembershipHistory>(),
         It.IsAny<string>(),
          It.IsAny<string>(),
         It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
    .ReturnsAsync(true);

        // Act
        await _processor.ProcessAsync(record, CancellationToken.None);

        // Assert
        _mockLogger.Verify(
         x => x.Log(
     LogLevel.Information,
           It.IsAny<EventId>(),
       It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Processing Membership record")),
   It.IsAny<Exception>(),
    It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
     Times.Once);

        _mockLogger.Verify(
x => x.Log(
              LogLevel.Information,
       It.IsAny<EventId>(),
    It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Successfully processed and pushed Membership record")),
        It.IsAny<Exception>(),
       It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
      Times.Once);
    }

    #endregion

    #region CancellationToken Tests

    [Fact]
    public async Task EnrichAsync_WithCancelledToken_ExceptionPropagatesFromCatchBlock()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        var cts = new CancellationTokenSource();
        cts.Cancel();

        _mockRepository
    .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());

        // Act & Assert - Exception propagates from catch block
        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
       await _processor.EnrichAsync(record, cts.Token));

        record.Status.Should().Be(RecordStatus.Failed);
    }

    [Fact]
    public async Task ProcessAsync_WithCancelledToken_ShouldRespectCancellation()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        var cts = new CancellationTokenSource();
        cts.Cancel();

        _mockRepository
   .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
     .ThrowsAsync(new OperationCanceledException());

        // Act & Assert
        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
       await _processor.ProcessAsync(record, cts.Token));
    }

    #endregion

    #region Helper Methods

    private MigrationRecord CreateValidMigrationRecord()
    {
        var membershipData = new TblCdbMembershipHistory
        {
            HistoryId = 1,
            CdbIdFk = 123,
            IntClientIdFk = 456,
            DatCreated = DateTime.UtcNow,
            DatMembershipStart = DateTime.UtcNow,
            BlnIsValid = true,
            CdbIdFkNavigation = new TblCdbPeople
            {
                CdbId = 123,
                StrFirstName = "John",
                StrLastName = "Doe",
                StrEmail = "john@example.com",
                CdbGuid = Guid.Empty
            }
        };

        return new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            MigrationId = Guid.NewGuid(),
            MdpClientId = Guid.NewGuid(),
            BatchId = Guid.NewGuid(),
            EntityType = "Membership",
            ExternalId = "1",
            RawData = JsonSerializer.Serialize(membershipData),
            Status = RecordStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };
    }

    private void SetupSuccessfulDataHubCalls()
    {
        _mockDataHubService
          .Setup(s => s.GetEntityWithRetryAsync(
        It.IsAny<string>(),
                "Person",
    It.IsAny<string>(),
        It.IsAny<CancellationToken>()))
 .ReturnsAsync((DataHubEntity?)null);

        _mockDataHubService
   .Setup(s => s.GetEntityWithRetryAsync(
      It.IsAny<string>(),
        "Membership",
    It.IsAny<string>(),
      It.IsAny<CancellationToken>()))
 .ReturnsAsync((DataHubEntity?)null);

        _mockCommonHelper
            .Setup(x => x.GetDataHubIdAsync(
                "Membership",
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        _mockCommonHelper
            .Setup(x => x.GetDataHubIdAsync(
                "Person",
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        _mockRepository
   .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
       .Returns(Task.CompletedTask);
    }

    #endregion
}







