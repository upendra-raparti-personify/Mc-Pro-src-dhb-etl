# MCPro History Migration - Project Summary

## Overview

This is a unified .NET Core 8 web application that consolidates the migration functionality from `MCProDHBETLAPI` and `MCProDHBETLConsumer` into a single, well-organized solution.

## What Was Created

### Complete Application Structure
- ✅ Single .NET Core 8 project
- ✅ Clean architecture with separation of concerns
- ✅ Three distinct functional sections
- ✅ Shared infrastructure and core components
- ✅ No code duplication

### Section 1: API & Extraction
**Purpose**: Manage migrations and extract data from source database

**Components Created**:
- `MigrationController` - REST API endpoints
- `MigrationOrchestrator` - Lifecycle management
- `ExtractionService` - Batch extraction logic
- `PersonExtractor`, `OrderExtractor`, `PaymentExtractor` - Entity-specific extractors

**Flow**:
1. API receives migration request
2. Orchestrator creates migration job
3. Extraction service reads data in batches
4. Batches saved to migration database
5. Batches published to Kafka

### Section 2: Messaging (Kafka)
**Purpose**: Decouple extraction from enrichment using Kafka

**Components Created**:
- `KafkaMessagePublisher` - Publishes batches to Kafka
- `KafkaMessageConsumer` - Consumes batches from Kafka

**Flow**:
1. Publisher serializes batches to JSON
2. Publishes to configured Kafka topic
3. Consumer receives batches
4. Passes batches to Section 3 for processing

### Section 3: Enrichment Consumer
**Purpose**: Enrich data and push to DataHub

**Components Created**:
- `ConsumerOrchestrator` - Coordinates batch processing
- `PersonProcessor`, `OrderProcessor`, `PaymentProcessor` - Entity processors
- `DataHubService` - Interacts with DataHub API (with retry logic)
- `DataHubRequestBuilder` - Builds DataHub requests

**Flow**:
1. Orchestrator receives batch from Kafka consumer
2. Dispatches to appropriate processor
3. Processor deserializes entity data
4. Calls `DataHubService.GetEntityWithRetry()` for enrichment
5. Gets related entity IDs from DataHub
6. Pushes enriched data to DataHub
7. Updates record status

## Design Patterns Applied

### 1. **Repository Pattern**
- `IMigrationRepository` abstracts all data access
- Single implementation: `MigrationRepository`
- Easy to test and swap implementations

### 2. **Strategy Pattern**
- Multiple extractors implementing `IEntityExtractor`
- Multiple processors implementing `IEntityProcessor`
- Runtime selection based on entity type

### 3. **Factory Pattern**
- Dependency injection container acts as factory
- Processors retrieved via `IServiceProvider`

### 4. **Publisher-Subscriber**
- Kafka decouples extraction from enrichment
- Scalable and resilient architecture

### 5. **Retry Pattern (Polly)**
- DataHub calls wrapped in retry policy
- Exponential backoff: 2s, 7s, 12s
- Configurable retry attempts

### 6. **Orchestrator Pattern**
- `MigrationOrchestrator` coordinates extraction workflow
- `ConsumerOrchestrator` coordinates enrichment workflow

## Key Files and Their Purpose

```
MCProHistoryMigration/
├── Program.cs                          # Application entry point
├── appsettings.json                    # Configuration
├── MCProHistoryMigration.csproj           # Project file with dependencies
│
├── Core/                               # Domain models and interfaces
│   ├── Domain/                         # Migration entities
│   ├── Entities/                       # Source data entities
│   └── Interfaces/                     # All interfaces (contracts)
│
├── Section1_Extraction/                # EXTRACTION LOGIC
│   ├── Extractors/                     # Read from source DB
│   ├── Services/ExtractionService.cs   # Batch processing
│   └── Orchestration/                  # Migration lifecycle
│
├── Section2_Messaging/                 # KAFKA MESSAGING
│   └── Kafka/                          # Publisher & Consumer
│
├── Section3_EnrichmentConsumer/        # ENRICHMENT & DATAHUB
│   ├── DataHub/                        # DataHub integration
│   ├── Processors/                     # Entity enrichment
│   └── Orchestration/                  # Consumer orchestration
│
└── Infrastructure/                     # SHARED INFRASTRUCTURE
    ├── Configuration/                  # Options classes
    ├── DependencyInjection/            # Service registration
    ├── MigrationDatabase/              # Migration tracking DB
    ├── SourceDatabase/                 # Source data DB
    └── Repositories/                   # Data access
```

## Avoiding Code Duplication

### Shared Components
1. **Domain Models**: Single definition in `Core/Domain/`
2. **Entity Models**: Single definition in `Core/Entities/`
3. **Database Contexts**: Shared by all sections
4. **Repository**: Single implementation used everywhere
5. **Configuration**: Centralized in `Infrastructure/Configuration/`

### Section-Specific Components
1. **Extractors**: Only in Section 1 (source database access)
2. **Kafka**: Only in Section 2 (messaging)
3. **Processors**: Only in Section 3 (DataHub interaction)

### Reusable Patterns
- All extractors implement same interface
- All processors implement same interface
- Consistent error handling across sections
- Shared logging patterns

## Running Different Modes

### Mode 1: API Only (Extraction)
```csharp
// In Program.cs - Consumer background service is commented out
// builder.Services.AddConsumerBackgroundService();

// Only API endpoints are active
// Extraction happens on API calls
// Batches published to Kafka
```

### Mode 2: Full Pipeline (API + Consumer)
```csharp
// In Program.cs - Uncomment consumer background service
builder.Services.AddConsumerBackgroundService();

// API endpoints are active
// Consumer runs in background
// Complete end-to-end flow
```

### Mode 3: Consumer Only
```csharp
// In Program.cs - Keep consumer, optionally disable controllers
builder.Services.AddConsumerBackgroundService();

// Can still have API for monitoring
// Primary function is consuming and enriching
```

## Technologies Used

- **.NET Core 8**: Latest LTS version
- **Entity Framework Core 8**: ORM for PostgreSQL
- **PostgreSQL**: Source and migration databases
- **Confluent.Kafka**: Kafka client library
- **Refit**: Type-safe HTTP client for DataHub API
- **Polly**: Resilience and retry policies
- **Swagger/OpenAPI**: API documentation

## Database Schema

Two PostgreSQL databases:

### 1. Source Database (External)
- Contains legacy data: persons, orders, payments
- Read-only access for extractors
- Schema defined in `SourceDbContext`

### 2. Migration Database
- Tracks migration progress
- Tables: `migration_jobs`, `migration_batches`, `migration_records`
- Schema in `Database/migration_schema.sql`

## Configuration

All configuration in `appsettings.json`:

- **ConnectionStrings**: Source and migration databases
- **Kafka**: Bootstrap servers, topics, consumer groups
- **Migration**: Batch size, retry attempts
- **DataHub**: API URL, credentials, retry policy

## Error Handling Strategy

### Level 1: Record-Level
- Individual record failures tracked
- Status: Pending → Processing → Completed/Failed
- Retry count incremented
- Error message stored

### Level 2: Batch-Level
- Batch marked as failed if any record fails
- Statistics tracked (success/failure counts)

### Level 3: Job-Level
- Overall migration status
- Can be stopped manually
- Failed jobs can be retried

### Level 4: Infrastructure
- Kafka retry mechanisms
- DataHub retry with Polly
- Database transaction handling

## Testing Strategy

### Unit Tests (Recommended)
- Test extractors with mock database
- Test processors with mock DataHub
- Test orchestrators with mock dependencies

### Integration Tests (Recommended)
- Test full extraction flow
- Test Kafka publish/consume
- Test DataHub integration

### End-to-End Tests
- Run full migration on test data
- Verify all records processed
- Check DataHub for pushed data

## Performance Considerations

### Extraction
- Configurable batch size (default: 1000)
- Pagination for large datasets
- Batch processing prevents memory issues

### Messaging
- Kafka partitioning for parallelism
- Manual offset commit for reliability
- Consumer group for horizontal scaling

### Enrichment
- Async processing throughout
- Retry with exponential backoff
- Scoped services for thread safety

### Database
- Indexes on frequently queried columns
- Batch inserts for records
- Connection pooling

## Monitoring & Observability

### Application Logs
- Structured logging throughout
- Log levels: Information, Warning, Error
- Contextual information (IDs, entity types)

### API Endpoints
- `/api/health` - Health check
- `/api/migration/status/{id}` - Real-time progress

### Database Views
- `v_active_migrations` - Quick overview
- `v_failed_records` - Failure analysis

### Kafka Monitoring
- Consumer lag tracking
- Message throughput
- Partition distribution

## Deployment Considerations

### Single Instance
- Run API and consumer in one process
- Simple deployment
- Lower resource usage

### Distributed
- API instances for extraction
- Separate consumer instances
- Kafka handles distribution
- Scale independently

### High Availability
- Multiple API instances behind load balancer
- Consumer group for parallel processing
- Database replication
- Kafka cluster

## Next Steps for Production

1. **Add Authentication/Authorization**
   - Secure API endpoints
   - Role-based access control

2. **Enhanced Monitoring**
   - Application Insights integration
   - Custom metrics and dashboards
   - Alerting on failures

3. **Rate Limiting**
   - Protect DataHub from overload
   - Throttle extraction if needed

4. **Data Validation**
   - Validate entities before pushing
   - Schema validation
   - Business rule checks

5. **Idempotency**
   - Handle duplicate processing
   - Check existing DataHub records
   - Skip already-processed records

6. **Backup & Recovery**
   - Backup migration database
   - Kafka message retention
   - Disaster recovery plan

## Support & Maintenance

- **Logs**: Check application logs for errors
- **Database**: Query migration_records for failures
- **Kafka**: Monitor consumer lag
- **API**: Use Swagger for manual testing
- **Documentation**: README.md and QUICKSTART.md

---

**Created**: November 28, 2025  
**Version**: 1.0  
**Technology Stack**: .NET 8, PostgreSQL, Kafka, Refit, Polly
