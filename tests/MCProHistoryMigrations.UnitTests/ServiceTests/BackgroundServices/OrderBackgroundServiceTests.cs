using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;
using MCProHistoryMigration.Core.Models;
using MCProHistoryMigration.Core.Interfaces;
using MCProHistoryMigration.Core.Interfaces.DataHub;
using MCProHistoryMigration.Core.Interfaces.Repositories;
using MCProHistoryMigration.Core.Models.Datahub;
using MCProHistoryMigration.Core.Models.Domain;
using MCProHistoryMigration.Core.Models.Entities;
using MCProHistoryMigration.Infrastructure.BackgroundServices;
using MCProHistoryMigration.Infrastructure.Configuration;
using MCProHistoryMigration.Infrastructure.MigrationDatabase;

namespace MCProHistoryMigrations.UnitTests.ServiceTests.BackgroundServices;

public class OrderBackgroundServiceTests
{
    private static IServiceProvider BuildServiceProvider(
        IMigrationRepository repository,
        IDataHubService dataHubService,
        MigrationDbContext dbContext,
        ProductConfig productConfig)
    {
        var services = new ServiceCollection();
        services.AddSingleton(repository);
        services.AddSingleton(dataHubService);
        services.AddSingleton(dbContext);
        services.AddSingleton<IOptions<ProductConfig>>(Options.Create(productConfig));
        services.AddSingleton<IOptions<OrderBackgroundOptions>>(Options.Create(new OrderBackgroundOptions
        {
            Enabled = true,
            IntervalMinutes = 30,
            MaxRecordsPerRun = 1000,
            BatchSize = 50
        }));
        return services.BuildServiceProvider();
    }

    private static MigrationDbContext CreateInMemoryDb()
    {
        var options = new DbContextOptionsBuilder<MigrationDbContext>()
            .Options;
        return new MigrationDbContext(options);
    }

    private static OrderBackgroundService CreateService(
        IServiceProvider sp,
        List<MigrationRecord> seeded,
        List<MigrationRecord>? duplicates = null)
    {
        var logger = Mock.Of<ILogger<OrderBackgroundService>>();
        var options = Options.Create(new OrderBackgroundOptions
        {
            Enabled = true,
            IntervalMinutes = 30,
            MaxRecordsPerRun = 1000,
            BatchSize = 50
        });
        
        var queries = new Mock<IOrderBackgroundRepository>();
        queries.Setup(q => q.GetOrdersMissingInvoiceDataHubIdAsync(It.IsAny<MigrationDbContext>(), It.IsAny<CancellationToken>()))
               .ReturnsAsync(seeded);
        queries.Setup(q => q.GetDuplicateOrdersForExternalIdAsync(It.IsAny<MigrationDbContext>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
               .ReturnsAsync((MigrationDbContext _, string externalId, CancellationToken __) =>
                    (duplicates ?? new List<MigrationRecord>()).Where(r => r.ExternalId == externalId).ToList());
        
        // Create a new service provider that includes the mocked repository
        var mockServiceProvider = new Mock<IServiceProvider>();
        var mockServiceScope = new Mock<IServiceScope>();
        var mockServiceScopeFactory = new Mock<IServiceScopeFactory>();
        
        // Setup the scope factory to return our mocked scope
        mockServiceScopeFactory.Setup(x => x.CreateScope()).Returns(mockServiceScope.Object);
        mockServiceScope.Setup(x => x.ServiceProvider).Returns(sp);
        
        // Setup the root service provider to return the scope factory
        mockServiceProvider.Setup(x => x.GetService(typeof(IServiceScopeFactory))).Returns(mockServiceScopeFactory.Object);
        
        // Also add IOrderBackgroundRepository to the scoped provider
        var enhancedSp = new Mock<IServiceProvider>();
        enhancedSp.Setup(x => x.GetService(typeof(MigrationDbContext))).Returns(sp.GetService(typeof(MigrationDbContext)));
        enhancedSp.Setup(x => x.GetService(typeof(IDataHubService))).Returns(sp.GetService(typeof(IDataHubService)));
        enhancedSp.Setup(x => x.GetService(typeof(IMigrationRepository))).Returns(sp.GetService(typeof(IMigrationRepository)));
        enhancedSp.Setup(x => x.GetService(typeof(IOptions<ProductConfig>))).Returns(sp.GetService(typeof(IOptions<ProductConfig>)));
        enhancedSp.Setup(x => x.GetService(typeof(IOrderBackgroundRepository))).Returns(queries.Object);
        
        mockServiceScope.Setup(x => x.ServiceProvider).Returns(enhancedSp.Object);
        
        var metrics = new Mock<IDataDogMetrics>();
        return new OrderBackgroundService(mockServiceProvider.Object, metrics.Object, logger, options);
    }

    private static TblCustomerOrders NewOrderData(Guid? invoiceGuid = null, Guid? invoiceDhId = null)
    {
        return new TblCustomerOrders
        {
            InvoiceGuid = invoiceGuid,
            InvoiceDataHubId = invoiceDhId
        };
    }

    private static MigrationRecord NewRecord(string externalId, Guid mdpClientId, Guid batchId, Guid migrationId, TblCustomerOrders data, DateTime created, DateTime? processed = null)
    {
        return new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            ExternalId = externalId,
            EntityType = EntityTypeConstants.Order,
            MdpClientId = mdpClientId,
            BatchId = batchId,
            MigrationId = migrationId,
            RawData = data,
            CreatedAt = created,
            ProcessedAt = processed,
            Status = RecordStatus.Pending
        };
    }

    private static async Task InvokeProcessAsync(OrderBackgroundService svc, CancellationToken ct)
    {
        var method = typeof(OrderBackgroundService)
            .GetMethod("ProcessAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        method.Should().NotBeNull("ProcessAsync should exist");
        var task = (Task)method!.Invoke(svc, new object[] { ct })!;
        await task;
    }

    [Fact]
    public async Task ProcessOrdersWithMissingInvoiceId_HasNoRecords_DoesNothing()
    {
        // Arrange
        var repo = new Mock<IMigrationRepository>(MockBehavior.Strict);
        var dataHub = new Mock<IDataHubService>(MockBehavior.Strict);
        var db = CreateInMemoryDb();
        var product = new ProductConfig { Canonicalizers = new() { [EntityTypeConstants.Order] = Guid.NewGuid().ToString() } };
        var sp = BuildServiceProvider(repo.Object, dataHub.Object, db, product);
        var svc = CreateService(sp, new List<MigrationRecord>());

        // Act
        await InvokeProcessAsync(svc, CancellationToken.None);

        // Assert
        repo.VerifyNoOtherCalls();
        dataHub.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ProcessOrdersWithMissingInvoiceId_DeduplicatesByExternalId_UsesLatestProcessed()
    {
        // Arrange
        var repo = new Mock<IMigrationRepository>();
        var dataHub = new Mock<IDataHubService>();
        var db = CreateInMemoryDb();
        var product = new ProductConfig { Canonicalizers = new() { [EntityTypeConstants.Order] = Guid.NewGuid().ToString() } };
        var sp = BuildServiceProvider(repo.Object, dataHub.Object, db, product);

        var clientId = Guid.NewGuid();
        var batchId = Guid.NewGuid();
        var migrationId = Guid.NewGuid();
        var invoiceGuid = Guid.NewGuid();

        // Two records same external, different ProcessedAt -> expect latest picked
        var older = NewRecord("ORD-1", clientId, batchId, migrationId, NewOrderData(invoiceGuid, null), DateTime.UtcNow.AddHours(-3), DateTime.UtcNow.AddHours(-2));
        var newer = NewRecord("ORD-1", clientId, batchId, migrationId, NewOrderData(invoiceGuid, null), DateTime.UtcNow.AddHours(-2), DateTime.UtcNow.AddHours(-1));

        dataHub.Setup(d => d.GetEntityWithRetryAsync(invoiceGuid.ToString(), EntityTypeConstants.Invoice, clientId.ToString(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataHubEntity { EntityRecordId = Guid.NewGuid().ToString() });

        repo.Setup(r => r.UpdateRecordsAsync(It.IsAny<List<MigrationRecord>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        dataHub.Setup(d => d.PushEntitiesBulkWithRetryAsync(It.IsAny<List<EnrichedEntity>>(), It.IsAny<migration_batches>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
               .ReturnsAsync(new BulkDataHubResponse { Success = true });

        var svc = CreateService(sp, new List<MigrationRecord> { older, newer });

        // Act
        await InvokeProcessAsync(svc, CancellationToken.None);

        // Assert
        var invocations = repo.Invocations
            .Where(i => i.Method.Name == nameof(IMigrationRepository.UpdateRecordsAsync))
            .Select(i => i.Arguments[0] as List<MigrationRecord>)
            .Where(l => l != null)
            .ToList();

        invocations.Should().NotBeEmpty();
        invocations.Any(l => l!.Count == 1 && l![0].ExternalId == "ORD-1").Should().BeTrue();
        dataHub.VerifyAll();
    }

    [Fact]
    public async Task ProcessOrdersWithMissingInvoiceId_SkipsWhenNoInvoiceGuid_NoUpdatesOrPush()
    {
        // Arrange
        var repo = new Mock<IMigrationRepository>(MockBehavior.Strict);
        var dataHub = new Mock<IDataHubService>(MockBehavior.Strict);
        var db = CreateInMemoryDb();
        var product = new ProductConfig { Canonicalizers = new() { [EntityTypeConstants.Order] = Guid.NewGuid().ToString() } };
        var sp = BuildServiceProvider(repo.Object, dataHub.Object, db, product);

        var clientId = Guid.NewGuid();
        var batchId = Guid.NewGuid();
        var migrationId = Guid.NewGuid();

        var rec = NewRecord("ORD-2", clientId, batchId, migrationId, NewOrderData(null, null), DateTime.UtcNow);
        var svc = CreateService(sp, new List<MigrationRecord> { rec });

        // Act
        await InvokeProcessAsync(svc, CancellationToken.None);

        // Assert
        repo.VerifyNoOtherCalls();
        dataHub.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ProcessOrdersWithMissingInvoiceId_InvoiceNotFound_NoUpdateNoPush()
    {
        // Arrange
        var repo = new Mock<IMigrationRepository>(MockBehavior.Strict);
        var dataHub = new Mock<IDataHubService>();
        var db = CreateInMemoryDb();
        var product = new ProductConfig { Canonicalizers = new() { [EntityTypeConstants.Order] = Guid.NewGuid().ToString() } };
        var sp = BuildServiceProvider(repo.Object, dataHub.Object, db, product);

        var clientId = Guid.NewGuid();
        var batchId = Guid.NewGuid();
        var migrationId = Guid.NewGuid();
        var invoiceGuid = Guid.NewGuid();
        var rec = NewRecord("ORD-3", clientId, batchId, migrationId, NewOrderData(invoiceGuid, null), DateTime.UtcNow);

        dataHub.Setup(d => d.GetEntityWithRetryAsync(invoiceGuid.ToString(), EntityTypeConstants.Invoice, clientId.ToString(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((DataHubEntity?)null);

        var svc = CreateService(sp, new List<MigrationRecord> { rec });

        // Act
        await InvokeProcessAsync(svc, CancellationToken.None);

        // Assert
        repo.VerifyNoOtherCalls();
        dataHub.Verify(d => d.GetEntityWithRetryAsync(invoiceGuid.ToString(), EntityTypeConstants.Invoice, clientId.ToString(), It.IsAny<CancellationToken>()), Times.Once);
        dataHub.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ProcessOrdersWithMissingInvoiceId_GroupsByClient_PushCalledPerClient()
    {
        // Arrange
        var repo = new Mock<IMigrationRepository>();
        var dataHub = new Mock<IDataHubService>();
        var db = CreateInMemoryDb();
        var product = new ProductConfig { Canonicalizers = new() { [EntityTypeConstants.Order] = Guid.NewGuid().ToString() } };
        var sp = BuildServiceProvider(repo.Object, dataHub.Object, db, product);

        var c1 = Guid.NewGuid();
        var c2 = Guid.NewGuid();
        var batchId = Guid.NewGuid();
        var migrationId = Guid.NewGuid();
        var inv1 = Guid.NewGuid();
        var inv2 = Guid.NewGuid();
        var r1 = NewRecord("ORD-A", c1, batchId, migrationId, NewOrderData(inv1, null), DateTime.UtcNow);
        var r2 = NewRecord("ORD-B", c2, batchId, migrationId, NewOrderData(inv2, null), DateTime.UtcNow);

        dataHub.Setup(d => d.GetEntityWithRetryAsync(inv1.ToString(), EntityTypeConstants.Invoice, c1.ToString(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataHubEntity { EntityRecordId = Guid.NewGuid().ToString() });
        dataHub.Setup(d => d.GetEntityWithRetryAsync(inv2.ToString(), EntityTypeConstants.Invoice, c2.ToString(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataHubEntity { EntityRecordId = Guid.NewGuid().ToString() });

        repo.Setup(r => r.UpdateRecordsAsync(It.IsAny<List<MigrationRecord>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        dataHub.Setup(d => d.PushEntitiesBulkWithRetryAsync(
                It.Is<List<EnrichedEntity>>(l => l.All(e => e.ClientId == c1.ToString())),
                It.Is<migration_batches>(b => b.MdpClientId == c1),
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
               .ReturnsAsync(new BulkDataHubResponse { Success = true })
               .Verifiable();

        dataHub.Setup(d => d.PushEntitiesBulkWithRetryAsync(
                It.Is<List<EnrichedEntity>>(l => l.All(e => e.ClientId == c2.ToString())),
                It.Is<migration_batches>(b => b.MdpClientId == c2),
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
               .ReturnsAsync(new BulkDataHubResponse { Success = true })
               .Verifiable();

        var svc = CreateService(sp, new List<MigrationRecord> { r1, r2 });

        // Act
        await InvokeProcessAsync(svc, CancellationToken.None);

        // Assert
        dataHub.Verify();
    }

    

    [Fact]
    public async Task ProcessOrdersWithMissingInvoiceId_UpdatesOlderDuplicates()
    {
        // Arrange
        var repo = new Mock<IMigrationRepository>();
        var dataHub = new Mock<IDataHubService>();
        var db = CreateInMemoryDb();
        var product = new ProductConfig { Canonicalizers = new() { [EntityTypeConstants.Order] = Guid.NewGuid().ToString() } };
        var sp = BuildServiceProvider(repo.Object, dataHub.Object, db, product);

        var clientId = Guid.NewGuid();
        var batchId = Guid.NewGuid();
        var migrationId = Guid.NewGuid();
        var invoiceGuid = Guid.NewGuid();

        var latest = NewRecord("ORD-9", clientId, batchId, migrationId, NewOrderData(invoiceGuid, null), DateTime.UtcNow.AddMinutes(-5), DateTime.UtcNow.AddMinutes(-1));
        var olderDup = NewRecord("ORD-9", clientId, batchId, migrationId, NewOrderData(invoiceGuid, null), DateTime.UtcNow.AddHours(-2), DateTime.UtcNow.AddHours(-2));

        dataHub.Setup(d => d.GetEntityWithRetryAsync(invoiceGuid.ToString(), EntityTypeConstants.Invoice, clientId.ToString(), It.IsAny<CancellationToken>()))
               .ReturnsAsync(new DataHubEntity { EntityRecordId = Guid.NewGuid().ToString() });

        repo.Setup(r => r.UpdateRecordsAsync(It.IsAny<List<MigrationRecord>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var svcWithDup = CreateService(sp, new List<MigrationRecord> { latest }, new List<MigrationRecord> { olderDup });

        // Act
        await InvokeProcessAsync(svcWithDup, CancellationToken.None);

        // Assert
        var invocations = repo.Invocations
            .Where(i => i.Method.Name == nameof(IMigrationRepository.UpdateRecordsAsync))
            .Select(i => i.Arguments[0] as List<MigrationRecord>)
            .Where(l => l != null)
            .ToList();

        invocations.Should().NotBeEmpty();
        invocations.Any(l => l!.Any(r => r.RecordId == olderDup.RecordId)).Should().BeTrue();
    }
}
