---
title: 'Projection Dictionary'
type: reference
status: Draft
owner: Repository maintainers
cis:
  stable_id: 'cislib:reference:projection-dictionary'
---

# Projection Dictionary

<!-- cis:documentation-maintenance:v1 sha256=b822f6dfb50c22f5725642f0c2f0ae2fb066fb120c6b291d3041bda22a654bb4 -->

## Observed implementation

Repository `cislib`. Semantic basis `89c36b63624d29d09e169d2e58c858ae4f38aa5174794209b006894fec162ca4`.

| ID | Name | Status | Evidence |
| --- | --- | --- | --- |
| EventByteProjection | EventByteProjection | Draft | implementations/csharp/src/CIS.Core/Logging/Events/EventByteProjection.cs |
| EventProjection | EventProjection | Draft | implementations/csharp/src/CIS.Core/Logging/Events/EventProjection.cs |
| ExceptionProjection | ExceptionProjection | Draft | implementations/csharp/src/CIS.Core/Logging/Exceptions/ExceptionProjection.cs |
| LogValueProjection | LogValueProjection | Draft | implementations/csharp/src/CIS.Core/Logging/Values/LogValueProjection.cs |
| PendingRuleCounterProjection | PendingRuleCounterProjection | Draft | implementations/csharp/applications/CIS.Management.Service/Persistence/PostgreSqlManagementStore.RuleEngine.CounterProjection.cs |
| SecurityProjection | SecurityProjection | Draft | implementations/csharp/src/CIS.Core/Security/Hosting/SecurityApplicationBuilderExtensions.cs |

<!-- cis:documentation-maintenance:end -->
