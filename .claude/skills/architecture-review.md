---
name: architecture-review
description: Architecture review for MCPro ETL — Clean Architecture compliance, Kafka contracts, phase invariants, resilience patterns
---

# Skill: Architecture Review

## Purpose

Review architectural changes against MCPro ETL's established patterns — layering, Kafka contracts, phase ordering invariants, and resilience.

## When to Use

- Proposing significant structural changes (new layers, new services)
- Reviewing PRs that cross layer boundaries
- Evaluating new integration patterns

---

## Layering Rules

```
API -> Core (interfaces/models) -> Extraction/EntityEnrichment -> Infrastructure
```

Flag:
- `Infrastructure` code imported directly into `Extraction` or `EntityEnrichment`
- Business logic in controllers (must delegate to orchestrators)
- `Core` interfaces depending on infrastructure types

---

## Phase Ordering Invariant

Never violate phase dependency ordering. When reviewing phase assignment changes:

| Change | Check |
|--------|-------|
| Entity moved Phase 2 to Phase 1 | Does it reference any Phase 1 entity in DataHub? |
| New entity added to Phase 2 | Does it depend on Person, Client, or other Phase 1 types? |

---

## Kafka Contract Stability

`MigrationJobMessage` and `EntityBatchMessage` schema changes require backward compatibility. New topics must follow naming: `MCPro-{purpose}-{type}`.

---

## Strategy Pattern

All entity-specific behavior must be behind `IEntityExtractor` or `IEntityProcessor`. No `switch` on entity type in orchestrators — use DI-registered strategy resolution.

---

## Resilience

- HTTP calls to DataHub must go through Polly (`DataHubResilienceHandler`)
- Do not add retry logic inside processors
- Background services must handle `OperationCanceledException` for graceful shutdown

---

## Validation Checklist

- [ ] No layer dependency violations
- [ ] Phase assignments reviewed for dependency correctness
- [ ] No switch-on-entity-type in orchestrators
- [ ] New HTTP clients use Polly resilience handler
- [ ] Background services handle `CancellationToken`
- [ ] Kafka schema changes are backward compatible
- [ ] New config classes follow `*Options` pattern
