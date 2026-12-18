---
title: 'Command Dictionary'
type: reference
status: Draft
owner: Repository maintainers
cis:
  stable_id: 'cislib:reference:command-dictionary'
---

# Command Dictionary

<!-- cis:documentation-maintenance:v1 sha256=b4b47a07494cdafaa2fab4b9ab8e0738320cad05234dc28d73d9a11fa3ccf533 -->

## Observed implementation

Repository `cislib`. Semantic basis `da0baeebcb5788c0d367f31ad1217e7e272ee1198d7aaef24f7d9f47f849958b`.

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
| SchedulerRunCancellationCommand | SchedulerRunCancellationCommand | Draft | implementations/typescript/packages/management-client/src/scheduler-models.ts |
| SchedulerStateCommand | SchedulerStateCommand | Draft | implementations/typescript/packages/management-client/src/scheduler-models.ts |
| SchedulerTaskCommand | SchedulerTaskCommand | Draft | implementations/typescript/packages/management-client/src/scheduler-models.ts |
| SchedulerTaskPreviewCommand | SchedulerTaskPreviewCommand | Draft | implementations/typescript/packages/management-client/src/scheduler-models.ts |
| SchedulerTaskStateCommand | SchedulerTaskStateCommand | Draft | implementations/typescript/packages/management-client/src/scheduler-models.ts |
| SchedulerTriggerCommand | SchedulerTriggerCommand | Draft | implementations/typescript/packages/management-client/src/scheduler-models.ts |
| SchedulerTriggerStateCommand | SchedulerTriggerStateCommand | Draft | implementations/typescript/packages/management-client/src/scheduler-models.ts |

<!-- cis:documentation-maintenance:end -->
