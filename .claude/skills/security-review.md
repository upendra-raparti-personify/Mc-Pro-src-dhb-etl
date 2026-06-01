---
name: security-review
description: Security review checklist for MCPro ETL — API keys, OAuth2, secrets, DataHub integration, SQL injection
---

# Skill: Security Review

## Purpose

Review MCPro ETL code and configuration for security vulnerabilities — authentication, authorization, secrets management, and injection risks.

## When to Use

- Before merging changes touching authentication or API endpoints
- Reviewing configuration changes involving credentials
- Adding new HTTP endpoints or modifying authorization logic

---

## API Key Authentication

Reference: `src/API/ApiKeyAuthorizeAttribute.cs`

- API keys validated via `X-API-KEY` header on every protected endpoint
- Each key has scoped permissions (`initiate`, `status`, `retry`, `stop`)
- Keys defined in config must be overridden via environment variables in all deployed environments
- Red flag: hardcoded key values, missing `[ApiKeyAuthorize]` on new endpoints

---

## OAuth2 — DataHub

Reference: `src/EntityEnrichment/DataHub/Implementations/OAuth2TokenService.cs`

- Client credentials flow via FusionAuth
- Token must be cached — never fetch per request
- Secret injected via `DataHub__ClientSecret` environment variable
- Red flag: secret in source, token not cached, bearer token in logs

---

## Secrets Management

Rules via `.gitignore`: `secrets.json`, `*.env`, `.claude/settings.local.json` excluded.

All secrets (`ClientSecret`, API keys, connection string passwords) must be environment variables or secrets manager — never in `appsettings.json` for staging/production.

---

## SQL Injection

Dapper: verify `@param` parameterization — never string interpolation.

```csharp
// Safe
await connection.QueryAsync("SELECT * FROM t WHERE Id = @id", new { id });

// Unsafe — SQL injection risk
await connection.QueryAsync($"SELECT * FROM t WHERE Id = {id}");
```

EF Core LINQ is parameterized by default — flag any `FromSqlRaw()` with non-parameterized input.

---

## Data Exposure

- Tracking tables store external IDs only — no PII
- Logs must not contain client secrets, API keys, or raw entity data
- Health endpoints must not expose internal connection strings

---

## Validation Checklist

- [ ] No secrets in any source file or `appsettings.json`
- [ ] New endpoints have `[ApiKeyAuthorize(Permission = "...")]`
- [ ] OAuth2 token cached in `OAuth2TokenService`
- [ ] All Dapper queries use `@param` parameterized SQL
- [ ] No `FromSqlRaw()` with non-parameterized input
- [ ] No sensitive data in log statements
- [ ] Deployment env vars documented in README
