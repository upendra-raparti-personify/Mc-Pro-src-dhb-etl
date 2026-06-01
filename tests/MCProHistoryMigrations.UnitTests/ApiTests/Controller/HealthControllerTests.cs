using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;
using MCProHistoryMigration.API.Controllers;

namespace MCProHistoryMigrations.UnitTests.ApiTests.Controller;

public class HealthControllerTests
{
    private readonly Mock<ILogger<HealthController>> _mockLogger;
    private readonly HealthController _controller;

    public HealthControllerTests()
    {
        _mockLogger = new Mock<ILogger<HealthController>>();
        _controller = new HealthController(_mockLogger.Object);
    }

    [Fact]
    public void Get_ReturnsOkResult()
    {
        // Act
        var result = _controller.Get();

        // Assert
        result.Should().NotBeNull();
        result.Should().BeOfType<OkObjectResult>();
    }

    [Fact]
    public void Get_ReturnsHealthyStatus()
    {
        // Act
        var result = _controller.Get() as OkObjectResult;

        // Assert
        result.Should().NotBeNull();
        result!.Value.Should().NotBeNull();
    }

    [Fact]
    public void Get_ReturnsExpectedProperties()
    {
        // Act
        var result = _controller.Get() as OkObjectResult;
        var value = result!.Value;

        // Assert
        value.Should().NotBeNull();

        // Using reflection to check anonymous type properties
        var statusProperty = value!.GetType().GetProperty("Status");
        var timestampProperty = value.GetType().GetProperty("Timestamp");
        var serviceProperty = value.GetType().GetProperty("Service");

        statusProperty.Should().NotBeNull();
        timestampProperty.Should().NotBeNull();
        serviceProperty.Should().NotBeNull();

        statusProperty!.GetValue(value).Should().Be("Healthy");
        serviceProperty!.GetValue(value).Should().Be("McPro History Migration API");

        var timestamp = (DateTime)timestampProperty!.GetValue(value)!;
        timestamp.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Get_ReturnsTimestampInUtc()
    {
        // Act
        var result = _controller.Get() as OkObjectResult;
        var value = result!.Value;

        // Assert
        var timestampProperty = value!.GetType().GetProperty("Timestamp");
        var timestamp = (DateTime)timestampProperty!.GetValue(value)!;

        timestamp.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact]
    public void GetDetailed_ReturnsOkResult()
    {
        // Act
        var result = _controller.GetDetailed();

        // Assert
        result.Should().NotBeNull();
        result.Should().BeOfType<OkObjectResult>();
    }

    [Fact]
    public void GetDetailed_ReturnsHealthyStatus()
    {
        // Act
        var result = _controller.GetDetailed() as OkObjectResult;

        // Assert
        result.Should().NotBeNull();
        result!.Value.Should().NotBeNull();
    }

    [Fact]
    public void GetDetailed_ReturnsExpectedProperties()
    {
        // Act
        var result = _controller.GetDetailed() as OkObjectResult;
        var value = result!.Value;

        // Assert
        value.Should().NotBeNull();

        var statusProperty = value!.GetType().GetProperty("Status");
        var timestampProperty = value.GetType().GetProperty("Timestamp");
        var serviceProperty = value.GetType().GetProperty("Service");
        var componentsProperty = value.GetType().GetProperty("Components");

        statusProperty.Should().NotBeNull();
        timestampProperty.Should().NotBeNull();
        serviceProperty.Should().NotBeNull();
        componentsProperty.Should().NotBeNull();

        statusProperty!.GetValue(value).Should().Be("Healthy");
        serviceProperty!.GetValue(value).Should().Be("McPro History Migration API");
    }

    [Fact]
    public void GetDetailed_ReturnsComponentsStatus()
    {
        // Act
        var result = _controller.GetDetailed() as OkObjectResult;
        var value = result!.Value;

        // Assert
        var componentsProperty = value!.GetType().GetProperty("Components");
        var components = componentsProperty!.GetValue(value);

        components.Should().NotBeNull();

        var databaseProperty = components!.GetType().GetProperty("Database");
        var kafkaProperty = components.GetType().GetProperty("Kafka");
        var dataHubProperty = components.GetType().GetProperty("DataHub");

        databaseProperty.Should().NotBeNull();
        kafkaProperty.Should().NotBeNull();
        dataHubProperty.Should().NotBeNull();

        databaseProperty!.GetValue(components).Should().Be("Healthy");
        kafkaProperty!.GetValue(components).Should().Be("Healthy");
        dataHubProperty!.GetValue(components).Should().Be("Healthy");
    }

    [Fact]
    public void GetDetailed_ReturnsTimestampInUtc()
    {
        // Act
        var result = _controller.GetDetailed() as OkObjectResult;
        var value = result!.Value;

        // Assert
        var timestampProperty = value!.GetType().GetProperty("Timestamp");
        var timestamp = (DateTime)timestampProperty!.GetValue(value)!;
        timestamp.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact]
    public void Get_CanBeCalledMultipleTimes()
    {
        // Act
        var result1 = _controller.Get();
        var result2 = _controller.Get();

        // Assert
        result1.Should().BeOfType<OkObjectResult>();
        result2.Should().BeOfType<OkObjectResult>();
    }

    [Fact]
    public void GetDetailed_CanBeCalledMultipleTimes()
    {
        // Act
        var result1 = _controller.GetDetailed();
        var result2 = _controller.GetDetailed();

        // Assert
        result1.Should().BeOfType<OkObjectResult>();
        result2.Should().BeOfType<OkObjectResult>();
    }
}
