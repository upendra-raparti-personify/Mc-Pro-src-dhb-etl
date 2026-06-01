---
name: kafka-development
description: Kafka development standards for MCPro ETL — topics, producers, consumers, offset management, message sizing
---

# Skill: Kafka Development Standards

## Purpose

Guide correct Kafka usage in the MCPro ETL — topic configuration, producer/consumer patterns, error handling, and offset management.

## When to Use

- Adding a new Kafka topic or consumer
- Debugging consumer lag or offset issues
- Reviewing Kafka-related code changes

---

## Topic Configuration

| Setting | Value | Reason |
|---------|-------|--------|
| Partitions | 3 | Parallelism across consumer instances |
| Retention | 7 days | Allows re-processing window |
| Max message size | 20 MB | Accommodates large entity batches |
| Cleanup policy | delete | Time-based retention |

When adding a new topic, update:
1. `docker-compose.yml` kafka-init service
2. `KafkaOptions.cs` with new topic name property
3. `appsettings.json` topic name value
4. Consumer registration in `ServiceCollectionExtensions.cs`

---

## Producer Pattern

Reference: `src/Extraction/Publisher/EntityMessagePublisher.cs`

- Use `clientId` as partition key for per-client message ordering
- Validate message size before publishing — reject if > 20 MB
- All produce calls must be `async/await`

---

## Consumer Pattern

Reference: `src/EntityEnrichment/Consumer/EntityMessageConsumer.cs`

**Manual offset commit — commit only after successful processing.**

```csharp
consumer.Subscribe(topic);
while (!stoppingToken.IsCancellationRequested)
{
    var result = consumer.Consume(stoppingToken);
    try
    {
        await ProcessAsync(result.Message.Value, stoppingToken);
        consumer.Commit(result);  // commit AFTER successful processing
    }
    catch (Exception ex)
    {
        _logger.LogError(ex, "Failed to process message at offset {Offset}", result.Offset);
        // Do NOT commit — message reprocessed on restart
    }
}
```

---

## Consumer Group

Name: `MCPro-migration-consumer-group`. Never change without migrating offsets.

---

## Validation Checklist

- [ ] New topics added to `docker-compose.yml` kafka-init
- [ ] Topic name stored in `KafkaOptions` (not hardcoded)
- [ ] Manual offset commit (no auto-commit)
- [ ] `CancellationToken` passed to `consumer.Consume()`
- [ ] Message size validated before publish
- [ ] Partition key set to `clientId`
- [ ] Consumer added to `MCPro-migration-consumer-group`
