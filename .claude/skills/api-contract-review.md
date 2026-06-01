---
name: api-contract-review
description: API contract review for MCPro ETL — REST endpoints, Swagger annotations, request/response models, versioning, auth
---

# Skill: API Contract Review

## Purpose

Review REST API changes for correctness, versioning, Swagger documentation, and authentication compliance.

## When to Use

- Adding new REST endpoints to `MigrationsController` or `ClientMigrationController`
- Modifying request/response DTOs
- Reviewing Swagger/OpenAPI output

---

## URL and Versioning

- All endpoints under `/api/v1/migrations/`
- Health endpoints at `/api/health` — no version (intentional for liveness probes)
- No breaking changes to existing URL paths — add new paths, never rename/remove existing

---

## Authentication

Every non-health endpoint must have `[ApiKeyAuthorize]`:

```csharp
[ApiKeyAuthorize(Permission = "initiate")]
[HttpPost("initiate")]
public async Task<IActionResult> InitiateMigration([FromBody] InitiateMigrationRequest request)
```

Valid permissions: `initiate`, `status`, `retry`, `stop`

---

## Request/Response DTOs

- Request properties must have data annotations (`[Required]`, `[Range]`)
- Response models must not expose internal IDs or stack traces
- Date fields: ISO 8601 (`"yyyy-MM-ddTHH:mm:ssZ"`)
- Nullable properties explicitly typed (`string?`, `int?`)

---

## Swagger/OpenAPI

Required on all action methods:

```csharp
[ProducesResponseType(typeof(MigrationResponse), StatusCodes.Status200OK)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
```

Bulk initiation returns `202 Accepted` (async operation) — not `200 OK`.

---

## Error Responses

- `400` — validation errors
- `401` — missing/invalid API key
- `404` — migrationId or bulkRunId not found
- `500` — use `ProblemDetails` — never raw exceptions

---

## Validation Checklist

- [ ] New endpoints under `/api/v1/migrations/`
- [ ] `[ApiKeyAuthorize]` on all non-health endpoints
- [ ] Request models have data annotations
- [ ] `[ProducesResponseType]` for all status codes
- [ ] Async fire-and-forget returns `202 Accepted`
- [ ] Response DTOs do not expose internals
- [ ] Swagger UI updated (verify at `/swagger`)
