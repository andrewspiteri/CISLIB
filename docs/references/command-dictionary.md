---
title: 'Command Dictionary'
type: reference
status: Draft
owner: Repository maintainers
cis:
  stable_id: 'cislib:reference:command-dictionary'
---

# Command Dictionary

<!-- cis:documentation-maintenance:v1 sha256=b3d18ffa53d3fca63e9b8693b9466a1684bff0a6da7c142e5f8c1a7eb877c0d3 -->

## Observed implementation

Repository `cislib`. Semantic basis `e73f8cee255ca5fad40f21018c624cef66011d1d8fcf236fa8100e3baed2197f`.

| ID | Name | Status | Evidence |
| --- | --- | --- | --- |
| CMD-SHELL | CMD-SHELL | Draft | implementations/csharp/applications/CIS.Management.Service/deployment/compose.local.yml |
| ConfigurationAssignmentCommand | ConfigurationAssignmentCommand | Draft | implementations/typescript/packages/management-client/src/configuration-models.ts |
| ConfigurationCandidatePreviewCommand | ConfigurationCandidatePreviewCommand | Draft | implementations/typescript/packages/management-client/src/configuration-models.ts |
| ConfigurationCatalogCommand | ConfigurationCatalogCommand | Draft | implementations/typescript/packages/management-client/src/configuration-models.ts |
| ConfigurationCreationCommand | ConfigurationCreationCommand | Draft | implementations/typescript/packages/management-client/src/configuration-models.ts |
| ConfigurationPreviewCommand | ConfigurationPreviewCommand | Draft | implementations/typescript/packages/management-client/src/configuration-models.ts |
| ConfigurationPublicationCommand | ConfigurationPublicationCommand | Draft | implementations/typescript/packages/management-client/src/configuration-models.ts |
| ConfigurationReleaseCommand | ConfigurationReleaseCommand | Draft | implementations/typescript/packages/management-client/src/configuration-models.ts |
| ConfigurationValidationCommand | ConfigurationValidationCommand | Draft | implementations/typescript/packages/management-client/src/configuration-models.ts |
| LocalDevelopmentCommand | LocalDevelopmentCommand | Draft | implementations/csharp/tools/CisSecurity.LocalDevelopment/LocalDevelopmentCommand.cs |
| ManagementConfigurationAssignmentCommand | ManagementConfigurationAssignmentCommand | Draft | implementations/csharp/src/CIS.Core/Management/Contracts/ManagementConfigurationModels.cs |
| ManagementConfigurationCandidatePreviewCommand | ManagementConfigurationCandidatePreviewCommand | Draft | implementations/csharp/src/CIS.Core/Management/Contracts/ManagementConfigurationCandidatePreview.cs |
| ManagementConfigurationCatalogCommand | ManagementConfigurationCatalogCommand | Draft | implementations/csharp/src/CIS.Core/Management/Contracts/ManagementConfigurationModels.cs |
| ManagementConfigurationCreationCommand | ManagementConfigurationCreationCommand | Draft | implementations/csharp/src/CIS.Core/Management/Contracts/ManagementConfigurationCreation.cs |
| ManagementConfigurationPreviewCommand | ManagementConfigurationPreviewCommand | Draft | implementations/csharp/src/CIS.Core/Management/Contracts/ManagementConfigurationModels.cs |
| ManagementConfigurationPublicationCommand | ManagementConfigurationPublicationCommand | Draft | implementations/csharp/src/CIS.Core/Management/Contracts/ManagementConfigurationModels.cs |
| ManagementConfigurationReleaseCommand | ManagementConfigurationReleaseCommand | Draft | implementations/csharp/src/CIS.Core/Management/Contracts/ManagementConfigurationModels.cs |
| ManagementConfigurationValidationCommand | ManagementConfigurationValidationCommand | Draft | implementations/csharp/src/CIS.Core/Management/Contracts/ManagementConfigurationModels.cs |
| ManagementMetadataCommand | ManagementMetadataCommand | Draft | implementations/csharp/src/CIS.Core/Management/Contracts/ManagementResults.cs |
| ManagementRequestRuleDeploymentCommand | ManagementRequestRuleDeploymentCommand | Draft | implementations/csharp/src/CIS.Core/Management/Contracts/IManagementRuleEngineClient.cs |
| ManagementRuleCounterResetCommand | ManagementRuleCounterResetCommand | Draft | implementations/csharp/src/CIS.Core/Management/Contracts/ManagementRuleCounterModels.cs |
| ManagementSaveRuleVersionCommand | ManagementSaveRuleVersionCommand | Draft | implementations/csharp/src/CIS.Core/Management/Contracts/IManagementRuleEngineClient.cs |
| ManagementSchedulerAttemptCommand | ManagementSchedulerAttemptCommand | Draft | implementations/csharp/src/CIS.Core/Management/Scheduler/ManagementSchedulerModels.cs |
| ManagementSchedulerCalendarPreviewCommand | ManagementSchedulerCalendarPreviewCommand | Draft | implementations/csharp/src/CIS.Core/Management/Scheduler/ManagementSchedulerModels.cs |
| ManagementSchedulerEventCommand | ManagementSchedulerEventCommand | Draft | implementations/csharp/src/CIS.Core/Management/Scheduler/ManagementSchedulerModels.cs |
| ManagementSchedulerManualRunCommand | ManagementSchedulerManualRunCommand | Draft | implementations/csharp/src/CIS.Core/Management/Scheduler/ManagementSchedulerModels.cs |
| ManagementSchedulerReconciliationCommand | ManagementSchedulerReconciliationCommand | Draft | implementations/csharp/src/CIS.Core/Management/Scheduler/ManagementSchedulerModels.cs |
| ManagementSchedulerStateCommand | ManagementSchedulerStateCommand | Draft | implementations/csharp/src/CIS.Core/Management/Scheduler/ManagementSchedulerModels.cs |
| ManagementSchedulerTaskCommand | ManagementSchedulerTaskCommand | Draft | implementations/csharp/src/CIS.Core/Management/Scheduler/ManagementSchedulerModels.cs |
| ManagementSchedulerTaskPreviewCommand | ManagementSchedulerTaskPreviewCommand | Draft | implementations/csharp/src/CIS.Core/Management/Scheduler/ManagementSchedulerModels.cs |
| ManagementSchedulerTriggerCommand | ManagementSchedulerTriggerCommand | Draft | implementations/csharp/src/CIS.Core/Management/Scheduler/ManagementSchedulerModels.cs |
| MessageRedriveCommand | MessageRedriveCommand | Draft | implementations/csharp/src/CIS.Core/Messaging/Contracts/MessageAdministration.cs |
| MetadataCommand | MetadataCommand | Draft | implementations/typescript/packages/management-client/src/models.ts |
| RequestRuleDeploymentCommand | RequestRuleDeploymentCommand | Draft | implementations/typescript/packages/management-client/src/rule-engine-client.ts |
| RuleCounterResetCommand | RuleCounterResetCommand | Draft | implementations/typescript/packages/management-client/src/rule-engine-client.ts |
| SaveRuleVersionCommand | SaveRuleVersionCommand | Draft | implementations/typescript/packages/management-client/src/rule-engine-client.ts |
| SchedulerAttemptCommand | SchedulerAttemptCommand | Draft | implementations/typescript/packages/management-client/src/scheduler-models.ts |
| SchedulerCalendarPreviewCommand | SchedulerCalendarPreviewCommand | Draft | implementations/typescript/packages/management-client/src/scheduler-models.ts |
| SchedulerEventCommand | SchedulerEventCommand | Draft | implementations/typescript/packages/management-client/src/scheduler-models.ts |
| SchedulerManualRunCommand | SchedulerManualRunCommand | Draft | implementations/typescript/packages/management-client/src/scheduler-models.ts |
| SchedulerReconciliationCommand | SchedulerReconciliationCommand | Draft | implementations/typescript/packages/management-client/src/scheduler-models.ts |
| SchedulerRunCancellationCommand | SchedulerRunCancellationCommand | Draft | implementations/typescript/packages/management-client/src/scheduler-models.ts |
| SchedulerStateCommand | SchedulerStateCommand | Draft | implementations/typescript/packages/management-client/src/scheduler-models.ts |
| SchedulerTaskCommand | SchedulerTaskCommand | Draft | implementations/typescript/packages/management-client/src/scheduler-models.ts |
| SchedulerTaskPreviewCommand | SchedulerTaskPreviewCommand | Draft | implementations/typescript/packages/management-client/src/scheduler-models.ts |
| SchedulerTaskStateCommand | SchedulerTaskStateCommand | Draft | implementations/typescript/packages/management-client/src/scheduler-models.ts |
| SchedulerTriggerCommand | SchedulerTriggerCommand | Draft | implementations/typescript/packages/management-client/src/scheduler-models.ts |
| SchedulerTriggerStateCommand | SchedulerTriggerStateCommand | Draft | implementations/typescript/packages/management-client/src/scheduler-models.ts |

<!-- cis:documentation-maintenance:end -->
