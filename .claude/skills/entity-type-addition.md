---
name: entity-type-addition
description: Step-by-step checklist for adding a new entity type to the MCPro ETL pipeline end-to-end
---

# Skill: Adding a New Entity Type

## Purpose

Guide the complete implementation of a new entity type across all layers of the MCPro ETL pipeline.

## When to Use

- Adding a new MCPro entity that needs to be migrated to DataHub
- Re-implementing a stub entity extractor/processor
- Extending an existing entity with new fields

## Inputs

- Entity name (e.g., `Scholarship`)
- Source SQL Server table(s) and key columns
- DataHub entity type identifier and API endpoint
- Phase assignment (1, 2, or 3 — based on dependencies)

## Outputs

Extractor, Mapper, Processor, constants, DI registration, tests, phase config, and CLAUDE.md update.

---

## Implementation Checklist (12 Steps)

### Step 1: Add Entity Type Constant

File: `src/Core/Models/EntityTypeConstants.cs`

```csharp
public const string Scholarship = "Scholarship";
```

### Step 2: Create the Source Mapper

File: `src/Extraction/Mappers/{Entity}ApiMapper.cs`

Map MCPro API response to `SourceEntity`. Follow `PersonApiMapper.cs` as the reference pattern.

### Step 3: Create the Extractor

File: `src/Extraction/Extractors/{Entity}Extractor.cs`

Implement `IEntityExtractor`. Use `AsNoTracking()` for all EF Core reads. Use Dapper for direct SQL Server reads.

```csharp
public class ScholarshipExtractor : ApiBasedExtractor, IEntityExtractor
{
    public async Task<List<object>> ExtractAsync(
        int clientId, DateTime startDate, DateTime endDate) { ... }
}
```

### Step 4: Create the DataHub Model

File: `src/Core/Models/DataHubMappingModel/{Entity}DataHubModel.cs`

Map fields from `SourceEntity` to DataHub API contract. Handle nulls gracefully.

### Step 5: Create the Processor

File: `src/EntityEnrichment/Processors/{Entity}Processor.cs`

Implement `IEntityProcessor`:
1. GraphQL dedup lookup via `DataHubService`
2. Build enriched `DataHubRequest`
3. Call `DataHubService.UpsertAsync()`
4. Update `migration_records` with `datahub_id`

### Step 6: Register in DI

File: `src/Infrastructure/DependencyInjection/ServiceCollectionExtensions.cs`

Register both extractor and processor.

### Step 7: Assign to Migration Phase

Add entity name to the correct phase in `appsettings.json` under `BulkMigration`.

| Phase | When to assign |
|-------|---------------|
| 1 | No DataHub dependencies |
| 2 | References Phase 1 entity (Person, Client, Event, etc.) |
| 3 | References Phase 2 entity (Invoice, Order, etc.) |

**Do not skip** — unassigned entities will not run in bulk migrations.

### Step 8: Add Mapping Table (if new ID mapping needed)

File: `src/Database/MappingTables_Create.sql`

Add `DHB_Map_{Entity}_Entity` table. Follow existing pattern:
- `Id BIGINT AUTO_INCREMENT PRIMARY KEY`
- `MDPClientID`, `ExternalKey`, `EntityName`
- `DataHubId` VARCHAR nullable
- `UNIQUE KEY (MDPClientID, ExternalKey, EntityName)` for idempotent upserts

### Step 9: Unit Test — Extractor

File: `tests/.../ServiceTests/Extraction/{Entity}ExtractorTests.cs`

Cover: successful extraction, empty result, date range filtering, null handling.

### Step 10: Unit Test — Processor

File: `tests/.../ServiceTests/EntityEnrichment/{Entity}ProcessorTests.cs`

Cover: successful enrichment, GraphQL dedup match, DataHub failure handling, record status updates.

### Step 11: Update Swagger (if new endpoint)

Add `[ProducesResponseType]` annotations and request/response DTOs.

### Step 12: Update CLAUDE.md

Add new entity to the domain model phase table in CLAUDE.md.

---

## Validation Checklist

- [ ] Extractor implements `IEntityExtractor`
- [ ] Processor implements `IEntityProcessor`
- [ ] Both registered in `ServiceCollectionExtensions.cs`
- [ ] Entity assigned to a phase in `BulkMigrationOptions`
- [ ] Entity constant in `EntityTypeConstants.cs`
- [ ] Unit tests for extractor AND processor
- [ ] `AsNoTracking()` on all read queries
- [ ] All calls are `async/await` — no `.Result` or `.Wait()`
- [ ] DataHub model handles null/missing fields
- [ ] CLAUDE.md entity table updated

---

## Example

Adding "Scholarship" entity (Phase 2, references Person):

```
New files:
  src/Extraction/Extractors/ScholarshipExtractor.cs
  src/Extraction/Mappers/ScholarshipApiMapper.cs
  src/EntityEnrichment/Processors/ScholarshipProcessor.cs
  src/Core/Models/DataHubMappingModel/ScholarshipDataHubModel.cs
  tests/.../ScholarshipExtractorTests.cs
  tests/.../ScholarshipProcessorTests.cs
```
