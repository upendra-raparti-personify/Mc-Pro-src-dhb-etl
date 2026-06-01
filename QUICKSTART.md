# Quick Start Guide - MCPro History Migration

## Setup Instructions

### 1. Database Setup

#### Create PostgreSQL Databases

```bash
# Create source database (your existing data)
createdb source_db

# Create migration tracking database
createdb migration_db
```

#### Initialize Migration Schema

```bash
psql -d migration_db -f Database/migration_schema.sql
```

### 2. Configure Application

Update `appsettings.json` with your settings:

```json
{
  "ConnectionStrings": {
    "SourceDatabase": "Host=localhost;Database=source_db;Username=youruser;Password=yourpass",
    "MigrationDatabase": "Host=localhost;Database=migration_db;Username=youruser;Password=yourpass"
  },
  "Kafka": {
    "BootstrapServers": "localhost:9092",
    "Topic": "migration-batches"
  },
  "DataHub": {
    "BaseUrl": "https://your-datahub-api.com",
    "ClientId": "your-client-id",
    "ClientSecret": "your-client-secret",
    "ProductId": "your-product-id"
  }
}
```

### 3. Start Kafka (if not running)

```bash
# Start Zookeeper
zookeeper-server-start /usr/local/etc/kafka/zookeeper.properties

# Start Kafka
kafka-server-start /usr/local/etc/kafka/server.properties

# Create topic
kafka-topics --create --topic migration-batches --bootstrap-server localhost:9092 --partitions 3 --replication-factor 1
```

### 4. Build and Run

```bash
cd MCProHistoryMigration
dotnet restore
dotnet build
dotnet run
```

The API will be available at: `https://localhost:5001` or `http://localhost:5000`

### 5. Access Swagger UI

Open your browser and navigate to: `https://localhost:5001/swagger`

## Usage Examples

### Start a Migration

```bash
curl -X POST https://localhost:5001/api/migration/initiate \
  -H "Content-Type: application/json" \
  -d '{
    "clientId": "client-123",
    "entities": ["Person", "Order", "Payment"],
    "filterStartDate": "2023-01-01T00:00:00Z",
    "filterEndDate": "2023-12-31T23:59:59Z"
  }'
```

Response:
```json
{
  "migrationId": "a1b2c3d4-e5f6-7890-abcd-ef1234567890",
  "status": "InProgress",
  "message": "Migration initiated successfully",
  "timestamp": "2024-01-15T10:30:00Z"
}
```

### Check Migration Status

```bash
curl -X GET https://localhost:5001/api/migration/status/a1b2c3d4-e5f6-7890-abcd-ef1234567890
```

Response:
```json
{
  "migrationId": "a1b2c3d4-e5f6-7890-abcd-ef1234567890",
  "totalRecords": 10000,
  "processedRecords": 7500,
  "successfulRecords": 7450,
  "failedRecords": 50,
  "pendingRecords": 2500,
  "progressPercentage": 75.0,
  "successRate": 99.33,
  "startedAt": "2024-01-15T10:30:00Z",
  "completedAt": null,
  "duration": null
}
```

### Stop a Migration

```bash
curl -X POST https://localhost:5001/api/migration/stop \
  -H "Content-Type: application/json" \
  -d '{
    "migrationId": "a1b2c3d4-e5f6-7890-abcd-ef1234567890"
  }'
```

### Retry Failed Records

```bash
curl -X POST https://localhost:5001/api/migration/retry \
  -H "Content-Type: application/json" \
  -d '{
    "migrationId": "a1b2c3d4-e5f6-7890-abcd-ef1234567890"
  }'
```

### Get Active Migrations

```bash
curl -X GET https://localhost:5001/api/migration/active
```

## Running with Consumer Background Service

To automatically process Kafka messages, uncomment this line in `Program.cs`:

```csharp
builder.Services.AddConsumerBackgroundService();
```

This will start the consumer orchestrator when the application starts.

## Monitoring

### Check Application Health

```bash
curl https://localhost:5001/api/health
```

### View Logs

The application uses structured logging. Logs will appear in the console and can be configured to write to files or external services.

### Monitor Kafka

```bash
# Check consumer lag
kafka-consumer-groups --bootstrap-server localhost:9092 --describe --group migration-consumer-group

# View messages in topic
kafka-console-consumer --bootstrap-server localhost:9092 --topic migration-batches --from-beginning
```

### Query Database

```sql
-- View active migrations
SELECT * FROM v_active_migrations;

-- Check failed records
SELECT * FROM v_failed_records;

-- Get detailed migration stats
SELECT 
    mj.migration_id,
    mj.client_id,
    mj.status,
    COUNT(mr.record_id) as total_records,
    SUM(CASE WHEN mr.status = 'Completed' THEN 1 ELSE 0 END) as completed,
    SUM(CASE WHEN mr.status = 'Failed' THEN 1 ELSE 0 END) as failed,
    SUM(CASE WHEN mr.status = 'Pending' THEN 1 ELSE 0 END) as pending
FROM migration_jobs mj
LEFT JOIN migration_records mr ON mj.migration_id = mr.migration_id
GROUP BY mj.migration_id, mj.client_id, mj.status;
```

## Troubleshooting

### Application won't start
- Check database connections in appsettings.json
- Ensure PostgreSQL is running
- Verify Kafka is accessible

### No messages being consumed
- Ensure ConsumerBackgroundService is enabled in Program.cs
- Check Kafka topic exists: `kafka-topics --list --bootstrap-server localhost:9092`
- Verify consumer group: `kafka-consumer-groups --bootstrap-server localhost:9092 --list`

### DataHub connection errors
- Verify DataHub configuration in appsettings.json
- Check network connectivity to DataHub API
- Ensure credentials are correct

### High failure rate
- Check DataHub service availability
- Review error_message column in migration_records table
- Adjust retry delays in configuration

## Configuration Options

### Migration Settings

```json
"Migration": {
  "BatchSize": 1000,         // Records per batch
  "MaxConcurrency": 10,      // Parallel processing limit
  "RetryAttempts": 3,        // Max retry attempts
  "RetryDelaySeconds": 5     // Delay between retries
}
```

### Kafka Settings

```json
"Kafka": {
  "BootstrapServers": "localhost:9092",
  "ProducerGroupId": "migration-producer-group",
  "ConsumerGroupId": "migration-consumer-group",
  "Topic": "migration-batches",
  "AutoOffsetReset": "Earliest",    // "Earliest" or "Latest"
  "EnableAutoCommit": false          // Manual commit for reliability
}
```

### DataHub Settings

```json
"DataHub": {
  "BaseUrl": "https://api.datahub.example.com",
  "TimeoutSeconds": 30,
  "RetryAttempts": 3,
  "RetryDelays": [2, 7, 12]  // Exponential backoff in seconds
}
```

## Next Steps

1. Customize entity extractors for your source database schema
2. Add custom processors for additional entity types
3. Implement authentication/authorization for the API
4. Set up monitoring and alerting
5. Configure logging to external services (e.g., Elasticsearch, Application Insights)
