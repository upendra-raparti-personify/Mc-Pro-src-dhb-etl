---
name: github-pr-review
description: PR review checklist for MCPro ETL — code quality, testing, security, architecture compliance before merging to main
---

# Skill: GitHub PR Review

## Purpose

Structured pull request review for MCPro ETL — code quality, test coverage, security, and architectural compliance.

## When to Use

- Reviewing any PR targeting `main` or `release/*`
- Self-review before requesting teammate review
- Reviewing CI failures on a PR

---

## Pre-Review: CI Status

- [ ] `ci-build.yml` passes (build + all tests green)
- [ ] No unresolved merge conflicts

---

## Code Quality

- [ ] No `.Result` or `.Wait()` — all async/await
- [ ] `AsNoTracking()` on all EF Core read queries
- [ ] New services registered in `ServiceCollectionExtensions.cs`
- [ ] `IOptions<T>` used for config injection (not raw `IConfiguration`)

---

## Testing

- [ ] Unit tests for all new extractors and processors
- [ ] Tests use Moq — no real HTTP or DB calls in unit tests
- [ ] Tests cover: success, empty result, failure/error cases

---

## Security

- [ ] No secrets or credentials in any file
- [ ] New endpoints have `[ApiKeyAuthorize(Permission = "...")]`
- [ ] Dapper queries use parameterized SQL
- [ ] No sensitive data in log statements

---

## Architecture

- [ ] No layer violations
- [ ] No switch-on-entity-type in orchestrators
- [ ] New entity types assigned to correct phase in `BulkMigrationOptions`
- [ ] Kafka schema changes backward compatible

---

## Documentation

- [ ] README updated if setup steps changed
- [ ] CLAUDE.md updated if architecture changes
- [ ] Swagger annotations added for new endpoints

---

## Git Hygiene

- [ ] PR targets `main`
- [ ] No debug or temporary code committed
- [ ] No large binaries or generated files committed
