---
title: 'Event Dictionary'
type: reference
status: Draft
owner: Repository maintainers
cis:
  stable_id: 'cislib:reference:event-dictionary'
---

# Event Dictionary

<!-- cis:documentation-maintenance:v1 sha256=74e8628c727e7822e65eba0c6f8a0e3c06333564a6b0f235a61777ce935e078c -->

## Observed implementation

Repository `cislib`. Semantic basis `8c23e5ad9f38652e2adfac85efba76cf6fc8dca8e0b0ec3f9f3783f720f5346a`.

| Event ID | Event name | Event type | Producer | Consumers | Triggering command | Payload summary | Ordering / idempotency | Sensitivity | Status | Evidence |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| EVT-EVENTS-ENCODED-EVENT | EncodedEvent | unknown | unknown | unknown | unknown | unknown | unknown | unknown | Draft | implementations/csharp/src/CIS.Core/Logging/Events/EncodedEvent.cs |
| EVT-RUNTIME-INCOMING-EVENT | IncomingEvent | unknown | unknown | unknown | unknown | unknown | unknown | unknown | Draft | implementations/csharp/src/CIS.Core/Logging/Runtime/IncomingRingBuffer.cs |
| EVT-LOGGING-LOG-PROCESSING-EVENT | LogProcessingEvent | unknown | unknown | unknown | unknown | unknown | unknown | unknown | Draft | implementations/csharp/src/CIS.Core/Logging/LogProcessingEvent.cs |
| EVT-SCHEDULER-MANAGEMENT-SCHEDULER-EVENT | ManagementSchedulerEvent | unknown | unknown | unknown | unknown | unknown | unknown | unknown | Draft | implementations/csharp/src/CIS.Core/Management/Scheduler/ManagementSchedulerModels.cs |
| EVT-RENDERING-RENDERED-HUMAN-EVENT | RenderedHumanEvent | unknown | unknown | unknown | unknown | unknown | unknown | unknown | Draft | implementations/csharp/src/CIS.Core/Logging/Rendering/RenderedHumanEvent.cs |
| EVT-SRC-SCHEDULER-EVENT | SchedulerEvent | unknown | unknown | unknown | unknown | unknown | unknown | unknown | Draft | implementations/typescript/packages/management-client/src/scheduler-models.ts |
| EVT-PERSISTENCE-SCHEDULER-RETAINED-EVENT | SchedulerRetainedEvent | unknown | unknown | unknown | unknown | unknown | unknown | unknown | Draft | implementations/csharp/applications/CIS.Management.Service/Persistence/PostgreSqlManagementStore.Scheduler.Admission.cs |

<!-- cis:documentation-maintenance:end -->
