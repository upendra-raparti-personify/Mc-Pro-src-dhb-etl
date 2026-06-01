---
name: migration-troubleshooting
description: Diagnostic guide for MCPro ETL — stuck jobs, phase failures, consumer lag, DataHub errors, database problems
---

# Skill: Migration Troubleshooting

## Purpose

Diagnose and resolve MCPro ETL pipeline issues — stuck jobs, consumer failures, DataHub integration errors, and phase transition problems.

## When to Use

- A migration job stuck in `InProgress` > 20 minutes
- Consumer lag growing unexpectedly
- DataHub API returning errors
- Bulk migration phase not advancing

---

## Diagnostic Queries

```sql
-- Active migration status
SELECT * FROM v_active_migrations ORDER BY created_at DESC;

-- Stuck jobs > 20 min
SELECT id, client_id, entity_type, status, updated_at,
       TIMESTAMPDIFF(MINUTE, updated_at, NOW()) AS minutes_stuck
FROM migration_jobs
WHERE status = 'InProgress'
  AND updated_at < DATE_SUB(NOW(), INTERVAL 20 MINUTE);

-- Failed records for a job
SELECT * FROM v_failed_records WHERE migration_job_id = '<id>';

-- Bulk run failures
SELECT * FROM v_bulk_run_job_failures WHERE bulk_run_id = '<id>';
```

---

## Job Stuck in InProgress

Auto-recovery: `StuckJobRecoveryService` resets stuck jobs automatically after 20 minutes.

Manual fix:
```sql
UPDATE migration_jobs SET status = 'Pending', updated_at = NOW()
WHERE id = '<job-id>' AND status = 'InProgress';
```

---

## Consumer Lag Growing

Check Kafka-UI (http://localhost:8081) or DataDog `kafka.consumer.lag`.

| Cause | Fix |
|-------|-----|
| DataHub throttling 429 | Reduce `Migration:MaxConcurrency` |
| Slow DataHub GraphQL | Check `datahub.api.latency` in DataDog |
| Consumer exception loop | Check app logs for repeating errors |

---

## DataHub 429 Rate Limiting

Polly retries 3x (2s, 7s, 12s). If persistent:
1. Reduce `Migration:MaxConcurrency`
2. Reduce `Migration:BatchSize`

---

## Bulk Phase Not Advancing

Phase advances only when ALL jobs in current phase are `Completed`. Check:

```sql
SELECT phase, status, COUNT(*) as count
FROM migration_jobs
WHERE bulk_run_id = '<id>'
GROUP BY phase, status;
```

Use `/api/v1/migrations/bulk-runs/{id}/rerun` to retry failed jobs.

---

## MySQL Connection Pool Exhausted

Symptom: `Too many connections` error.

Fix: Reduce `Migration:MaxConcurrency` or increase `MaxPoolSize` in connection string.

---

## Recovery Services Reference

| Service | Trigger | Action |
|---------|---------|--------|
| `StuckJobRecoveryService` | Job InProgress > 20 min | Resets to Pending |
| `PersonDeduplicationBackgroundService` | Hourly | Resolves null DataHub IDs |
| `OrderBackgroundService` | If enabled | Backfills invoice refs |
| `PaymentBackfillBackgroundService` | If enabled | Updates payment refs |
