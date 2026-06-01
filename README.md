# MCPro History Migration ETL

> Enterprise-grade Kafka-driven pipeline migrating historical data from MCPro (YourAlumni) to the Momentive DataHub platform.

[![CI Build](https://github.com/your-org/MCProHistoryMigration/actions/workflows/ci-build.yml/badge.svg)](https://github.com/your-org/MCProHistoryMigration/actions/workflows/ci-build.yml)

---

## Project Overview

The MCPro History Migration ETL is a .NET 8 microservice that extracts historical records from the legacy MCPro SQL Server database and publishes them — enriched with DataHub entity IDs — to Momentive's unified DataHub platform. It supports:

- **Single-client migrations** with manual lifecycle control
- **Phased bulk migrations** across hundreds of clients with automatic dependency ordering
- **Idempotent re-runs** — safe to retry failed records
- **Real-time observability** via DataDog APM and custom StatsD metrics

---

## Business Context

MCPro (YourAlumni) is a legacy alumni engagement system used by schools/organizations. Momentive DataHub is the new unified data platform. This ETL bridges them by:

1. Reading entities from MCPro SQL Server (Persons, Events, Invoices, Payments, etc.)
2. Resolving DataHub IDs via GraphQL lookups (deduplication)
3. Bulk-upserting enriched records to DataHub REST API

**Phase ordering is a domain invariant** — certain entities must exist in DataHub before others can be created:

| Phase | Entities | Reason |
|-------|----------|--------|
| 1 | Person, Client, Event, Product, Article, Engagement, GLAccount | No dependencies |
| 2 | Invoice, Order, Membership, EventRegistration | Reference Phase 1 entities |
| 3 | Payment | References Phase 2 entities |

---

## Architecture Overview

### System Flow

```mermaid
flowchart TD
    A[REST API] -->|InitiateMigration| B[MigrationOrchestrator]
    B -->|MigrationJobMessage| C[(Kafka: migration-jobs)]
    C --> D[MigrationJobConsumer]
    D --> E[IEntityExtractor]
    E -->|SQL Server reads| F[(Source: SQL Server)]
    E --> G[ExtractionService]
    G -->|Batch records| H[(MySQL: tracking DB)]
    G -->|EntityBatchMessage| I[(Kafka: migration-batches)]
    I --> J[ConsumerOrchestrator]
    J --> K[IEntityProcessor]
    K -->|GraphQL dedup| L[DataHubService]
    K -->|REST upsert| L
    L --> M[(DataHub API)]
    H -.->|Status tracking| A
```

### Bulk Migration Phase State

```mermaid
stateDiagram-v2
    [*] --> Phase1Running: bulk-initiate
    Phase1Running --> Phase1Complete: all Phase1 jobs done
    Phase1Complete --> Phase2Running: coordinator poll 2min
    Phase2Running --> Phase2Complete: all Phase2 jobs done
    Phase2Complete --> Phase3Running: coordinator poll 2min
    Phase3Running --> BulkComplete: all Phase3 jobs done
    Phase1Running --> Failed: job failure
    Phase2Running --> Failed: job failure
    Phase3Running --> Failed: job failure
    Failed --> Phase1Running: rerun failed jobs
```

### Single Client Migration Sequence

```mermaid
sequenceDiagram
    participant Client
    participant API
    participant Orchestrator
    participant Kafka
    participant Extractor
    participant Processor
    participant DataHub

    Client->>API: POST /initiate {clientId, entityTypes, dateRange}
    API->>Orchestrator: InitiateMigration()
    Orchestrator->>MySQL: Create migration_job Pending
    Orchestrator->>Kafka: Publish MigrationJobMessage
    Kafka->>Extractor: Consume job
    Extractor->>SQLServer: Query entities
    Extractor->>MySQL: Create migration_batches
    Extractor->>Kafka: Publish EntityBatchMessages
    Kafka->>Processor: Consume batch
    Processor->>DataHub: GraphQL dedup lookup
    Processor->>DataHub: REST bulk upsert
    Processor->>MySQL: Update records Complete or Failed
    Client->>API: GET /status/{migrationId}
    API-->>Client: {progress, completed, failed}
```

---

## Solution Structure

```
MCProHistoryMigration/
├── MCProHistoryMigration.sln
├── CLAUDE.md                          # AI context for this repo
├── README.md
├── .github/workflows/
│   ├── ci-build.yml                   # PR validation
│   └── push-image.yml                 # Docker ECR publish
├── src/
│   ├── MCProHistoryMigration.csproj
│   ├── Program.cs                     # App bootstrap and DI
│   ├── Dockerfile
│   ├── docker-compose.yml
│   ├── appsettings.json
│   ├── appsettings.Development.json
│   ├── API/                           # Controllers and DTOs
│   │   ├── Controllers/               # MigrationsController, HealthController
│   │   └── DTOs/                      # Request/Response models
│   ├── Core/                          # Interfaces and Domain models
│   │   ├── Interfaces/                # All service/repo contracts
│   │   └── Models/                    # Domain, DataHub, Mapping models
│   ├── Extraction/                    # Phase 1: Extract from SQL Server
│   │   ├── Extractors/                # Per-entity extractors (Strategy pattern)
│   │   ├── Mappers/                   # API response to SourceEntity mappers
│   │   ├── Services/                  # ExtractionService, DeduplicationService
│   │   └── Orchestration/             # MigrationOrchestrator, BulkOrchestrator
│   ├── EntityEnrichment/              # Phase 2: Enrich and publish to DataHub
│   │   ├── Processors/                # Per-entity processors (Strategy pattern)
│   │   ├── DataHub/                   # DataHubService, OAuth2TokenService
│   │   └── Orchestration/             # ConsumerOrchestrator
│   ├── Infrastructure/                # Cross-cutting concerns
│   │   ├── Configuration/             # Options classes
│   │   ├── Database/                  # EF Core context, Dapper handlers
│   │   ├── Repositories/              # IMigrationRepository implementations
│   │   ├── BackgroundServices/        # Phase coordinator, dedup, backfill
│   │   └── Observability/             # DataDog metrics, not-found cache
│   └── Database/                      # SQL schema scripts
│       ├── migration_schema.sql
│       ├── bulk_migration_schema.sql
│       ├── MappingTables_Create.sql
│       └── MappingUtilityFunctions.sql
└── tests/
    └── MCProHistoryMigrations.UnitTests/
        ├── ApiTests/
        └── ServiceTests/
```

---

## Technology Stack

| Layer | Technology | Version |
|-------|-----------|---------|
| Runtime | .NET / ASP.NET Core | 8.0 LTS |
| Language | C# | 12 |
| Message Broker | Apache Kafka (Confluent) | 2.3.0 |
| Tracking Database | MySQL (AWS RDS) | 8.0 |
| ORM tracking | Entity Framework Core | 8.0.2 |
| ORM source reads | Dapper | 2.1.35 |
| HTTP Client | Refit | 7.2.22 |
| Resilience | Polly | 8.2.0 |
| APM | DataDog Trace | 3.32.1 |
| Metrics | DogStatsD-CSharp | 9.0.0 |
| API Docs | Swashbuckle Swagger | 6.5.0 |
| Unit Testing | xUnit + Moq + FluentAssertions | 2.5.3 / 4.20 / 6.12 |

---

## Prerequisites

| Requirement | Version | Purpose |
|-------------|---------|---------|
| .NET SDK | 8.0+ | Build and run |
| Docker Desktop | 4.x+ | Local Kafka and MySQL |
| AWS CLI | 2.x | ECR authentication deploy only |
| DataDog Agent | 7.x | Local APM optional |

---

## Local Development Setup

### 1. Clone and configure

```bash
git clone <repo-url>
cd MCProHistoryMigration
# Edit src/appsettings.Development.json with your local/dev values
```

### 2. Start infrastructure

```bash
cd src
docker compose up -d
```

Starts: Zookeeper, Kafka, Kafka-UI at http://localhost:8081, MySQL on port 3307.

### 3. Run the application

```bash
cd src
dotnet run
```

Swagger UI: http://localhost:8080/swagger

---

## Docker Setup

### Services

| Service | Image | Port | Purpose |
|---------|-------|------|---------|
| zookeeper | cp-zookeeper:7.6.1 | 2181 | Kafka coordination |
| kafka | cp-kafka:7.6.1 | 9092 ext, 9093 int | Message broker |
| kafka-ui | kafka-ui:latest | 8081 | Kafka web UI |
| mysql | mysql:8.0 | 3307 | Migration tracking DB |

### Build and run container

```bash
docker build -t mcpro-etl -f src/Dockerfile .
docker run -p 8080:8080 \
  -e ConnectionStrings__MigrationDatabase="Server=...;Database=datahub;..." \
  -e Kafka__BootstrapServers="kafka:9093" \
  -e DataHub__BaseUrl="https://api.example.com" \
  mcpro-etl
```

---

## Environment Variables

| Variable | Required | Description |
|----------|----------|-------------|
| `ConnectionStrings__MigrationDatabase` | Yes | MySQL connection string |
| `Kafka__BootstrapServers` | Yes | Kafka broker addresses |
| `Kafka__MigrationJobsTopic` | Yes | Extraction job topic name |
| `Kafka__MigrationBatchesTopic` | Yes | Enrichment batch topic name |
| `DataHub__BaseUrl` | Yes | DataHub REST API base URL |
| `DataHub__TokenUrl` | Yes | FusionAuth OAuth2 token endpoint |
| `DataHub__ClientId` | Yes | OAuth2 client ID |
| `DataHub__ClientSecret` | Yes | OAuth2 client secret |
| `SourceApis__BaseUrl` | Yes | MCPro source API base URL |
| `SourceApis__ServiceId` | Yes | MCPro service identifier |
| `ApiKeys__0__Key` | Yes | First API key for REST auth |
| `DataDog__ServiceName` | No | DataDog service name |
| `DataDog__Environment` | No | DataDog environment tag |
| `PersonDeduplication__Enabled` | No | Enable dedup background service default true |
| `OrderBackground__Enabled` | No | Enable order backfill service default false |
| `PaymentBackfill__Enabled` | No | Enable payment backfill service default false |

---

## Database Setup

Connect to MySQL on port 3307 and run scripts in order:

```sql
SOURCE src/Database/migration_schema.sql;
SOURCE src/Database/bulk_migration_schema.sql;
SOURCE src/Database/MappingTables_Create.sql;
SOURCE src/Database/MappingUtilityFunctions.sql;
```

---

## Running the Application

### Full pipeline (default)

```bash
dotnet run --project src/MCProHistoryMigration.csproj
```

### API only

Set in `appsettings.json`:
```json
"ConsumerBackground": { "Enabled": false },
"MigrationJobConsumer": { "Enabled": false }
```

| Mode | Use case |
|------|---------|
| Full pipeline | Normal operation — extraction and enrichment active |
| API only | Management and status queries without Kafka consumers |
| Consumer only | Headless enrichment to process existing Kafka backlog |

---

## Running Tests

```bash
dotnet test tests/MCProHistoryMigrations.UnitTests/MCProHistoryMigrations.UnitTests.csproj
```

With coverage:

```bash
dotnet test --collect:"XPlat Code Coverage"
```

---

## CI/CD Overview

| Workflow | Trigger | Action |
|----------|---------|--------|
| `ci-build.yml` | PR to `main` or `release/*` | Restore, build Release, run all tests |
| `push-image.yml` | Push to `release/*` branch or git tag | Docker build, push to AWS ECR via OIDC |

---

## Deployment Process

1. Create `release/1.2.3` branch from `main`
2. GitHub Action authenticates to ECR via OIDC — no stored AWS credentials needed
3. Builds Docker image, pushes tagged `1.2.3` and `latest` to ECR
4. Deploy to target environment (ECS/Kubernetes) with environment-specific variables
5. Verify: `GET /api/health/detailed`

---

## Monitoring and Observability

### SQL Status Views

```sql
SELECT * FROM v_active_migrations;
SELECT * FROM v_failed_records WHERE migration_job_id = '<id>';
SELECT * FROM v_bulk_run_job_failures WHERE bulk_run_id = '<id>';
```

### DataDog

- Service name: `dhbhistorypub` (via `DataDog__ServiceName`)
- Pre-configured monitors: `monitoring/datadog-monitors.json`
- Tracks: migration record throughput, DataHub API latency, Kafka consumer lag

---

## Troubleshooting

| Symptom | Cause | Resolution |
|---------|-------|-----------|
| Job stuck `InProgress` > 20 min | Consumer crashed mid-job | `StuckJobRecoveryService` auto-resets; or manually set status = `Pending` |
| Consumer lag growing | DataHub throttling | Reduce `Migration:MaxConcurrency` |
| DataHub 429 errors | Rate limit exceeded | Polly retries 3x; if persistent, reduce batch concurrency |
| Duplicate key on mapping tables | Re-run of migrated records | Expected — mapping tables use `ON DUPLICATE KEY UPDATE` |
| Phase 2 not starting | Phase coordinator poll delay | Wait up to 2 minutes; check service logs |
| MySQL connection pool exhausted | Too many concurrent consumers | Increase MySQL pool max or reduce concurrency |

---

## Security Considerations

- API keys injected via environment variables — never commit real keys to git
- `DataHub__ClientSecret` must be environment variable, never in source
- `.gitignore` excludes `secrets.json`, `*.env`, `.claude/settings.local.json`
- No PII stored in migration tracking tables — only external IDs and status
- Full audit trail in `migration_records` via `created_at`, `updated_at`

---

## Contributing Guidelines

### Branch Naming

```
feature/short-description
fix/bug-description
release/1.2.3
```

### Pull Request Checklist

- [ ] Unit tests added for all new extractors/processors
- [ ] Swagger annotations updated for new endpoints
- [ ] New entity type assigned to correct phase in `BulkMigrationOptions`
- [ ] `AsNoTracking()` used on all read-only EF Core queries
- [ ] No `.Result` or `.Wait()` anywhere — async/await throughout
- [ ] No secrets or credentials in code or config files
- [ ] CLAUDE.md updated if architecture changes

### Adding a New Entity Type

See [.claude/skills/entity-type-addition.md](.claude/skills/entity-type-addition.md) for the full step-by-step checklist.

---

## Architecture References

| Document | Purpose |
|----------|---------|
| [CLAUDE.md](CLAUDE.md) | AI context and architectural constraints |
| [MCProETL_INTEGRATION.md](MCProETL_INTEGRATION.md) | Integration migration notes |
| [PROJECT_SUMMARY.md](PROJECT_SUMMARY.md) | Technical design summary |
| [QUICKSTART.md](QUICKSTART.md) | Minimal setup guide |
| [docs/development-playbook.md](docs/development-playbook.md) | Full development standards |

---

## Related Documentation

- Momentive DataHub API Documentation (internal)
- FusionAuth OAuth2 Configuration (internal)
- MCPro Source API Reference (internal)
- DataDog Dashboard: `dhbhistorypub` service
