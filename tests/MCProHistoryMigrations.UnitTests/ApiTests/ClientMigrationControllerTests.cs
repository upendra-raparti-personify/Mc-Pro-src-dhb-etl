using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;
using MCProHistoryMigration.API.Controllers;
using MCProHistoryMigration.Core.Interfaces;
using MCProHistoryMigration.Core.Models;

namespace MCProHistoryMigrations.UnitTests.ApiTests
{
    // Minimal fake service to avoid external dependencies
    public class FakeClientMigrationService : IClientMigrationService
    {
        public bool AllSchoolsCalled { get; private set; }
        public bool SingleSchoolCalled { get; private set; }
        public string? LastEnv { get; private set; }
        public int? LastSchoolId { get; private set; }

        public async Task<ClientOperationResult> SyncAllSchoolsClientsAsync(string env, CancellationToken ct)
        {
            AllSchoolsCalled = true;
            LastEnv = env;
            await Task.CompletedTask;
            return new ClientOperationResult { Success = true, StatusCode = 200, ProcessedCount = 10, FailureCount = 0 };
        }

        public async Task<ClientOperationResult> SyncClientByIdAsync(string env, int schoolId, CancellationToken ct)
        {
            SingleSchoolCalled = true;
            LastEnv = env;
            LastSchoolId = schoolId;
            await Task.CompletedTask;
            return ClientOperationResult.Ok(mdpClientId: "abc-123");
        }
    }

    public class ClientMigrationControllerTests
    {
        [Fact]
        public async Task Initiate_ReturnsOk_WithMessage()
        {
            var fake = new FakeClientMigrationService();
            IClientMigrationService service = fake;
            ILogger<ClientMigrationController> logger = Mock.Of<ILogger<ClientMigrationController>>();
            var controller = new ClientMigrationController(service, logger);

            var result = await controller.Initiate("dev", CancellationToken.None);
            var obj = Assert.IsType<ObjectResult>(result);
            Assert.Equal(200, obj.StatusCode);
            Assert.NotNull(obj.Value);
            Assert.True(fake.AllSchoolsCalled);
            Assert.Equal("dev", fake.LastEnv);
        }

        [Fact]
        public async Task InitiateById_ReturnsOk_AndCallsService()
        {
            var fake = new FakeClientMigrationService();
            IClientMigrationService service = fake;
            ILogger<ClientMigrationController> logger = Mock.Of<ILogger<ClientMigrationController>>();
            var controller = new ClientMigrationController(service, logger);

            var result = await controller.InitiateByIdAsync(123, "test", CancellationToken.None);
            var obj = Assert.IsType<ObjectResult>(result);
            Assert.Equal(200, obj.StatusCode);
            Assert.NotNull(obj.Value);
            Assert.True(fake.SingleSchoolCalled);
            Assert.Equal(123, fake.LastSchoolId);
            Assert.Equal("test", fake.LastEnv);
        }

        [Fact]
        public async Task Initiate_ReturnsOk_WithExpectedPayload()
        {
            var mock = new Mock<IClientMigrationService>();
            mock.Setup(m => m.SyncAllSchoolsClientsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ClientOperationResult { Success = true, StatusCode = 200, ProcessedCount = 1 });
            ILogger<ClientMigrationController> logger = Mock.Of<ILogger<ClientMigrationController>>();
            var controller = new ClientMigrationController(mock.Object, logger);
            var result = await controller.Initiate("dev", CancellationToken.None) as ObjectResult;

            result.Should().NotBeNull();
            result!.StatusCode.Should().Be(200);
            var value = result.Value!;
            var messageProp = value.GetType().GetProperty("message");
            messageProp!.GetValue(value).Should().Be("Client migration completed");
        }

        [Fact]
        public async Task Initiate_CallsService_WithCorrectEnvAndToken()
        {
            var mock = new Mock<IClientMigrationService>();
            mock.Setup(m => m.SyncAllSchoolsClientsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ClientOperationResult { Success = true, StatusCode = 200 });

            ILogger<ClientMigrationController> logger = Mock.Of<ILogger<ClientMigrationController>>();
            var controller = new ClientMigrationController(mock.Object, logger);
            using var cts = new CancellationTokenSource();
            await controller.Initiate("stage", cts.Token);

            mock.Verify(m => m.SyncAllSchoolsClientsAsync(
                "stage",
                It.Is<CancellationToken>(t => t == cts.Token)), Times.Once);
        }

        [Fact]
        public async Task InitiateById_ReturnsOk_WithExpectedPayload()
        {
            var mock = new Mock<IClientMigrationService>();
            mock.Setup(m => m.SyncClientByIdAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(ClientOperationResult.Ok("id-1"));

            ILogger<ClientMigrationController> logger = Mock.Of<ILogger<ClientMigrationController>>();
            var controller = new ClientMigrationController(mock.Object, logger);
            var result = await controller.InitiateByIdAsync(123, "test", CancellationToken.None) as ObjectResult;

            result.Should().NotBeNull();
            result!.StatusCode.Should().Be(200);
            var value = result.Value!;
            var messageProp = value.GetType().GetProperty("message");
            var idProp = value.GetType().GetProperty("mdpclientId");
            messageProp!.GetValue(value).Should().Be("Client found");
            idProp!.GetValue(value).Should().Be("id-1");
        }

        [Fact]
        public async Task InitiateById_CallsService_WithCorrectParameters()
        {
            var mock = new Mock<IClientMigrationService>();
            mock.Setup(m => m.SyncClientByIdAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(ClientOperationResult.Ok("id-2"));

            ILogger<ClientMigrationController> logger = Mock.Of<ILogger<ClientMigrationController>>();
            var controller = new ClientMigrationController(mock.Object, logger);
            using var cts = new CancellationTokenSource();
            await controller.InitiateByIdAsync(456, "prod", cts.Token);

            mock.Verify(m => m.SyncClientByIdAsync(
                "prod",
                456,
                It.Is<CancellationToken>(t => t == cts.Token)), Times.Once);
        }


        [Fact]
        public void InitiateById_HasExpectedRouteTemplate()
        {
            var method = typeof(ClientMigrationController)
                .GetMethod(nameof(ClientMigrationController.InitiateByIdAsync))!;
            var attr = method.GetCustomAttribute<HttpPostAttribute>();
            attr.Should().NotBeNull();
            attr!.Template.Should().Be("initiate/{id:int}");
        }
    }
}
