---
name: docker-review
description: Docker review checklist for MCPro ETL — Dockerfile, docker-compose, image security, and local dev setup
---

# Skill: Docker Review

## Purpose

Review `Dockerfile` and `docker-compose.yml` changes for security, correctness, and local dev compatibility.

## When to Use

- Modifying `src/Dockerfile` or `src/docker-compose.yml`
- Adding new services to local dev environment
- Reviewing CI/CD Docker build changes

---

## Dockerfile Review

Reference: `src/Dockerfile` (multi-stage build)

Multi-stage: Stage 1 uses `sdk:8.0` for build, Stage 2 uses `aspnet:8.0` for runtime.

Checklist:
- [ ] Runtime stage uses `aspnet` not `sdk` image (smaller, no build tooling)
- [ ] No secrets in `COPY`, `RUN`, or `ENV` directives
- [ ] SQL scripts copied to `/app/Database/` (required at startup for schema init)
- [ ] `.dockerignore` excludes `bin/`, `obj/`, `.vs/`, `*.env`
- [ ] Exposed port matches Kestrel config (8080)

---

## docker-compose.yml Review

Reference: `src/docker-compose.yml`

Key values to preserve:
- Kafka max message size: `KAFKA_MESSAGE_MAX_BYTES=20971520` (20 MB)
- Topic retention: 7 days
- MySQL external port: `3307` (not 3306 — avoids host conflicts)
- Kafka-UI: `8081` (not 8080 — conflicts with app port)

Checklist:
- [ ] No secrets hardcoded in environment variables
- [ ] Health checks defined for Kafka and MySQL services
- [ ] Volumes defined for data persistence (zookeeper, kafka, mysql)
- [ ] `mcpro-network` used for service communication
- [ ] Topic init creates both `MCPro-migration-batches` and `MCPro-migration-jobs`
- [ ] Message size config consistent with `appsettings.json`

---

## Image Security

- Pinned base image versions in Dockerfile — no `latest` tag
- Do not expose debug ports (5001) in production Dockerfile
- No `RUN apt-get` unless absolutely required

---

## Validation Checklist

- [ ] Multi-stage build used
- [ ] Runtime stage uses `aspnet` not `sdk`
- [ ] No credentials in Dockerfile or docker-compose
- [ ] SQL scripts in runtime image
- [ ] Topic names match `KafkaOptions`
- [ ] 20 MB Kafka message size preserved in compose
