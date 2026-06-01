using System.Reflection;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using MCProHistoryMigration.Core.Interfaces;
using MCProHistoryMigration.Core.Interfaces.DataHub;
using MCProHistoryMigration.Core.Interfaces.Repositories;
using MCProHistoryMigration.Core.Models;
using MCProHistoryMigration.Core.Models.Datahub;
using MCProHistoryMigration.Core.Models.Domain;
using MCProHistoryMigration.Core.Models.Entities;
using MCProHistoryMigration.Infrastructure.BackgroundServices;
using MCProHistoryMigration.Infrastructure.Configuration;
using MCProHistoryMigration.Infrastructure.MigrationDatabase;

namespace MCProHistoryMigrations.UnitTests.ServiceTests.BackgroundServices;

public class PaymentBackfillBackgroundServiceTests
{
    private static MigrationDbContext CreateInMemoryDbContext()
    {
        var options = new DbContextOptionsBuilder<MigrationDbContext>().Options;
        return new MigrationDbContext(options);
    }

    private static IConfiguration CreateConfigurationWithSourceReaderConnectionString()
    {
        // Arrange
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:SourceDatabaseReader"] = "Server=localhost;Database=fake;User Id=fake;Password=fake;TrustServerCertificate=True;"
        };

        return new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();
    }

    private static IServiceProvider BuildServiceProvider(
        IMigrationRepository migrationRepository,
        IDataHubService dataHubService,
        MigrationDbContext dbContext,
        ProductConfig productConfig)
    {
        // Arrange
        var services = new ServiceCollection();
        services.AddSingleton(migrationRepository);
        services.AddSingleton(dataHubService);
        services.AddSingleton(dbContext);
        services.AddSingleton<IOptions<ProductConfig>>(Options.Create(productConfig));
        services.AddSingleton<IOptions<PaymentBackfillOptions>>(Options.Create(new PaymentBackfillOptions
        {
            Enabled = true,
            IntervalMinutes = 60,
            MaxRecordsPerRun = 1000,
            BatchSize = 50,
            LookupConcurrency = 8
        }));
        return services.BuildServiceProvider();
    }

    private static PaymentBackfillBackgroundService CreateService(
        IServiceProvider serviceProvider,
        IPaymentBackfillRepository queryRepository)
    {
        // Arrange
        var logger = Mock.Of<ILogger<PaymentBackfillBackgroundService>>();
        var options = Options.Create(new PaymentBackfillOptions
        {
            Enabled = true,
            IntervalMinutes = 60,
            MaxRecordsPerRun = 1000,
            BatchSize = 50,
            LookupConcurrency = 8
        });
        
        // Create a new service provider that includes the mocked repository
        var mockServiceProvider = new Mock<IServiceProvider>();
        var mockServiceScope = new Mock<IServiceScope>();
        var mockServiceScopeFactory = new Mock<IServiceScopeFactory>();
        
        // Setup the scope factory to return our mocked scope
        mockServiceScopeFactory.Setup(x => x.CreateScope()).Returns(mockServiceScope.Object);
        mockServiceScope.Setup(x => x.ServiceProvider).Returns(serviceProvider);
        
        // Setup the root service provider to return the scope factory
        mockServiceProvider.Setup(x => x.GetService(typeof(IServiceScopeFactory))).Returns(mockServiceScopeFactory.Object);
        
        // Also add IPaymentBackfillRepository to the scoped provider
        var enhancedSp = new Mock<IServiceProvider>();
        enhancedSp.Setup(x => x.GetService(typeof(MigrationDbContext))).Returns(serviceProvider.GetService(typeof(MigrationDbContext)));
        enhancedSp.Setup(x => x.GetService(typeof(IDataHubService))).Returns(serviceProvider.GetService(typeof(IDataHubService)));
        enhancedSp.Setup(x => x.GetService(typeof(IMigrationRepository))).Returns(serviceProvider.GetService(typeof(IMigrationRepository)));
        enhancedSp.Setup(x => x.GetService(typeof(IOptions<ProductConfig>))).Returns(serviceProvider.GetService(typeof(IOptions<ProductConfig>)));
        enhancedSp.Setup(x => x.GetService(typeof(IPaymentBackfillRepository))).Returns(queryRepository);
        
        mockServiceScope.Setup(x => x.ServiceProvider).Returns(enhancedSp.Object);
        
        var metrics = new Mock<IDataDogMetrics>();
        return new PaymentBackfillBackgroundService(mockServiceProvider.Object, metrics.Object, logger, options);
    }

    private static MigrationRecord CreateOrderRecordWithNoInvoiceGuid(
        string externalId,
        Guid clientId,
        Guid batchId,
        Guid migrationId)
    {
        return new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            ExternalId = externalId,
            EntityType = EntityTypeConstants.Order,
            MdpClientId = clientId,
            BatchId = batchId,
            MigrationId = migrationId,
            RawData = new TblCustomerOrders { InvoiceGuid = null, Payments = null },
            CreatedAt = DateTime.UtcNow,
            Status = RecordStatus.Pending
        };
    }

    private static MigrationRecord CreateInvoiceRecordWithUnparseableRawData(
        string externalId,
        Guid clientId,
        Guid batchId,
        Guid migrationId)
    {
        return new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            ExternalId = externalId,
            EntityType = EntityTypeConstants.Invoice,
            MdpClientId = clientId,
            BatchId = batchId,
            MigrationId = migrationId,
            RawData = "{ this is not valid json }",
            CreatedAt = DateTime.UtcNow,
            Status = RecordStatus.Pending
        };
    }

    private static async Task InvokeProcessAsync(PaymentBackfillBackgroundService service, CancellationToken cancellationToken)
    {
        // Arrange
        var method = typeof(PaymentBackfillBackgroundService)
            .GetMethod("ProcessAsync", BindingFlags.Instance | BindingFlags.NonPublic);

        method.Should().NotBeNull("ProcessAsync should exist");

        // Act
        var task = (Task)method!.Invoke(service, new object[] { cancellationToken })!;
        await task;
    }

    [Fact]
    public async Task ProcessAsync_WhenNoOrdersAndNoInvoices_DoesNotCallDataHubOrPersistUpdates()
    {
        // Arrange
        var migrationRepository = new Mock<IMigrationRepository>(MockBehavior.Strict);
        var dataHubService = new Mock<IDataHubService>(MockBehavior.Strict);
        var dbContext = CreateInMemoryDbContext();

        var productConfig = new ProductConfig
        {
            Canonicalizers = new()
            {
                [EntityTypeConstants.Order] = Guid.NewGuid().ToString(),
                [EntityTypeConstants.Invoice] = Guid.NewGuid().ToString()
            }
        };

        var serviceProvider = BuildServiceProvider(migrationRepository.Object, dataHubService.Object, dbContext, productConfig);

        var queryRepository = new Mock<IPaymentBackfillRepository>(MockBehavior.Strict);
        queryRepository
            .Setup(r => r.GetOrdersMissingPaymentsAsync(dbContext, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MigrationRecord>());
        queryRepository
            .Setup(r => r.GetInvoicesMissingPaymentIdsAsync(dbContext, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MigrationRecord>());

        var service = CreateService(serviceProvider, queryRepository.Object);

        // Act
        await InvokeProcessAsync(service, CancellationToken.None);

        // Assert
        migrationRepository.VerifyNoOtherCalls();
        dataHubService.VerifyNoOtherCalls();
        queryRepository.Verify(r => r.GetOrdersMissingPaymentsAsync(dbContext, It.IsAny<CancellationToken>()), Times.Once);
        queryRepository.Verify(r => r.GetInvoicesMissingPaymentIdsAsync(dbContext, It.IsAny<CancellationToken>()), Times.Once);
        queryRepository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ProcessAsync_WhenRecordsExistButNoInvoiceGuidsFound_SkipsClientAndDoesNotCallDataHubOrPersistUpdates()
    {
        // Arrange
        var migrationRepository = new Mock<IMigrationRepository>(MockBehavior.Strict);
        var dataHubService = new Mock<IDataHubService>(MockBehavior.Strict);
        var dbContext = CreateInMemoryDbContext();

        var productConfig = new ProductConfig
        {
            Canonicalizers = new()
            {
                [EntityTypeConstants.Order] = Guid.NewGuid().ToString(),
                [EntityTypeConstants.Invoice] = Guid.NewGuid().ToString()
            }
        };

        var serviceProvider = BuildServiceProvider(migrationRepository.Object, dataHubService.Object, dbContext, productConfig);

        var clientId = Guid.NewGuid();
        var batchId = Guid.NewGuid();
        var migrationId = Guid.NewGuid();

        var orderMissingPayments = CreateOrderRecordWithNoInvoiceGuid("ORDER-1", clientId, batchId, migrationId);
        var invoiceMissingPaymentIds = CreateInvoiceRecordWithUnparseableRawData("INV-1", clientId, batchId, migrationId);

        var queryRepository = new Mock<IPaymentBackfillRepository>(MockBehavior.Strict);
        queryRepository
            .Setup(r => r.GetOrdersMissingPaymentsAsync(dbContext, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MigrationRecord> { orderMissingPayments });
        queryRepository
            .Setup(r => r.GetInvoicesMissingPaymentIdsAsync(dbContext, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MigrationRecord> { invoiceMissingPaymentIds });

        var service = CreateService(serviceProvider, queryRepository.Object);

        // Act
        await InvokeProcessAsync(service, CancellationToken.None);

        // Assert
        migrationRepository.VerifyNoOtherCalls();
        dataHubService.VerifyNoOtherCalls();
        queryRepository.Verify(r => r.GetOrdersMissingPaymentsAsync(dbContext, It.IsAny<CancellationToken>()), Times.Once);
        queryRepository.Verify(r => r.GetInvoicesMissingPaymentIdsAsync(dbContext, It.IsAny<CancellationToken>()), Times.Once);
        queryRepository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ProcessAsync_WhenOrderHasInvoiceGuid_AddsPayments_PersistsAndBulkPushes()
    {
        // Arrange
        var migrationRepository = new Mock<IMigrationRepository>();
        var dataHubService = new Mock<IDataHubService>();
        var dbContext = CreateInMemoryDbContext();

        var orderCanonicalizerId = Guid.NewGuid();
        var invoiceCanonicalizerId = Guid.NewGuid();
        var productConfig = new ProductConfig
        {
            Canonicalizers = new()
            {
                [EntityTypeConstants.Order] = orderCanonicalizerId.ToString(),
                [EntityTypeConstants.Invoice] = invoiceCanonicalizerId.ToString()
            }
        };

        var clientId = Guid.NewGuid();
        var batchId = Guid.NewGuid();
        var migrationId = Guid.NewGuid();
        var invoiceGuid = Guid.NewGuid();

        var orderRecord = new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            ExternalId = "ORDER-100",
            EntityType = EntityTypeConstants.Order,
            MdpClientId = clientId,
            BatchId = batchId,
            MigrationId = migrationId,
            RawData = new TblCustomerOrders { InvoiceGuid = invoiceGuid, Payments = null },
            CreatedAt = DateTime.UtcNow,
            Status = RecordStatus.Pending
        };

        var queryRepository = new Mock<IPaymentBackfillRepository>(MockBehavior.Strict);
        queryRepository
            .Setup(r => r.GetOrdersMissingPaymentsAsync(dbContext, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MigrationRecord> { orderRecord });
        queryRepository
            .Setup(r => r.GetInvoicesMissingPaymentIdsAsync(dbContext, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MigrationRecord>());
        queryRepository
            .Setup(r => r.GetDuplicatesForExternalIdAsync(dbContext, EntityTypeConstants.Order, orderRecord.ExternalId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MigrationRecord>());

        var itemId1 = 101;
        var itemId2 = 202;
        queryRepository
            .Setup(m => m.GetInvoiceItemPaymentMappingsAsync(
                It.Is<IReadOnlyList<Guid>>(l => l.Count == 1 && l[0] == invoiceGuid),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, List<int>>
            {
                [invoiceGuid] = new List<int> { itemId1, itemId2 }
            });

        var paymentDhId1 = Guid.NewGuid();
        var paymentDhId2 = Guid.NewGuid();
        dataHubService
            .Setup(d => d.GetEntityWithRetryAsync(itemId1.ToString(), EntityTypeConstants.Payment, clientId.ToString(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataHubEntity { EntityRecordId = paymentDhId1.ToString() });
        dataHubService
            .Setup(d => d.GetEntityWithRetryAsync(itemId2.ToString(), EntityTypeConstants.Payment, clientId.ToString(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataHubEntity { EntityRecordId = paymentDhId2.ToString() });

        var updateCalls = new List<List<MigrationRecord>>();
        migrationRepository
            .Setup(r => r.UpdateRecordsAsync(It.IsAny<List<MigrationRecord>>(), It.IsAny<CancellationToken>()))
            .Callback<List<MigrationRecord>, CancellationToken>((records, _) => updateCalls.Add(records))
            .Returns(Task.CompletedTask);

        List<EnrichedEntity>? pushedEntities = null;
        migration_batches? pushedBatch = null;
        Guid? pushedCanonicalizerId = null;

        dataHubService
            .Setup(d => d.PushEntitiesBulkWithRetryAsync(
                It.IsAny<List<EnrichedEntity>>(),
                It.IsAny<migration_batches>(),
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
            .Callback<List<EnrichedEntity>, migration_batches, Guid, CancellationToken>((entities, batch, canonicalizerId, _) =>
            {
                pushedEntities = entities;
                pushedBatch = batch;
                pushedCanonicalizerId = canonicalizerId;
            })
            .ReturnsAsync(new BulkDataHubResponse { Success = true });

        var serviceProvider = BuildServiceProvider(migrationRepository.Object, dataHubService.Object, dbContext, productConfig);
        var service = CreateService(serviceProvider, queryRepository.Object);

        // Act
        await InvokeProcessAsync(service, CancellationToken.None);

        // Assert
        updateCalls.Should().NotBeEmpty();
        var firstUpdate = updateCalls[0];
        firstUpdate.Should().HaveCount(1);
        firstUpdate[0].RecordId.Should().Be(orderRecord.RecordId);

        var updatedOrder = firstUpdate[0].RawData.Should().BeOfType<TblCustomerOrders>().Subject;
        updatedOrder.Payments.Should().NotBeNull();
        updatedOrder.Payments!.Should().Contain(new[] { paymentDhId1, paymentDhId2 });

        pushedEntities.Should().NotBeNull();
        var pushed = pushedEntities!;
        pushed.Should().HaveCount(1);
        pushed[0].ClientId.Should().Be(clientId.ToString());
        pushed[0].ExternalId.Should().Be(orderRecord.ExternalId);
        pushed[0].RecordId.Should().Be(orderRecord.RecordId);

        pushedBatch.Should().NotBeNull();
        pushedBatch!.MdpClientId.Should().Be(clientId);
        pushedBatch.EntityType.Should().Be(EntityTypeConstants.Order);
        pushedCanonicalizerId.Should().Be(orderCanonicalizerId);

        queryRepository.VerifyAll();
    }

    [Fact]
    public async Task ProcessAsync_WhenInvoiceHasInvoiceGuid_AddsPaymentIds_PersistsAndBulkPushes()
    {
        // Arrange
        var migrationRepository = new Mock<IMigrationRepository>();
        var dataHubService = new Mock<IDataHubService>();
        var dbContext = CreateInMemoryDbContext();

        var orderCanonicalizerId = Guid.NewGuid();
        var invoiceCanonicalizerId = Guid.NewGuid();
        var productConfig = new ProductConfig
        {
            Canonicalizers = new()
            {
                [EntityTypeConstants.Order] = orderCanonicalizerId.ToString(),
                [EntityTypeConstants.Invoice] = invoiceCanonicalizerId.ToString()
            }
        };

        var clientId = Guid.NewGuid();
        var batchId = Guid.NewGuid();
        var migrationId = Guid.NewGuid();
        var invoiceGuid = Guid.NewGuid();

        var invoiceRecord = new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            ExternalId = "INV-200",
            EntityType = EntityTypeConstants.Invoice,
            MdpClientId = clientId,
            BatchId = batchId,
            MigrationId = migrationId,
            RawData = new TblInvoice { InvoiceGuid = invoiceGuid, PaymentIds = null },
            CreatedAt = DateTime.UtcNow,
            Status = RecordStatus.Pending
        };

        var queryRepository = new Mock<IPaymentBackfillRepository>(MockBehavior.Strict);
        queryRepository
            .Setup(r => r.GetOrdersMissingPaymentsAsync(dbContext, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MigrationRecord>());
        queryRepository
            .Setup(r => r.GetInvoicesMissingPaymentIdsAsync(dbContext, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MigrationRecord> { invoiceRecord });
        queryRepository
            .Setup(r => r.GetDuplicatesForExternalIdAsync(dbContext, EntityTypeConstants.Invoice, invoiceRecord.ExternalId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MigrationRecord>());

        var itemId = 303;
        queryRepository
            .Setup(m => m.GetInvoiceItemPaymentMappingsAsync(
                It.Is<IReadOnlyList<Guid>>(l => l.Count == 1 && l[0] == invoiceGuid),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, List<int>>
            {
                [invoiceGuid] = new List<int> { itemId }
            });

        var paymentDhId = Guid.NewGuid();
        dataHubService
            .Setup(d => d.GetEntityWithRetryAsync(itemId.ToString(), EntityTypeConstants.Payment, clientId.ToString(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataHubEntity { EntityRecordId = paymentDhId.ToString() });

        var updateCalls = new List<List<MigrationRecord>>();
        migrationRepository
            .Setup(r => r.UpdateRecordsAsync(It.IsAny<List<MigrationRecord>>(), It.IsAny<CancellationToken>()))
            .Callback<List<MigrationRecord>, CancellationToken>((records, _) => updateCalls.Add(records))
            .Returns(Task.CompletedTask);

        List<EnrichedEntity>? pushedEntities = null;
        migration_batches? pushedBatch = null;
        Guid? pushedCanonicalizerId = null;

        dataHubService
            .Setup(d => d.PushEntitiesBulkWithRetryAsync(
                It.IsAny<List<EnrichedEntity>>(),
                It.IsAny<migration_batches>(),
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
            .Callback<List<EnrichedEntity>, migration_batches, Guid, CancellationToken>((entities, batch, canonicalizerId, _) =>
            {
                pushedEntities = entities;
                pushedBatch = batch;
                pushedCanonicalizerId = canonicalizerId;
            })
            .ReturnsAsync(new BulkDataHubResponse { Success = true });

        var serviceProvider = BuildServiceProvider(migrationRepository.Object, dataHubService.Object, dbContext, productConfig);
        var service = CreateService(serviceProvider, queryRepository.Object);

        // Act
        await InvokeProcessAsync(service, CancellationToken.None);

        // Assert
        updateCalls.Should().NotBeEmpty();
        var firstUpdate = updateCalls[0];
        firstUpdate.Should().HaveCount(1);
        firstUpdate[0].RecordId.Should().Be(invoiceRecord.RecordId);

        var updatedInvoice = firstUpdate[0].RawData.Should().BeOfType<TblInvoice>().Subject;
        updatedInvoice.PaymentIds.Should().NotBeNull();
        updatedInvoice.PaymentIds!.Should().Contain(paymentDhId);

        pushedEntities.Should().NotBeNull();
        var pushed = pushedEntities!;
        pushed.Should().HaveCount(1);
        pushed[0].ClientId.Should().Be(clientId.ToString());
        pushed[0].ExternalId.Should().Be(invoiceRecord.ExternalId);
        pushed[0].RecordId.Should().Be(invoiceRecord.RecordId);

        pushedBatch.Should().NotBeNull();
        pushedBatch!.MdpClientId.Should().Be(clientId);
        pushedBatch.EntityType.Should().Be(EntityTypeConstants.Invoice);
        pushedCanonicalizerId.Should().Be(invoiceCanonicalizerId);

        queryRepository.VerifyAll();
    }
}
