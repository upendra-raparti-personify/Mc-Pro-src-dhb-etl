# MCPro History Migration ETL — AI Context

## Project Overview

Kafka-driven ETL pipeline migrating historical data from the legacy **MCPro (YourAlumni)** SQL Server database into Momentive's **DataHub** platform. Supports single-client and phased bulk migrations across 12 entity types with full tracking, retry, and idempotent enrichment.

**Stakeholders:** Momentive Data Platform team, MCPro product team  
**Repo:** MCProHistoryMigration (solution: `MCProHistoryMigration.sln`)

---

## Architecture Overview

**Style:** Layered / Clean Architecture with Kafka-driven asynchronous processing  
**Flow:**

```
API -> MigrationOrchestrator -> [Kafka: migration-jobs]
  -> MigrationJobConsumer -> IEntityExtractor -> ExtractionService
  -> [Kafka: migration-batches]
  -> ConsumerOrchestrator -> IEntityProcessor -> DataHubService -> DataHub API
```

Two-stage pipeline: **Extraction** (source SQL Server to Kafka) and **Enrichment** (Kafka to DataHub). Decoupled via Kafka for backpressure and horizontal scaling.

---

## Technology Stack

| Concern | Technology |
|---------|-----------|
| Language/Runtime | C# / .NET 8 ASP.NET Core |
| Message Broker | Apache Kafka (Confluent 2.3.0), 2 topics, 3 partitions |
| Tracking DB | MySQL 8.0 (AWS RDS) — EF Core + Dapper |
| Source DB | SQL Server — Dapper read-only |
| DataHub Integration | REST + GraphQL via Refit 7.2.22 |
| Auth (DataHub) | OAuth2 / FusionAuth |
| Resilience | Polly 8.2.0 — retry [2s, 7s, 12s], circuit breaker, timeout 40s |
| Observability | DataDog APM (Trace 3.32.1) + StatsD DogStatsD 9.0.0 |
| Testing | xUnit + Moq + FluentAssertions |
| CI/CD | GitHub Actions -> AWS ECR (OIDC auth) |
| Containers | Docker (multi-stage), docker-compose for local dev |

---

## Domain Model

### Entity Types and Phase Ordering

**INVARIANT: phases must execute in order. Phase 2 depends on Phase 1; Phase 3 depends on Phase 2.**

| Phase | Entities | Dependencies |
|-------|----------|-------------|
| 1 | Person, Client, Event, Product, Article, Engagement, GLAccount | None |
| 2 | Invoice, Order, Membership, EventRegistration | Phase 1 |
| 3 | Payment | Phase 2 |

Phase coordinator (`MigrationPhaseCoordinatorService`) polls every 2 minutes to advance phases in bulk runs.

---

## API Landscape

**Base path:** `/api/v1/migrations/`  
**Auth:** `X-API-KEY` header — permission-based (initiate, status, retry, stop)  
**No auth:** `/api/health`, `/api/health/detailed`

Key endpoints:
- `POST /initiate` — single client migration
- `POST /bulk-initiate` — phased bulk migration (202 Accepted)
- `GET /status/{migrationId}` — poll progress
- `POST /retry` — retry failed records
- `GET /bulk-runs/{id}/status` — bulk run progress
- `POST /clients/initiate` — sync clients from source

---

## Event Architecture

| Topic | Purpose | Partitions | Retention |
|-------|---------|-----------|----------|
| `MCPro-migration-jobs` | Extraction job queue | 3 | 7 days |
| `MCPro-migration-batches` | Enrichment batch queue | 3 | 7 days |

**Max message size:** 20 MB. Consumer group: `MCPro-migration-consumer-group`. Manual offset commit.

---

## Security Architecture

- **API auth:** `X-API-KEY` header with per-key permission model (`ApiKeyAuthorizeAttribute`)
- **DataHub:** OAuth2 client credentials via FusionAuth; token cached in `OAuth2TokenService`
- **Secrets:** All credentials injected via environment variables — never hardcoded
- **Source API:** Bearer token via `SourceApiOptions`
- No PII stored in migration tracking tables (only external IDs + status)

---

## Infrastructure Architecture

- **Hosting:** Containerized (AWS ECR, Kubernetes-ready)
- **CI:** `ci-build.yml` — runs on PR to `main`/`release/*`
- **CD:** `push-image.yml` — builds/pushes Docker image to ECR on `release/*` tags
- **Local dev:** `docker-compose.yml` starts Zookeeper, Kafka, Kafka-UI (port 8081), MySQL (port 3307)
- **DB schema:** run in order: `migration_schema.sql` -> `bulk_migration_schema.sql` -> `MappingTables_Create.sql`

---

## Development Standards

- **Branches:** `main` (protected), `release/*` (triggers CD), feature branches
- **PRs:** Target `main`; must include tests; `ci-build.yml` must pass
- **Testing:** xUnit required for all extractors and processors; Moq for dependencies
- **New entity type:** Extractor + Mapper + Processor + DI registration + tests + phase assignment
- **Async:** All DB and HTTP calls must be `async/await` — no `.Result` or `.Wait()`
- **DB reads:** Always `AsNoTracking()` for EF Core read queries and Dapper source reads

---

## Architectural Constraints

- Kafka message max: **20 MB** (enforced in broker config and producer)
- DataHub timeout: **40s** with 3 retries (Polly exponential backoff)
- Phase ordering is a **domain invariant** — never skip or reorder phases
- Idempotent upsert by external ID — safe to re-run migrations
- Batch size: 250 records (configurable via `MigrationOptions:BatchSize`)

---

## Known Technical Debt

- No `.editorconfig` or `global.json` — code style not tooling-enforced
- `OrderBackground` and `PaymentBackfill` background services disabled pending validation
- Some unit test stubs not yet fully implemented (entity-specific edge cases)
- MySQL used as tracking DB (early docs reference PostgreSQL — MySQL is current)
