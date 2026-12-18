---
title: 'Event Dictionary'
type: reference
status: Draft
owner: Repository maintainers
cis:
  stable_id: 'cislib:reference:event-dictionary'
---

# Event Dictionary

<!-- cis:documentation-maintenance:v1 sha256=445bc4824fc4b7306f22426a7cf64a9b8c5a889a8f529aa4b2d6326e3869a09d -->

## Observed implementation

Repository `cislib`. Semantic basis `90b2bf5996d03e7a22e2198f644c4aa9557900900b2cdf8147b54d51a068aa33`.

| Event ID | Event name | Event type | Producer | Consumers | Triggering command | Payload summary | Ordering / idempotency | Sensitivity | Status | Evidence |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| EVT-EVENTS-ENCODED-EVENT | EncodedEvent | unknown | unknown | unknown | unknown | unknown | unknown | unknown | Draft | implementations/csharp/src/CIS.Core/Logging/Events/EncodedEvent.cs |
| EVT-RUNTIME-INCOMING-EVENT | IncomingEvent | unknown | unknown | unknown | unknown | unknown | unknown | unknown | Draft | implementations/csharp/src/CIS.Core/Logging/Runtime/IncomingRingBuffer.cs |
| EVT-LOGGING-LOG-PROCESSING-EVENT | LogProcessingEvent | unknown | unknown | unknown | unknown | unknown | unknown | unknown | Draft | implementations/csharp/src/CIS.Core/Logging/LogProcessingEvent.cs |
| EVT-SCHEDULER-MANAGEMENT-SCHEDULER-EVENT | ManagementSchedulerEvent | unknown | unknown | unknown | unknown | unknown | unknown | unknown | Draft | implementations/csharp/src/CIS.Core/Management/Scheduler/ManagementSchedulerModels.cs |
| EVT-RENDERING-RENDERED-HUMAN-EVENT | RenderedHumanEvent | unknown | unknown | unknown | unknown | unknown | unknown | unknown | Draft | implementations/csharp/src/CIS.Core/Logging/Rendering/RenderedHumanEvent.cs |
| EVT-SRC-SCHEDULER-EVENT | SchedulerEvent | unknown | unknown | unknown | unknown | unknown | unknown | unknown | Draft | implementations/typescript/packages/management-client/src/scheduler-models.ts |

<!-- cis:documentation-maintenance:end -->
