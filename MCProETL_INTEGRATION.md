# MCProETL Integration Summary

This document summarizes the changes made to integrate MCProETL extraction patterns into the MCProHistoryMigration project.

## Overview

The MCProHistoryMigration project was updated to follow the extraction patterns and configurations from the MCProETL reference project. This ensures consistency, performance, and proven best practices for data extraction.

## Key Changes

### 1. Database Provider Migration

**From PostgreSQL to SQL Server:**
- Updated project dependency from `Npgsql.EntityFrameworkCore.PostgreSQL` to `Microsoft.EntityFrameworkCore.SqlServer`
- Changed connection string configuration to use SQL Server format
- Updated `ServiceCollectionExtensions.cs` to use `UseSqlServer()` instead of `UseNpgsql()`

### 2. Database Naming Conventions

**SQL Server PascalCase Convention:**

#### Source Database (SourceDbContext)
- **Tables:** Changed from `snake_case` to `PascalCase`
  - `persons` → `Persons`
  - `orders` → `Orders`
  - `payments` → `Payments`
  
- **Columns:** Changed from `snake_case` to `PascalCase`
  - `person_id` → `PersonId`
  - `first_name` → `FirstName`
  - `order_date` → `OrderDate`
  - etc.

#### Migration Database (MigrationDbContext)
- **Tables:**
  - `migration_jobs` → `MigrationJobs`
  - `migration_batches` → `MigrationBatches`
  - `migration_records` → `MigrationRecords`
  
- **Columns:**
  - `migration_id` → `MigrationId`
  - `client_id` → `ClientId`
  - `entity_type` → `EntityType`
  - `external_id` → `ExternalId`
  - `datahub_id` → `DataHubId`
  - `raw_data` → `RawData` (changed from `jsonb` to `nvarchar(max)`)
  - etc.

### 3. Extraction Pattern Implementation

**Added `ExtractAsync` method to all extractors:**

```csharp
public async Task<List<object>> ExtractAsync(
    string? startDate = null,
    string? endDate = null,
    CancellationToken cancellationToken = default)
{
    _logger.LogInformation(
        "Starting {EntityType} extraction. Date range: {StartDate} to {EndDate}",
        nameof(PersonEntity),
        startDate ?? "None",
        endDate ?? "None");

    var query = _context.Persons
        .AsNoTracking()
        // .Include(p => p.Addresses)
        // .Include(p => p.Contacts)
        .AsQueryable();

    // Apply date filters if provided
    if (!string.IsNullOrEmpty(startDate) && DateTime.TryParse(startDate, out var start))
    {
        query = query.Where(p => p.CreatedDate >= start);
    }

    if (!string.IsNullOrEmpty(endDate) && DateTime.TryParse(endDate, out var end))
    {
        query = query.Where(p => p.CreatedDate <= end);
    }

    var entities = await query.ToListAsync(cancellationToken);
    
    _logger.LogInformation(
        "Completed {EntityType} extraction. Total records: {Count}",
        nameof(PersonEntity),
        entities.Count);

    return entities.Cast<object>().ToList();
}
```

**Key Features:**
- Uses `AsNoTracking()` for better read performance
- Includes related entities using `.Include()` (commented out, ready for schema confirmation)
- Date range filtering support
- Comprehensive logging
- Proper cancellation token support

### 4. Configuration Enhancements

#### Added ProductConfig
**File:** `Infrastructure/Configuration/ProductConfig.cs`

```csharp
public class ProductConfig
{
    public string ProductId { get; set; } = string.Empty;
    public string SourceSystem { get; set; } = string.Empty;
    public Dictionary<string, string> Canonicalizers { get; set; } = new();
}
```

#### Enhanced DataHubOptions
**File:** `Infrastructure/Configuration/DataHubOptions.cs`

Added properties:
- `BaseGetUrl`: For GET operations
- `Scope`: OAuth scope for DataHub API
- `SourceSystem`: Source system identifier

#### Updated appsettings.json

**DataHub Configuration (from MCProETL):**
```json
"DataHub": {
  "BaseUrl": "https://api.survey.fm",
  "BaseGetUrl": "https://api.survey.fm",
  "TokenUrl": "https://api.survey.fm/oauth/token",
  "ClientId": "WlhOeldERmZaR0YwWVdoMVlsOWpaR1U9",
  "ClientSecret": "c0dXSjJaWGxmWlcxaGFXd3RZMlJsUFE9PQ==",
  "Scope": "email",
  "SourceSystem": "youralumni"
}
```

**ProductConfig (from MCProETL):**
```json
"ProductConfig": {
  "ProductId": "youralumni",
  "SourceSystem": "youralumni",
  "Canonicalizers": {
    "person": "Person",
    "order": "Order",
    "payment": "Payment"
  }
}
```

### 5. Service Registration Updates

**File:** `Infrastructure/DependencyInjection/ServiceCollectionExtensions.cs`

Changes:
```csharp
// Database contexts
services.AddDbContext<SourceDbContext>(options =>
    options.UseSqlServer(configuration.GetConnectionString("SourceDatabase")));

services.AddDbContext<MigrationDbContext>(options =>
    options.UseSqlServer(configuration.GetConnectionString("MigrationDatabase")));

// Product configuration
services.Configure<ProductConfig>(configuration.GetSection("ProductConfig"));
services.AddSingleton(sp => sp.GetRequiredService<IOptions<ProductConfig>>().Value);
```

### 6. Interface Updates

**File:** `Core/Interfaces/IEntityExtractor.cs`

Added method:
```csharp
Task<List<object>> ExtractAsync(
    string? startDate = null,
    string? endDate = null,
    CancellationToken cancellationToken = default);
```

This provides flexibility for both batch extraction and full extraction modes.

## Migration Checklist

When setting up the project for the first time, ensure:

- [ ] SQL Server is installed and accessible
- [ ] Connection strings in `appsettings.json` are updated with your environment
- [ ] Source database (`YourAlumni`) exists with proper schema
- [ ] Migration database exists (will be created by EF migrations)
- [ ] DataHub credentials are valid
- [ ] ProductConfig matches your product setup

## Database Schema Verification

Before running extractions, verify that the source database schema matches the entity mappings:

1. **Check table names:** Persons, Orders, Payments
2. **Verify column names:** Use PascalCase (PersonId, FirstName, etc.)
3. **Review relationships:** Uncomment `.Include()` statements in extractors if navigation properties exist
4. **Test queries:** Run sample queries to ensure mappings are correct

## Next Steps

1. **Create EF Migrations:**
   ```bash
   dotnet ef migrations add InitialMigration --context MigrationDbContext
   dotnet ef database update --context MigrationDbContext
   ```

2. **Add Navigation Properties** (if needed):
   - Update entity classes with navigation properties
   - Uncomment `.Include()` statements in extractors

3. **Test Extraction:**
   - Start with a small date range
   - Verify data is extracted correctly
   - Check Kafka messages are published
   - Confirm enrichment and DataHub publishing works

4. **Performance Tuning:**
   - Adjust batch sizes in `MigrationOptions`
   - Monitor SQL Server query performance
   - Optimize Include statements based on actual needs

## Benefits of MCProETL Integration

1. **Proven Patterns:** Uses extraction patterns tested in production
2. **Better Performance:** `AsNoTracking()` improves read performance
3. **SQL Server Native:** Optimized for SQL Server conventions
4. **Real Configuration:** Uses actual DataHub credentials and endpoints
5. **Comprehensive Logging:** Better observability and debugging
6. **Flexible Extraction:** Supports both full and filtered extractions

## References

- MCProETL Project: Reference implementation for extraction patterns
- SQL Server Naming Conventions: PascalCase for tables and columns
- DataHub API: https://api.survey.fm
- Entity Framework Core: https://docs.microsoft.com/ef/core/

---

**Last Updated:** 2024
**Integration Status:** ✅ Complete - Build Successful
