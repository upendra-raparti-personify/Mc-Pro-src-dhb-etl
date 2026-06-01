# MCPro ETL — Development Playbook

> Authoritative development standards for the MCPro History Migration ETL.

---

## Coding Standards

### Async/Await

All I/O operations must be `async`. Never use `.Result`, `.Wait()`, or `Task.Run()` wrappers.

```csharp
// Correct
public async Task<List<MigrationRecord>> GetPendingAsync(CancellationToken ct)
    => await _context.Records.Where(r => r.Status == RecordStatus.Pending)
        .AsNoTracking().ToListAsync(ct);
```

Pass `CancellationToken` through the entire async call chain.

### Naming

- PascalCase: classes, methods, properties, constants
- camelCase: local variables, parameters
- File names match class names exactly
- Async methods have `Async` suffix

### Comments

Default: no comments. Add a single line only when the WHY is non-obvious (workarounds, hidden constraints, subtle invariants). Never explain what the code does.

---

## Adding Entity Types

Complete all 12 steps in `.claude/skills/entity-type-addition.md`.

| Step | Location |
|------|---------|
| Constant | `src/Core/Models/EntityTypeConstants.cs` |
| Source Mapper | `src/Extraction/Mappers/{Entity}ApiMapper.cs` |
| Extractor | `src/Extraction/Extractors/{Entity}Extractor.cs` |
| DataHub Model | `src/Core/Models/DataHubMappingModel/{Entity}DataHubModel.cs` |
| Processor | `src/EntityEnrichment/Processors/{Entity}Processor.cs` |
| DI Registration | `src/Infrastructure/DependencyInjection/ServiceCollectionExtensions.cs` |
| Phase Assignment | `appsettings.json` > `BulkMigration` phase arrays |
| Mapping Table | `src/Database/MappingTables_Create.sql` |
| Tests | `tests/.../Extraction/` and `tests/.../EntityEnrichment/` |

Phase assignment is mandatory — unassigned entities will not run in bulk migrations.

---

## API Standards

- Base path: `/api/v1/migrations/`
- Every non-health endpoint requires `[ApiKeyAuthorize(Permission = "...")]`
- Async operations return `202 Accepted` not `200 OK`
- All action methods must have `[ProducesResponseType]` for every status code
- Never rename or remove existing URL paths — add new paths only

---

## Database Standards

### MySQL — Tracking DB (EF Core)

- `AsNoTracking()` on all read queries — no change tracking needed for ETL
- `ExecuteUpdateAsync` for bulk status updates (not SaveChanges loops)
- `DATETIME` columns not `TIMESTAMP` (timezone and 2038 reasons)
- All schema scripts must be idempotent (`CREATE TABLE IF NOT EXISTS`)

### SQL Server — Source DB (Dapper)

- Parameterized queries only — no string interpolation
- Read-only — never write to source SQL Server

### Schema Scripts Run Order

1. `migration_schema.sql`
2. `bulk_migration_schema.sql`
3. `MappingTables_Create.sql`
4. `MappingUtilityFunctions.sql` (optional)

---

## Kafka Standards

- Topic names stored in `KafkaOptions` — never hardcoded
- Partition key: `clientId.ToString()` for per-client ordering
- Max message size: 20 MB — validate before publishing
- Manual offset commit — commit only after successful processing
- Consumer group: `MCPro-migration-consumer-group`

---

## Event Standards

Schema changes to `MigrationJobMessage` and `EntityBatchMessage` must be backward compatible — add optional fields only; never remove or rename existing fields.

---

## Security Standards

- No secrets in source code or `appsettings.json` — environment variables only
- All Dapper queries use `@param` parameterized SQL (no string interpolation)
- Do not log API keys, OAuth2 tokens, connection strings, or PII
- New HTTP endpoints must have `[ApiKeyAuthorize]`

---

## Pull Request Standards

### Before Opening

- [ ] `dotnet build` and `dotnet test` pass
- [ ] No `.Result` or `.Wait()` introduced
- [ ] No secrets in any file
- [ ] Swagger updated for new/changed endpoints
- [ ] CLAUDE.md updated if architecture changes
- [ ] New entity assigned to correct phase

### PR Description Must Include

- Why the change was made (not what the code does)
- Testing approach
- Any new environment variables or DB schema changes required

---

## Release Standards

### Versioning (Semantic)

- MAJOR: breaking API or schema changes
- MINOR: new features (entity type, endpoint)
- PATCH: bug fixes

### Release Process

1. Create `release/1.2.3` branch from `main`
2. Push triggers `push-image.yml` — Docker image pushed to ECR tagged `1.2.3` and `latest`
3. Deploy to target environment with env vars
4. Verify: `GET /api/health/detailed` returns 200

---

## Documentation Standards

- **CLAUDE.md** — update when architecture changes; keep under 200 lines
- **README.md** — update when setup, env vars, or deployment steps change
- **Mermaid diagrams** — must reflect actual system flow after changes
- **Code comments** — only for non-obvious WHY; never for WHAT
