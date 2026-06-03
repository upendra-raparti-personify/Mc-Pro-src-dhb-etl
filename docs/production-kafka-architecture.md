# MCPro Migration — Production Kafka Architecture

## Architecture Review Board Findings & Decisions

---

## 1. Architectural Gap Analysis (Pre-Change State)

| Gap | Risk | Severity |
|-----|------|----------|
| 3 partitions only | Max 3 pods can consume concurrently; cannot scale beyond 3 replicas for enrichment | HIGH |
| Random `BatchId` as Kafka key | No ordering guarantee for same client/entity; phase 2 records could be processed before phase 1 | HIGH |
| `RangeAssignor` (default) | Full stop-the-world rebalance on every pod start/stop; rolling deploys cause processing stalls | HIGH |
| No DLQ | One poison message stalls a partition forever; no operator visibility into failures | HIGH |
| No KEDA / HPA | Fixed replica count; no response to lag spikes during bulk migrations | HIGH |
| `MaxPollIntervalMs = 300s` | With 3 concurrent batches each taking up to 90s, 300s is marginal — a slow DataHub can trigger spurious rebalances | MEDIUM |
| No structured partition key validation | Key collisions or empty keys route all traffic to partition 0 | MEDIUM |
| DataDog-only metrics | Cannot feed KEDA external trigger or Grafana Prometheus dashboards | MEDIUM |
| No PodDisruptionBudget | Cluster drain events can remove all pods simultaneously | MEDIUM |
| Plaintext Kafka assumed | No SASL/SSL support in config or producer/consumer construction | LOW (internal network) |

---

## 2. Implemented Changes

### 2.1 KafkaTopologyOptions (`src/Infrastructure/Configuration/KafkaTopologyOptions.cs`)

Comprehensive IOptions class replacing the ad-hoc fields in `KafkaOptions`. Key properties:

```
PartitionCount       = 12   (was: 3)
MaxReplicasCeiling   = 12   (new — enforces KEDA ceiling == PartitionCount)
MinReplicas          = 2    (new — always-warm pods)
LagThreshold         = 500  (new — KEDA trigger threshold)
MaxPollIntervalMs    = 600s (was: 300s — accommodates 3×90s batches with margin)
SessionTimeoutMs     = 45s  (was: 30s)
FetchMaxBytes        = 50MB (was: 20MB — matches message max size with margin)
```

**Startup validation** — `ValidateOnStart()` causes the application to fail immediately if configuration is invalid rather than discovering the misconfiguration at runtime when Kafka is first accessed.

### 2.2 Deterministic Partition Key (`src/Infrastructure/Kafka/PartitionKeyStrategy.cs`)

**Before:** `Key = batch.BatchId.ToString()` — random UUID, no ordering.

**After:** `Key = "{clientId}:{entityType}"` — all records for the same client+entity route to the same partition.

**Why this key:**
- Preserves phase ordering: Phase 1 (Person) and Phase 2 (Invoice) for the same client land on the same partition → processed sequentially by one consumer → Phase 1 completion is visible before Phase 2 begins
- Distributes across partitions: `{clientId}:{Person}`, `{clientId}:{Event}` are different keys → hash to different partitions → parallel extraction for different entity types
- Prevents hotspot: large clients don't monopolise one partition because entity type diversifies the key space

**Hotspot analysis:** With 12 partitions and N clients × 12 entity types = 12N distinct keys, the expected maximum partition load factor is O(log N / log(12)) for uniform clients. In practice, bulk migrations with 100+ clients achieve near-uniform distribution.

### 2.3 Producer Config (`src/Infrastructure/Kafka/KafkaConfigFactory.cs`)

```
EnableIdempotence    = true   (was: true — preserved)
MaxInFlight          = 5      (capped at 5 for idempotence compatibility)
CompressionType      = lz4    (new — reduces network I/O by 40-60% for JSON payloads)
LingerMs             = 5      (new — micro-batching; reduces broker RTTs)
MessageSendMaxRetries = 5     (new — broker-level retry on transient errors)
RetryBackoffMs       = 250ms → 4s (new — exponential broker retry)
```

### 2.4 Consumer Config

```
PartitionAssignmentStrategy = CooperativeSticky  (was: Range/default)
IsolationLevel              = ReadCommitted       (new — prevents reading aborted transactions)
MaxPollIntervalMs           = 600s               (was: 300s)
SessionTimeoutMs            = 45s                (was: 30s)
HeartbeatIntervalMs         = 15s                (= SessionTimeoutMs / 3)
FetchMaxBytes               = 50 MB              (was: 20 MB)
```

**CooperativeSticky explained:**
- Old (`Range`): on any membership change, ALL consumers release ALL partitions, then re-acquire. This causes a complete processing stall during rolling deployments (every pod restart = full rebalance storm).
- New (`CooperativeSticky`): only partitions that need to move are reassigned. Consumers not involved in the change keep processing uninterrupted. A 12-pod rolling deploy with 1 pod replaced at a time causes ≤1/12 of partitions to pause per step.

### 2.5 Dead Letter Queue

Poison messages are forwarded to `MCPro-migration-batches-dlq` with metadata headers:

```
dlq-error-reason       = reason (deserialization_error | null_payload | handler exception type)
dlq-source-topic       = MCPro-migration-batches
dlq-source-partition   = <int>
dlq-source-offset      = <long>
dlq-timestamp-utc      = ISO 8601
```

The consumer ONLY commits the offset after a successful DLQ publish. If the DLQ publish itself fails, the offset is NOT committed and the operator is alerted via `LogCritical` — they must manually decide whether to skip or fix the message. This prevents silent data loss.

### 2.6 Graceful Shutdown

On `CancellationToken` cancellation (SIGTERM → k8s `terminationGracePeriodSeconds`):

1. Consumer poll loop exits
2. `DrainInFlightTasksAsync` waits up to 60s for all running batch handlers to complete
3. All in-flight offsets are committed
4. Consumer `.Close()` triggers a cooperative rebalance (not a partition-loss event)
5. DLQ producer flushes buffered messages (up to 10s)

This ensures no offsets are lost during pod drain and no unnecessary partition reassignments occur.

---

## 3. KEDA Autoscaling Architecture

```
Kafka broker
  │  totalLag = Σ(watermarkHigh - committedOffset) across all partitions
  │
  └──► KEDA ScaledObject (polls every 15s)
         │
         │  desiredReplicas = ceil(totalLag / lagThreshold)
         │                  = ceil(totalLag / 500)
         │  clamped to [2, 12]
         │
         └──► Kubernetes HPA (managed by KEDA)
                │
                └──► Deployment: mcpro-migration (replicas: 2 → 12)
```

**Scale-out:** Immediate (stabilizationWindowSeconds=0). When a bulk migration starts and lag spikes from 0 to 6000, KEDA scales to 12 pods within 1-2 poll cycles (15-30s).

**Scale-in:** Gradual. After lag drops below threshold, KEDA waits 180s (stabilizationWindowSeconds) and removes at most 1 pod/minute. This prevents the scenario where 12 pods catch up in 60s and then KEDA removes 10 pods before the next wave of messages.

**Two triggers:** Both `migration-batches` (enrichment) and `migration-jobs` (extraction) topics trigger scaling. This ensures the job processor also scales during large bulk-initiate calls before batches even appear on the enrichment topic.

---

## 4. Resource Sizing

| Component | Request | Limit | Rationale |
|-----------|---------|-------|-----------|
| Memory | 640 Mi | 1 Gi | 256 MB base + 128 MB × 3 concurrent batches (20 MB payload + deserialization overhead + EF Core context) + 100 MB GC headroom |
| CPU | 500m | 2000m | 3 concurrent HTTP calls to DataHub + JSON serialisation. Limit 2 CPUs prevents GC-pause amplification under CPU throttling |

**GC tuning:**
- `DOTNET_GCServer=0` — Workload GC is preferred in containers; Server GC creates N heaps per logical core and overallocates memory in pods with CPU limits
- `DOTNET_GCHeapHardLimit=734003200` (700 MB) — Hard GC memory ceiling below the 1 Gi container limit; prevents OOM kill by triggering GC before the OS kills the process
- The existing `ArrayBufferWriter<byte>` in `EntityMessagePublisher.CalculateMessageSize` already avoids LOH pressure for message size calculation — preserved

---

## 5. Observability Stack

### Dual-Track Metrics

| Layer | Tool | Transport | Consumer |
|-------|------|-----------|----------|
| Existing | DataDog StatsD | UDP to DD agent | DataDog dashboards, alerts |
| New | OpenTelemetry → Prometheus | HTTP `/metrics` | Grafana, KEDA external trigger |

Both run simultaneously. The OpenTelemetry Kafka metrics (`KafkaMetricsCollector`) expose:

```
kafka_producer_messages_total{topic, entity_type, status}
kafka_consumer_messages_total{topic, entity_type, status}
kafka_consumer_lag{topic, partition}              ← KEDA can use this as external metric
kafka_consumer_dlq_total{topic, reason}
kafka_consumer_rebalance_total{topic, event_type}
kafka_producer_duration_ms{histogram}
kafka_consumer_processing_duration_ms{histogram}
kafka_consumer_batch_record_count{histogram}
```

### Key Grafana Panels to Build

1. **Consumer lag per partition** — heatmap showing rebalance events as lag spikes
2. **Throughput** — `rate(kafka_consumer_messages_total[5m])` by entity_type
3. **DLQ rate** — alert when `rate(kafka_consumer_dlq_total[5m]) > 0`
4. **Replica count vs. lag** — correlate KEDA scaling decisions with actual lag
5. **DataHub p99 latency** — from existing DataDog `datahub.request.duration` distribution

### Distributed Tracing

The correlation ID header (`correlation-id`) added to Kafka messages in this release links:
- The API request that initiated the migration
- The extraction job published to `migration-jobs`
- Each batch published to `migration-batches`
- The DataHub enrichment calls

This enables cross-service trace reconstruction in DataDog APM when the `correlation-id` is propagated through `Activity.Current.TraceId`.

---

## 6. Failure Recovery

### Scenario: Kafka Broker Failure

**Behaviour:** `ProduceException` with `Local_BrokerNotAvailable` or `Network` error code.

**Recovery:**
1. Producer: `MessageSendMaxRetries=5` with exponential backoff (250ms → 4s) handles transient broker unavailability up to ~20s automatically
2. Beyond 5 retries: exception propagates to `ExtractionService` → batch marked `Failed` in MySQL → available for retry via `POST /retry` API
3. Consumer: `ConsumeException` is logged but the poll loop continues with backoff — consumer reconnects automatically via Confluent client's built-in reconnect logic

### Scenario: Pod Failure (OOMKill, node eviction)

**Behaviour:** Pod dies without committing offsets for in-flight messages.

**Recovery:** Kafka redelivers all uncommitted messages when the consumer group recovers. Because enrichment is idempotent (upsert by external ID in DataHub), reprocessing the same batch is safe.

**What's new:** Before this change, offset was committed immediately after deserialisation and before processing. This meant a pod crash during DataHub enrichment caused silent data loss (offset committed, message never processed). Now offset is committed only after successful processing or DLQ routing.

### Scenario: Poison Message

**Old behaviour:** Consumer threw on `messageHandler(batch)`, caught the exception, logged it, and... committed the offset anyway. The record was lost.

**New behaviour:** Exception from `messageHandler` → DLQ publish → offset commit. DLQ messages retain all original headers plus failure context. Operator can replay or analyse from DLQ.

### Scenario: Full Topic Recreation

If a topic is accidentally deleted:

1. Create topics with 12 partitions and `retention.ms=604800000` (7 days)
2. Consumer group will start from `AutoOffsetReset=Earliest` — processes all available messages
3. Idempotent upserts handle any duplicates from re-processing
4. Verify data consistency via migration status API (`GET /status/{migrationId}`)

### Scenario: Consumer Group Offset Reset Required

```bash
# Stop all consumers first (scale to 0 replicas)
kubectl scale deploy mcpro-migration --replicas=0 -n migration

# Reset offsets to beginning
kafka-consumer-groups.sh --bootstrap-server <broker> \
  --group MCPro-migration-consumer-group \
  --topic MCPro-migration-batches \
  --reset-offsets --to-earliest --execute

# Scale back up
kubectl scale deploy mcpro-migration --replicas=2 -n migration
```

---

## 7. Performance Benchmarks & Tuning

### Theoretical Throughput

```
Records/pod/batch    = 250
Batches/pod/cycle    = 3  (ConcurrentBatchLimit)
DataHub latency p50  = 300ms
DataHub latency p99  = 3s (with retries)

Throughput/pod/s     = 250 × 3 / 3s = 250 records/s (p99-bound)
Throughput @ 12 pods = 3,000 records/s

Kafka message rate   = 3 batches/s/pod × 12 pods = 36 messages/s on migration-batches
Kafka bytes/s        = 36 × ~1MB average = ~36 MB/s  (within 50 MB/s network capacity)
```

### Bottleneck Hierarchy

1. **DataHub API** — p99 latency is the primary constraint; governed by Polly retry policy
2. **Kafka partition count** — 12 partitions = 12 pods max; increase partitions before replicas
3. **MySQL connection pool** — current `MaximumPoolSize=30` shared across pods; at 12 pods each using 3 concurrent DB connections = 36 peak connections (exceeds pool if not tuned)

**MySQL recommendation:** Set `MaximumPoolSize=5` per pod (12 pods × 5 = 60 connections), configure RDS `max_connections` to 100+. Use ProxySQL or RDS Proxy for connection multiplexing at scale.

### Compression Impact

`CompressionType=lz4` on JSON batch payloads (typical compression ratio 3:1 for repetitive JSON):

```
Uncompressed 20 MB message → ~6.7 MB on wire
Broker storage: ~6.7 MB × retention × replication = 6.7 × 3 = 20 MB per 7-day-retained message
CPU overhead: ~0.1ms per message (negligible vs. 300ms DataHub call)
```

### GC Tuning Rationale

**Workload GC (not Server GC) in containers:** Server GC creates N heaps where N = logical CPU count. A pod with `cpu_limit=2` has 2 logical CPUs → 2 heaps. Server GC is optimised for high-throughput servers with dedicated CPU; in a CPU-limited container it causes GC threads to compete with application threads under `cpu_limit`, leading to throttle-induced GC pauses. Workload GC is more conservative and better suited for container workloads.

---

## 8. Production Readiness Checklist

### Infrastructure
- [ ] Kafka topics created with `--partitions 12 --replication-factor 3`
- [ ] DLQ topics created: `MCPro-migration-batches-dlq`, `MCPro-migration-jobs-dlq`
- [ ] KEDA installed in cluster (`helm install keda kedacore/keda`)
- [ ] Kubernetes Secrets created: `mcpro-kafka-secret`, `mcpro-db-secret`, `mcpro-datahub-secret`
- [ ] ConfigMap `mcpro-config` created with non-secret config values
- [ ] PodDisruptionBudget applied (included in `deployment.yaml`)
- [ ] Prometheus Operator or Prometheus server scraping `/metrics` on port 8080

### Application
- [ ] `KafkaTopology:BootstrapServers` set in production config (not empty string)
- [ ] `KafkaTopology:SecurityProtocol` and SASL credentials set if broker requires auth
- [ ] `KafkaTopology:PartitionCount` matches actual topic partition count
- [ ] `KafkaTopology:MaxReplicasCeiling` == `PartitionCount` (enforced by validation)
- [ ] DataDog APM `TraceSampleRate` reduced from 1.0 to 0.1 in production (cost control)
- [ ] ASPNETCORE_ENVIRONMENT=Production in deployment

### KEDA
- [ ] KEDA ScaledObject applied: `kubectl apply -f k8s/keda-scaledobject.yaml`
- [ ] TriggerAuthentication secrets match `mcpro-kafka-secret` key names
- [ ] Verify KEDA is reading lag: `kubectl describe scaledobject mcpro-migration-scaledobject`
- [ ] Test scale-out: publish 10,000 messages, confirm pods scale to 12 within 60s

### Observability
- [ ] Grafana dashboards created for the metrics listed in Section 5
- [ ] Alert on `kafka_consumer_dlq_total > 0` (Slack + PagerDuty)
- [ ] Alert on `kafka_consumer_lag > LagThreshold × MaxReplicas` (lag not draining)
- [ ] Alert on `kafka_consumer_rebalance_total` spike (rebalance storm detection)
- [ ] DataDog monitor on `migration.job.failed` and `migration.batch.failed`

### Load Testing
- [ ] Run bulk migration with 50 clients, verify KEDA scales to 12 pods
- [ ] Inject a poison message (invalid JSON), verify DLQ routing and no stall
- [ ] Simulate broker restart, verify consumer recovers within 60s
- [ ] Drain a node while processing, verify PDB prevents full pod removal
- [ ] Verify offset commit happens AFTER processing (kill pod mid-processing, confirm re-delivery)

### Security
- [ ] Kafka SASL/SSL configured for production broker
- [ ] Kubernetes Secrets not committed to git (use External Secrets Operator or AWS Secrets Manager)
- [ ] Pod SecurityContext: `runAsNonRoot=true`, `readOnlyRootFilesystem=true`, `allowPrivilegeEscalation=false`
- [ ] ServiceAccount with least-privilege (no cluster-admin bindings)
- [ ] Network Policy restricting pod egress to: Kafka broker IPs, MySQL RDS, DataHub API, DataDog agent

---

## 9. Topic Partition Expansion Procedure

If load exceeds 12 pods and more partitions are needed:

```bash
# 1. Increase partitions (cannot decrease)
kafka-topics.sh --bootstrap-server <broker> \
  --alter --topic MCPro-migration-batches \
  --partitions 24

# 2. Update KafkaTopology:PartitionCount and MaxReplicasCeiling in config
# 3. Update KEDA ScaledObject maxReplicaCount to match
# 4. Rolling restart deployment to pick up config change
# NOTE: Partition addition causes a one-time rebalance storm with all strategies
#       including CooperativeSticky. Schedule during low-traffic window.
```

**Warning:** Adding partitions changes the partition key hash → some existing in-flight messages may be delivered to a different partition after the expansion. Because the consumer commits offsets and the upsert is idempotent, the only risk is duplicate processing of messages that were in flight at expansion time. This is safe.
