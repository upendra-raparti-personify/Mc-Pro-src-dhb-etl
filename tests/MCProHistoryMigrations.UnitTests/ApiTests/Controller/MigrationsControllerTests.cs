using Confluent.Kafka;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;
using Microsoft.Extensions.Options;
using MCProHistoryMigration.API.Controllers;
using MCProHistoryMigration.API.DTOs.Requests;
using MCProHistoryMigration.API.DTOs.Responses;
using MCProHistoryMigration.Core.Interfaces.Messaging;
using MCProHistoryMigration.Core.Interfaces.Orchestration;
using MCProHistoryMigration.Core.Interfaces.Repositories;
using MCProHistoryMigration.Core.Models.Domain;
using MCProHistoryMigration.Extraction.Publisher;
using MCProHistoryMigration.Infrastructure.Configuration;

namespace MCProHistoryMigrations.UnitTests.ApiTests.Controller;

public class MigrationsControllerTests
{
    private readonly Mock<IMigrationOrchestrator> _mockOrchestrator;
    private readonly Mock<IBulkMigrationOrchestrator> _mockBulkOrchestrator;
    private readonly Mock<IMigrationRepository> _mockRepository;
    private readonly Mock<IBulkMigrationRepository> _mockBulkRepository;
    private readonly Mock<IMigrationJobPublisher> _mockJobPublisher;
    private readonly Mock<ILogger<MigrationsController>> _mockLogger;
    private readonly MigrationsController _controller;

    public MigrationsControllerTests()
    {
        _mockOrchestrator = new Mock<IMigrationOrchestrator>();
        _mockBulkOrchestrator = new Mock<IBulkMigrationOrchestrator>();
        _mockRepository = new Mock<IMigrationRepository>();
        _mockBulkRepository = new Mock<IBulkMigrationRepository>();
        _mockJobPublisher = new Mock<IMigrationJobPublisher>();
        _mockLogger = new Mock<ILogger<MigrationsController>>();

        _controller = new MigrationsController(
            _mockOrchestrator.Object,
            _mockBulkOrchestrator.Object,
            _mockRepository.Object,
            _mockBulkRepository.Object,
            _mockJobPublisher.Object,
            Options.Create(new BulkMigrationOptions()),
            _mockLogger.Object);
    }

    #region InitiateMigration Tests

    [Fact]
    public async Task InitiateMigration_WithValidRequest_ReturnsOkWithMigrationResponse()
    {
        // Arrange
        var migrationId = Guid.NewGuid();
        var request = new InitiateMigrationRequest
        {
            ClientId = "test-client",
            Entities = new List<string> { "Person", "Order" },
            FilterStartDate = DateTime.UtcNow.AddDays(-30),
            FilterEndDate = DateTime.UtcNow
        };

        _mockOrchestrator
            .Setup(x => x.InitiateMigrationAsync(
                request.ClientId,
                request.Entities,
                request.FilterStartDate,
                request.FilterEndDate,
                It.IsAny<Guid?>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(migrationId);

        // Act
        var result = await _controller.InitiateMigration(request, CancellationToken.None);

        // Assert
        var okResult = result.Result as OkObjectResult;
        Assert.NotNull(okResult);
        var response = okResult.Value as MigrationResponse;
        Assert.NotNull(response);
        Assert.Equal(migrationId, response.MigrationId);
        Assert.Equal(MigrationStatus.InProgress, response.Status);
        Assert.Equal("Migration initiated successfully", response.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task InitiateMigration_WithEmptyClientId_ReturnsBadRequest(string? clientId)
    {
        // Arrange
        var request = new InitiateMigrationRequest
        {
            ClientId = clientId!,
            Entities = new List<string> { "Person" },
            FilterStartDate = DateTime.UtcNow.AddDays(-30),
            FilterEndDate = DateTime.UtcNow
        };

        // Act
        var result = await _controller.InitiateMigration(request, CancellationToken.None);

        // Assert
        var badRequestResult = result.Result as BadRequestObjectResult;
        Assert.NotNull(badRequestResult);
        Assert.Equal("ClientId is required", badRequestResult.Value);
    }

    [Fact]
    public async Task InitiateMigration_WithNullEntities_ReturnsInternalServerError()
    {
        // Arrange
        var request = new InitiateMigrationRequest
        {
            ClientId = "test-client",
            Entities = null!,
            FilterStartDate = DateTime.UtcNow.AddDays(-30),
            FilterEndDate = DateTime.UtcNow
        };

        // Act
        var result = await _controller.InitiateMigration(request, CancellationToken.None);

        // Assert
        var statusCodeResult = result.Result as ObjectResult;
        Assert.NotNull(statusCodeResult);
        Assert.Equal(500, statusCodeResult.StatusCode);
        Assert.Equal("An error occurred while initiating the migration", statusCodeResult.Value);
    }

    [Fact]
    public async Task InitiateMigration_WithEmptyEntities_ReturnsBadRequest()
    {
        // Arrange
        var request = new InitiateMigrationRequest
        {
            ClientId = "test-client",
            Entities = new List<string>(),
            FilterStartDate = DateTime.UtcNow.AddDays(-30),
            FilterEndDate = DateTime.UtcNow
        };

        // Act
        var result = await _controller.InitiateMigration(request, CancellationToken.None);

        // Assert
        var badRequestResult = result.Result as BadRequestObjectResult;
        Assert.NotNull(badRequestResult);
        Assert.Equal("At least one entity type is required", badRequestResult.Value);
    }

    [Fact]
    public async Task InitiateMigration_WithStartDateAfterEndDate_ReturnsBadRequest()
    {
        // Arrange
        var request = new InitiateMigrationRequest
        {
            ClientId = "test-client",
            Entities = new List<string> { "Person" },
            FilterStartDate = DateTime.UtcNow,
            FilterEndDate = DateTime.UtcNow.AddDays(-30)
        };

        // Act
        var result = await _controller.InitiateMigration(request, CancellationToken.None);

        // Assert
        var badRequestResult = result.Result as BadRequestObjectResult;
        Assert.NotNull(badRequestResult);
        Assert.Equal("FilterStartDate must be before FilterEndDate", badRequestResult.Value);
    }

    [Fact]
    public async Task InitiateMigration_WithStartDateEqualToEndDate_ReturnsBadRequest()
    {
        // Arrange
        var date = DateTime.UtcNow;
        var request = new InitiateMigrationRequest
        {
            ClientId = "test-client",
            Entities = new List<string> { "Person" },
            FilterStartDate = date,
            FilterEndDate = date
        };

        // Act
        var result = await _controller.InitiateMigration(request, CancellationToken.None);

        // Assert
        var badRequestResult = result.Result as BadRequestObjectResult;
        Assert.NotNull(badRequestResult);
        Assert.Equal("FilterStartDate must be before FilterEndDate", badRequestResult.Value);
    }

    [Fact]
    public async Task InitiateMigration_WhenOrchestratorThrows_ReturnsInternalServerError()
    {
        // Arrange
        var request = new InitiateMigrationRequest
        {
            ClientId = "test-client",
            Entities = new List<string> { "Person" },
            FilterStartDate = DateTime.UtcNow.AddDays(-30),
            FilterEndDate = DateTime.UtcNow
        };

        _mockOrchestrator
            .Setup(x => x.InitiateMigrationAsync(
                It.IsAny<string>(),
                It.IsAny<List<string>>(),
                It.IsAny<DateTime>(),
                It.IsAny<DateTime>(),
                It.IsAny<Guid?>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("Database error"));

        // Act
        var result = await _controller.InitiateMigration(request, CancellationToken.None);

        // Assert
        var statusCodeResult = result.Result as ObjectResult;
        Assert.NotNull(statusCodeResult);
        Assert.Equal(500, statusCodeResult.StatusCode);
        Assert.Equal("An error occurred while initiating the migration", statusCodeResult.Value);
    }

    [Fact]
    public async Task InitiateMigration_WithMultipleEntities_CallsOrchestratorWithCorrectParameters()
    {
        // Arrange
        var request = new InitiateMigrationRequest
        {
            ClientId = "test-client",
            Entities = new List<string> { "Person", "Order", "Payment" },
            FilterStartDate = DateTime.UtcNow.AddDays(-30),
            FilterEndDate = DateTime.UtcNow
        };

        // Act
        await _controller.InitiateMigration(request, CancellationToken.None);

        // Assert
        _mockOrchestrator.Verify(
            x => x.InitiateMigrationAsync(
                "test-client",
                It.Is<List<string>>(e => e.Count == 3 && e.Contains("Person") && e.Contains("Order") && e.Contains("Payment")),
                request.FilterStartDate,
                request.FilterEndDate,
                It.IsAny<Guid?>(),
                It.IsAny<int?>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    #endregion

    #region GetMigrationStatus Tests

    [Fact]
    public async Task GetMigrationStatus_WithValidMigrationId_ReturnsOkWithStatusResponse()
    {
        // Arrange
        var migrationId = Guid.NewGuid();
        var statistics = new MigrationStatistics
        {
            MigrationId = migrationId,
            TotalRecords = 1000,
            ProcessedRecords = 750,
            SuccessfulRecords = 700,
            FailedRecords = 50,
            PendingRecords = 250,
            StartedAt = DateTime.UtcNow.AddHours(-2),
            CompletedAt = null
        };

        _mockOrchestrator
            .Setup(x => x.GetMigrationStatusAsync(migrationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(statistics);

        // Act
        var result = await _controller.GetMigrationStatus(migrationId, CancellationToken.None);

        // Assert
        var okResult = result.Result as OkObjectResult;
        Assert.NotNull(okResult);
        var response = okResult.Value as MigrationStatusResponse;
        Assert.NotNull(response);
        Assert.Equal(migrationId, response.MigrationId);
        Assert.Equal(1000, response.TotalRecords);
        Assert.Equal(750, response.ProcessedRecords);
        Assert.Equal(700, response.SuccessfulRecords);
        Assert.Equal(50, response.FailedRecords);
        Assert.Equal(250, response.PendingRecords);
        Assert.Equal(statistics.ProgressPercentage, response.ProgressPercentage);
        Assert.Equal(statistics.SuccessRate, response.SuccessRate);
    }

    [Fact]
    public async Task GetMigrationStatus_WithNonExistentMigration_ReturnsNotFound()
    {
        // Arrange
        var migrationId = Guid.NewGuid();

        _mockOrchestrator
            .Setup(x => x.GetMigrationStatusAsync(migrationId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException($"Migration job {migrationId} not found"));

        // Act
        var result = await _controller.GetMigrationStatus(migrationId, CancellationToken.None);

        // Assert
        var notFoundResult = result.Result as NotFoundObjectResult;
        Assert.NotNull(notFoundResult);
        Assert.Equal($"Migration job {migrationId} not found", notFoundResult.Value);
    }

    [Fact]
    public async Task GetMigrationStatus_WhenOrchestratorThrowsGenericException_ReturnsInternalServerError()
    {
        // Arrange
        var migrationId = Guid.NewGuid();

        _mockOrchestrator
            .Setup(x => x.GetMigrationStatusAsync(migrationId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("Database error"));

        // Act
        var result = await _controller.GetMigrationStatus(migrationId, CancellationToken.None);

        // Assert
        var statusCodeResult = result.Result as ObjectResult;
        Assert.NotNull(statusCodeResult);
        Assert.Equal(500, statusCodeResult.StatusCode);
        Assert.Equal("An error occurred while retrieving migration status", statusCodeResult.Value);
    }

    [Fact]
    public async Task GetMigrationStatus_MapsAllStatisticsFieldsCorrectly()
    {
        // Arrange
        var migrationId = Guid.NewGuid();
        var startedAt = DateTime.UtcNow.AddHours(-3);
        var completedAt = DateTime.UtcNow.AddHours(-1);
        var statistics = new MigrationStatistics
        {
            MigrationId = migrationId,
            TotalRecords = 500,
            ProcessedRecords = 500,
            SuccessfulRecords = 480,
            FailedRecords = 20,
            PendingRecords = 0,
            StartedAt = startedAt,
            CompletedAt = completedAt
        };

        _mockOrchestrator
            .Setup(x => x.GetMigrationStatusAsync(migrationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(statistics);

        // Act
        var result = await _controller.GetMigrationStatus(migrationId, CancellationToken.None);

        // Assert
        var okResult = result.Result as OkObjectResult;
        Assert.NotNull(okResult);
        var response = okResult.Value as MigrationStatusResponse;
        Assert.NotNull(response);
        Assert.Equal(startedAt, response.StartedAt);
        Assert.Equal(completedAt, response.CompletedAt);
        Assert.Equal(statistics.Duration, response.Duration);
    }

    #endregion

    #region StopMigration Tests

    [Fact]
    public async Task StopMigration_WithValidMigrationId_ReturnsOkWithStoppedStatus()
    {
        // Arrange
        var migrationId = Guid.NewGuid();
        var request = new StopMigrationRequest { MigrationId = migrationId };

        _mockOrchestrator
            .Setup(x => x.StopMigrationAsync(migrationId, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        var result = await _controller.StopMigration(request, CancellationToken.None);

        // Assert
        var okResult = result.Result as OkObjectResult;
        Assert.NotNull(okResult);
        var response = okResult.Value as MigrationResponse;
        Assert.NotNull(response);
        Assert.Equal(migrationId, response.MigrationId);
        Assert.Equal(MigrationStatus.Stopped, response.Status);
        Assert.Equal("Migration stopped successfully", response.Message);
    }

    [Fact]
    public async Task StopMigration_WithNonExistentMigration_ReturnsBadRequest()
    {
        // Arrange
        var migrationId = Guid.NewGuid();
        var request = new StopMigrationRequest { MigrationId = migrationId };

        _mockOrchestrator
            .Setup(x => x.StopMigrationAsync(migrationId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException($"Migration {migrationId} not found"));

        // Act
        var result = await _controller.StopMigration(request, CancellationToken.None);

        // Assert
        var badRequestResult = result.Result as BadRequestObjectResult;
        Assert.NotNull(badRequestResult);
        Assert.Equal($"Migration {migrationId} not found", badRequestResult.Value);
    }

    [Fact]
    public async Task StopMigration_WithInvalidStatus_ReturnsBadRequest()
    {
        // Arrange
        var migrationId = Guid.NewGuid();
        var request = new StopMigrationRequest { MigrationId = migrationId };

        _mockOrchestrator
            .Setup(x => x.StopMigrationAsync(migrationId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException($"Cannot stop migration {migrationId} with status Completed"));

        // Act
        var result = await _controller.StopMigration(request, CancellationToken.None);

        // Assert
        var badRequestResult = result.Result as BadRequestObjectResult;
        Assert.NotNull(badRequestResult);
        var message = badRequestResult.Value as string;
        Assert.NotNull(message);
        Assert.Contains("Cannot stop migration", message);
    }

    [Fact]
    public async Task StopMigration_WhenOrchestratorThrowsGenericException_ReturnsInternalServerError()
    {
        // Arrange
        var migrationId = Guid.NewGuid();
        var request = new StopMigrationRequest { MigrationId = migrationId };

        _mockOrchestrator
            .Setup(x => x.StopMigrationAsync(migrationId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("Database error"));

        // Act
        var result = await _controller.StopMigration(request, CancellationToken.None);

        // Assert
        var statusCodeResult = result.Result as ObjectResult;
        Assert.NotNull(statusCodeResult);
        Assert.Equal(500, statusCodeResult.StatusCode);
        Assert.Equal("An error occurred while stopping the migration", statusCodeResult.Value);
    }

    [Fact]
    public async Task StopMigration_CallsOrchestratorWithCorrectMigrationId()
    {
        // Arrange
        var migrationId = Guid.NewGuid();
        var request = new StopMigrationRequest { MigrationId = migrationId };

        // Act
        await _controller.StopMigration(request, CancellationToken.None);

        // Assert
        _mockOrchestrator.Verify(
            x => x.StopMigrationAsync(migrationId, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    #endregion

    #region RetryFailedRecords Tests

    [Fact]
    public async Task RetryFailedRecords_WithValidMigrationId_ReturnsOkWithRetryResponse()
    {
        // Arrange
        var migrationId = Guid.NewGuid();
        var request = new RetryMigrationRequest { MigrationId = migrationId };
        var failedRecords = new List<MigrationRecord>
        {
            new() { RecordId = Guid.NewGuid(), Status = RecordStatus.Failed },
            new() { RecordId = Guid.NewGuid(), Status = RecordStatus.Failed },
            new() { RecordId = Guid.NewGuid(), Status = RecordStatus.Failed }
        };

        _mockRepository
            .Setup(x => x.GetFailedRecordsAsync(migrationId, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(failedRecords);

        _mockOrchestrator
            .Setup(x => x.RetryFailedRecordsAsync(migrationId, null, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        var result = await _controller.RetryFailedRecords(request, CancellationToken.None);

        // Assert
        var okResult = result.Result as OkObjectResult;
        Assert.NotNull(okResult);
        var response = okResult.Value as RetryResponse;
        Assert.NotNull(response);
        Assert.Equal(migrationId, response.MigrationId);
        Assert.Equal(3, response.RecordsToRetry);
        Assert.Equal("Retry initiated for 3 failed records", response.Message);
    }

    [Fact]
    public async Task RetryFailedRecords_WithValidFailedRecordIds_ReturnsOkWithRetryResponse()
    {
        // Arrange
        var recordIds = new List<Guid> { Guid.NewGuid(), Guid.NewGuid() };
        var request = new RetryMigrationRequest { FailedRecordIds = recordIds };
        var failedRecords = new List<MigrationRecord>
        {
            new() { RecordId = recordIds[0], Status = RecordStatus.Failed },
            new() { RecordId = recordIds[1], Status = RecordStatus.Failed }
        };

        _mockRepository
            .Setup(x => x.GetFailedRecordsAsync(Guid.Empty, recordIds, It.IsAny<CancellationToken>()))
            .ReturnsAsync(failedRecords);

        _mockOrchestrator
            .Setup(x => x.RetryFailedRecordsAsync(Guid.Empty, recordIds, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        var result = await _controller.RetryFailedRecords(request, CancellationToken.None);

        // Assert
        var okResult = result.Result as OkObjectResult;
        Assert.NotNull(okResult);
        var response = okResult.Value as RetryResponse;
        Assert.NotNull(response);
        Assert.Equal(2, response.RecordsToRetry);
        Assert.Equal("Retry initiated for 2 failed records", response.Message);
    }

    [Fact]
    public async Task RetryFailedRecords_WithNeitherMigrationIdNorRecordIds_ReturnsBadRequest()
    {
        // Arrange
        var request = new RetryMigrationRequest { MigrationId = Guid.Empty, FailedRecordIds = null };

        // Act
        var result = await _controller.RetryFailedRecords(request, CancellationToken.None);

        // Assert
        var badRequestResult = result.Result as BadRequestObjectResult;
        Assert.NotNull(badRequestResult);
        Assert.Equal("Either MigrationId or FailedRecordIds is required", badRequestResult.Value);
    }

    [Fact]
    public async Task RetryFailedRecords_WithEmptyFailedRecordIds_ReturnsBadRequest()
    {
        // Arrange
        var request = new RetryMigrationRequest 
        { 
            MigrationId = Guid.Empty, 
            FailedRecordIds = new List<Guid>() 
        };

        // Act
        var result = await _controller.RetryFailedRecords(request, CancellationToken.None);

        // Assert
        var badRequestResult = result.Result as BadRequestObjectResult;
        Assert.NotNull(badRequestResult);
        Assert.Equal("Either MigrationId or FailedRecordIds is required", badRequestResult.Value);
    }

    [Fact]
    public async Task RetryFailedRecords_WithBothMigrationIdAndRecordIds_ReturnsBadRequest()
    {
        // Arrange
        var request = new RetryMigrationRequest
        {
            MigrationId = Guid.NewGuid(),
            FailedRecordIds = new List<Guid> { Guid.NewGuid() }
        };

        // Act
        var result = await _controller.RetryFailedRecords(request, CancellationToken.None);

        // Assert
        var badRequestResult = result.Result as BadRequestObjectResult;
        Assert.NotNull(badRequestResult);
        Assert.Equal("Only one of MigrationId or FailedRecordIds should be provided, not both", badRequestResult.Value);
    }

    [Fact]
    public async Task RetryFailedRecords_WithNonExistentRecordIds_ReturnsNotFound()
    {
        // Arrange
        var recordIds = new List<Guid> { Guid.NewGuid(), Guid.NewGuid() };
        var request = new RetryMigrationRequest { FailedRecordIds = recordIds };

        _mockRepository
            .Setup(x => x.GetFailedRecordsAsync(Guid.Empty, recordIds, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MigrationRecord>());

        // Act
        var result = await _controller.RetryFailedRecords(request, CancellationToken.None);

        // Assert
        var notFoundResult = result.Result as NotFoundObjectResult;
        Assert.NotNull(notFoundResult);
        Assert.Equal("No matching failed records found for the provided IDs", notFoundResult.Value);
    }

    [Fact]
    public async Task RetryFailedRecords_WhenOrchestratorThrowsInvalidOperationException_ReturnsNotFound()
    {
        // Arrange
        var migrationId = Guid.NewGuid();
        var request = new RetryMigrationRequest { MigrationId = migrationId };

        _mockRepository
            .Setup(x => x.GetFailedRecordsAsync(migrationId, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MigrationRecord> { new() { RecordId = Guid.NewGuid() } });

        _mockOrchestrator
            .Setup(x => x.RetryFailedRecordsAsync(migrationId, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Migration not found"));

        // Act
        var result = await _controller.RetryFailedRecords(request, CancellationToken.None);

        // Assert
        var notFoundResult = result.Result as NotFoundObjectResult;
        Assert.NotNull(notFoundResult);
        Assert.Equal("Migration not found", notFoundResult.Value);
    }

    [Fact]
    public async Task RetryFailedRecords_WhenOrchestratorThrowsGenericException_ReturnsInternalServerError()
    {
        // Arrange
        var migrationId = Guid.NewGuid();
        var request = new RetryMigrationRequest { MigrationId = migrationId };

        _mockRepository
            .Setup(x => x.GetFailedRecordsAsync(migrationId, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MigrationRecord> { new() { RecordId = Guid.NewGuid() } });

        _mockOrchestrator
            .Setup(x => x.RetryFailedRecordsAsync(migrationId, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("Database error"));

        // Act
        var result = await _controller.RetryFailedRecords(request, CancellationToken.None);

        // Assert
        var statusCodeResult = result.Result as ObjectResult;
        Assert.NotNull(statusCodeResult);
        Assert.Equal(500, statusCodeResult.StatusCode);
        Assert.Equal("An error occurred while retrying failed records", statusCodeResult.Value);
    }

    [Fact]
    public async Task RetryFailedRecords_CallsOrchestratorWithMigrationId()
    {
        // Arrange
        var migrationId = Guid.NewGuid();
        var request = new RetryMigrationRequest { MigrationId = migrationId };

        _mockRepository
            .Setup(x => x.GetFailedRecordsAsync(migrationId, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MigrationRecord> { new() { RecordId = Guid.NewGuid() } });

        // Act
        await _controller.RetryFailedRecords(request, CancellationToken.None);

        // Assert
        _mockOrchestrator.Verify(
            x => x.RetryFailedRecordsAsync(migrationId, null, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task RetryFailedRecords_CallsOrchestratorWithRecordIds()
    {
        // Arrange
        var recordIds = new List<Guid> { Guid.NewGuid(), Guid.NewGuid() };
        var request = new RetryMigrationRequest { FailedRecordIds = recordIds };

        _mockRepository
            .Setup(x => x.GetFailedRecordsAsync(Guid.Empty, recordIds, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MigrationRecord> 
            { 
                new() { RecordId = recordIds[0] },
                new() { RecordId = recordIds[1] }
            });

        // Act
        await _controller.RetryFailedRecords(request, CancellationToken.None);

        // Assert
        _mockOrchestrator.Verify(
            x => x.RetryFailedRecordsAsync(
                Guid.Empty, 
                It.Is<List<Guid>>(ids => ids.SequenceEqual(recordIds)),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    #endregion

    #region GetActiveMigrations Tests

    [Fact]
    public async Task GetActiveMigrations_WithActiveMigrations_ReturnsOkWithMigrationList()
    {
        // Arrange
        var migrations = new List<Migration_Jobs>
        {
            new()
            {
                MigrationId = Guid.NewGuid(),
                ClientId = "client-1",
                Entities = new List<string> { "Person", "Order" },
                Status = MigrationStatus.InProgress,
                CreatedAt = DateTime.UtcNow.AddHours(-2)
            },
            new()
            {
                MigrationId = Guid.NewGuid(),
                ClientId = "client-2",
                Entities = new List<string> { "Payment" },
                Status = MigrationStatus.Pending,
                CreatedAt = DateTime.UtcNow.AddHours(-1)
            }
        };

        _mockRepository
            .Setup(x => x.GetActiveMigrationsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(migrations);

        // Act
        var result = await _controller.GetActiveMigrations(CancellationToken.None);

        // Assert
        var okResult = result.Result as OkObjectResult;
        Assert.NotNull(okResult);
        var response = okResult.Value as List<MigrationResponse>;
        Assert.NotNull(response);
        Assert.Equal(2, response.Count);
        Assert.Equal(migrations[0].MigrationId, response[0].MigrationId);
        Assert.Equal(MigrationStatus.InProgress, response[0].Status);
        Assert.Equal(migrations[1].MigrationId, response[1].MigrationId);
        Assert.Equal(MigrationStatus.Pending, response[1].Status);
    }

    [Fact]
    public async Task GetActiveMigrations_WithNoActiveMigrations_ReturnsEmptyList()
    {
        // Arrange
        _mockRepository
            .Setup(x => x.GetActiveMigrationsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Migration_Jobs>());

        // Act
        var result = await _controller.GetActiveMigrations(CancellationToken.None);

        // Assert
        var okResult = result.Result as OkObjectResult;
        Assert.NotNull(okResult);
        var response = okResult.Value as List<MigrationResponse>;
        Assert.NotNull(response);
        Assert.Empty(response);
    }

    [Fact]
    public async Task GetActiveMigrations_WhenRepositoryThrows_ReturnsInternalServerError()
    {
        // Arrange
        _mockRepository
            .Setup(x => x.GetActiveMigrationsAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("Database error"));

        // Act
        var result = await _controller.GetActiveMigrations(CancellationToken.None);

        // Assert
        var statusCodeResult = result.Result as ObjectResult;
        Assert.NotNull(statusCodeResult);
        Assert.Equal(500, statusCodeResult.StatusCode);
        Assert.Equal("An error occurred while retrieving active migrations", statusCodeResult.Value);
    }

    [Fact]
    public async Task GetActiveMigrations_MapsClientIdAndEntitiesCorrectly()
    {
        // Arrange
        var migrations = new List<Migration_Jobs>
        {
            new()
            {
                MigrationId = Guid.NewGuid(),
                ClientId = "test-client",
                Entities = new List<string> { "Person", "Order", "Payment" },
                Status = MigrationStatus.InProgress,
                CreatedAt = DateTime.UtcNow
            }
        };

        _mockRepository
            .Setup(x => x.GetActiveMigrationsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(migrations);

        // Act
        var result = await _controller.GetActiveMigrations(CancellationToken.None);

        // Assert
        var okResult = result.Result as OkObjectResult;
        Assert.NotNull(okResult);
        var response = okResult.Value as List<MigrationResponse>;
        Assert.NotNull(response);
        Assert.Single(response);
        Assert.Contains("test-client", response[0].Message);
        Assert.Contains("Person, Order, Payment", response[0].Message);
    }

    [Fact]
    public async Task GetActiveMigrations_SetsTimestampFromCreatedAt()
    {
        // Arrange
        var createdAt = DateTime.UtcNow.AddHours(-3);
        var migrations = new List<Migration_Jobs>
        {
            new()
            {
                MigrationId = Guid.NewGuid(),
                ClientId = "client-1",
                Entities = new List<string> { "Person" },
                Status = MigrationStatus.InProgress,
                CreatedAt = createdAt
            }
        };

        _mockRepository
            .Setup(x => x.GetActiveMigrationsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(migrations);

        // Act
        var result = await _controller.GetActiveMigrations(CancellationToken.None);

        // Assert
        var okResult = result.Result as OkObjectResult;
        Assert.NotNull(okResult);
        var response = okResult.Value as List<MigrationResponse>;
        Assert.NotNull(response);
        Assert.Equal(createdAt, response[0].Timestamp);
    }

    #endregion

    #region CancellationToken Tests

    [Fact]
    public async Task InitiateMigration_PassesCancellationTokenToOrchestrator()
    {
        // Arrange
        var cts = new CancellationTokenSource();
        var token = cts.Token;
        var request = new InitiateMigrationRequest
        {
            ClientId = "test-client",
            Entities = new List<string> { "Person" },
            FilterStartDate = DateTime.UtcNow.AddDays(-30),
            FilterEndDate = DateTime.UtcNow
        };

        // Act
        await _controller.InitiateMigration(request, token);

        // Assert
        _mockOrchestrator.Verify(
            x => x.InitiateMigrationAsync(
                It.IsAny<string>(),
                It.IsAny<List<string>>(),
                It.IsAny<DateTime>(),
                It.IsAny<DateTime>(),
                It.IsAny<Guid?>(),
                It.IsAny<int?>(),
                token),
            Times.Once);
    }

    [Fact]
    public async Task GetMigrationStatus_PassesCancellationTokenToOrchestrator()
    {
        // Arrange
        var migrationId = Guid.NewGuid();
        var cts = new CancellationTokenSource();
        var token = cts.Token;

        _mockOrchestrator
            .Setup(x => x.GetMigrationStatusAsync(migrationId, token))
            .ReturnsAsync(new MigrationStatistics { MigrationId = migrationId });

        // Act
        await _controller.GetMigrationStatus(migrationId, token);

        // Assert
        _mockOrchestrator.Verify(
            x => x.GetMigrationStatusAsync(migrationId, token),
            Times.Once);
    }

    [Fact]
    public async Task StopMigration_PassesCancellationTokenToOrchestrator()
    {
        // Arrange
        var request = new StopMigrationRequest { MigrationId = Guid.NewGuid() };
        var cts = new CancellationTokenSource();
        var token = cts.Token;

        // Act
        await _controller.StopMigration(request, token);

        // Assert
        _mockOrchestrator.Verify(
            x => x.StopMigrationAsync(request.MigrationId, token),
            Times.Once);
    }

    [Fact]
    public async Task RetryFailedRecords_PassesCancellationTokenToRepository()
    {
        // Arrange
        var request = new RetryMigrationRequest { MigrationId = Guid.NewGuid() };
        var cts = new CancellationTokenSource();
        var token = cts.Token;

        _mockRepository
            .Setup(x => x.GetFailedRecordsAsync(request.MigrationId, null, token))
            .ReturnsAsync(new List<MigrationRecord> { new() { RecordId = Guid.NewGuid() } });

        // Act
        await _controller.RetryFailedRecords(request, token);

        // Assert
        _mockRepository.Verify(
            x => x.GetFailedRecordsAsync(request.MigrationId, null, token),
            Times.Once);
    }

    [Fact]
    public async Task GetActiveMigrations_PassesCancellationTokenToRepository()
    {
        // Arrange
        var cts = new CancellationTokenSource();
        var token = cts.Token;

        _mockRepository
            .Setup(x => x.GetActiveMigrationsAsync(token))
            .ReturnsAsync(new List<Migration_Jobs>());

        // Act
        await _controller.GetActiveMigrations(token);

        // Assert
        _mockRepository.Verify(
            x => x.GetActiveMigrationsAsync(token),
            Times.Once);
    }

    #endregion
}
