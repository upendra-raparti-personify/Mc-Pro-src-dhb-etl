---
name: sql-review
description: SQL review checklist for MCPro ETL — schema changes, migration scripts, mapping tables, and stored procedures
---

# Skill: SQL Review

## Purpose

Review MySQL schema changes and migration scripts for correctness, safety, idempotency, and performance.

## When to Use

- Adding or modifying tables in `src/Database/*.sql`
- Reviewing new mapping tables or stored procedures
- Assessing performance of migration status queries

---

## Schema Standards

### Mapping Tables

All entity mapping tables (`DHB_Map_{Entity}_Entity`) must follow this pattern:

```sql
CREATE TABLE IF NOT EXISTS DHB_Map_Person_Entity (
    Id BIGINT NOT NULL AUTO_INCREMENT,
    MDPClientID INT NOT NULL,
    ExternalKey VARCHAR(255) NOT NULL,
    EntityName VARCHAR(100) NOT NULL,
    DataHubId VARCHAR(255),
    CreatedAt DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    UpdatedAt DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
    PRIMARY KEY (Id),
    UNIQUE KEY uq_client_key_entity (MDPClientID, ExternalKey, EntityName),
    INDEX idx_datahub_id (DataHubId),
    INDEX idx_client (MDPClientID)
);
```

**Required:** `UNIQUE KEY (MDPClientID, ExternalKey, EntityName)` enables idempotent `ON DUPLICATE KEY UPDATE`.

### Migration Scripts

- Use `CREATE TABLE IF NOT EXISTS` — scripts must be idempotent
- No `DROP TABLE` or `DROP COLUMN` without explicit data migration plan
- Use explicit column names in `INSERT` — never `INSERT INTO t VALUES (...)`
- Use `DATETIME` not `TIMESTAMP` (avoids 2038 issue and timezone surprises)

---

## Performance Review

For queries on `migration_records` (millions of rows):
- Filter on `migration_job_id` first (indexed)
- Avoid `SELECT *`
- Use bulk `UPDATE ... WHERE status = 'Pending' AND batch_id = ?`

---

## Validation Checklist

- [ ] All new tables use `CREATE TABLE IF NOT EXISTS`
- [ ] Mapping tables have `UNIQUE KEY (MDPClientID, ExternalKey, EntityName)`
- [ ] Datetime columns use `DATETIME` not `TIMESTAMP`
- [ ] Indexes on foreign key columns and common filter columns
- [ ] Scripts are idempotent (safe to re-run)
- [ ] No `DROP TABLE` without data migration plan
- [ ] Views reference indexed columns in WHERE clauses
