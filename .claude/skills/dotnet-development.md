---
name: dotnet-development
description: .NET 8 development standards and patterns for MCPro ETL — async, DI, EF Core, Dapper, Refit, Polly
---

# Skill: .NET Development Standards

## Purpose

Enforce consistent .NET 8 patterns across MCPro ETL development — async/await, DI, data access, and HTTP client patterns.

## When to Use

- Writing new services, extractors, or processors
- Reviewing .NET code for pattern compliance
- Debugging async or data access issues

---

## Async/Await Standards

All database and HTTP operations must be async. No `.Result`, `.Wait()`, or `Task.Run()` wrappers.

```csharp
// Correct
public async Task<List<MigrationRecord>> GetPendingAsync(CancellationToken ct)
    => await _context.MigrationRecords
        .Where(r => r.Status == RecordStatus.Pending)
        .AsNoTracking()
        .ToListAsync(ct);
```

---

## EF Core Patterns

- `AsNoTracking()` on all read-only queries — ETL reads never need change tracking
- `ExecuteUpdateAsync` for bulk status updates over `.SaveChangesAsync()` loops
- Pass `CancellationToken` to all EF Core async methods
- Max `Include()` depth: 2

---

## Dapper Patterns (Source SQL Server reads)

- Parameterized queries only — no string interpolation
- Use `QueryAsync<T>` with explicit column mapping
- `DateOnlyTypeHandler` is registered in `Program.cs` for `DateOnly` columns
- Always `await` and dispose connections

```csharp
using var connection = new SqlConnection(_connectionString);
var results = await connection.QueryAsync<PersonRecord>(
    "SELECT Id, FirstName FROM TblCdbPeople WHERE ClientId = @clientId",
    new { clientId });
```

---

## Refit HTTP Client (DataHub API)

- Interfaces in `src/EntityEnrichment/DataHub/Interfaces/`
- Registered via `AddRefitClient<T>()` in `ServiceCollectionExtensions.cs`
- Polly handler attached via `AddHttpMessageHandler<DataHubResilienceHandler>()`
- All methods must return `Task<T>` — never synchronous

---

## Polly Resilience

Configured in `DataHubResilienceHandler`: 3 retries at 2s / 7s / 12s, circuit breaker, 40s timeout per request. Do not add additional retry logic inside processors.

---

## Dependency Injection

- Register in `ServiceCollectionExtensions.cs`, not `Program.cs`
- `AddScoped<T>` for request-scoped; `AddSingleton<T>` for stateless
- `IOptions<T>` for configuration — never inject `IConfiguration` directly into services

---

## Validation Checklist

- [ ] All async methods have `Async` suffix
- [ ] `CancellationToken` threaded through async call chains
- [ ] `AsNoTracking()` on all EF Core reads
- [ ] Dapper uses parameterized SQL (no string interpolation)
- [ ] No `.Result` or `.Wait()` anywhere
- [ ] New services registered in `ServiceCollectionExtensions.cs`
- [ ] Configuration via `IOptions<T>`, not raw `IConfiguration`
