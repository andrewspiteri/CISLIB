---
title: 'Erd'
type: reference
status: Draft
owner: Repository maintainers
cis:
  stable_id: 'cislib:reference:erd'
---

# Erd

<!-- cis:documentation-maintenance:v1 sha256=c7a8fc3b07f277b6249fd8afbb5bf0b19e44ce47348118a26b269c16444d7495 -->

## Observed implementation

Repository `cislib`. Semantic basis `18cc22027c38364477ebc5846cfff75af317bd8f9e1b217ad9c63cbe815d6418`.

| Entity | Relationship | Target | Cardinality | Owner | Status | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| postgresql/cislib/coordination/cis_coordination/authority_metadata | physical table | — | — | coordination | Draft | contracts/postgresql/coordination.schema-export.json |
| postgresql/cislib/coordination/cis_coordination/ownership_grant | physical table | — | — | coordination | Draft | contracts/postgresql/coordination.schema-export.json |
| postgresql/cislib/management/cis_management/configuration_adoption | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/configuration_adoption | foreign-key configuration_adoption_registration_id_fkey | postgresql/cislib/management/cis_management/configuration_session | 1..1 to 0..1 | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/configuration_assignment | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/configuration_assignment | foreign-key configuration_assignment_binding_id_fkey | postgresql/cislib/management/cis_management/configuration_binding | 1..1 to 0..1 | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/configuration_assignment | foreign-key configuration_assignment_default_release_id_fkey | postgresql/cislib/management/cis_management/configuration_release | 0..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/configuration_binding | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/configuration_binding | foreign-key configuration_binding_application_id_fkey | postgresql/cislib/management/cis_management/management_application | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/configuration_binding | foreign-key configuration_binding_definition_id_fkey | postgresql/cislib/management/cis_management/configuration_definition | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/configuration_catalog | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/configuration_cohort | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/configuration_cohort | foreign-key configuration_cohort_application_id_fkey | postgresql/cislib/management/cis_management/management_application | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/configuration_definition | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/configuration_override | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/configuration_override | foreign-key configuration_override_binding_id_fkey | postgresql/cislib/management/cis_management/configuration_assignment | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/configuration_override | foreign-key configuration_override_release_id_fkey | postgresql/cislib/management/cis_management/configuration_release | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/configuration_publication | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/configuration_publication | foreign-key configuration_publication_source_id_fkey | postgresql/cislib/management/cis_management/configuration_source | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/configuration_release | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/configuration_release | foreign-key configuration_release_application_publication_id_fkey | postgresql/cislib/management/cis_management/configuration_publication | 0..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/configuration_release | foreign-key configuration_release_binding_id_fkey | postgresql/cislib/management/cis_management/configuration_binding | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/configuration_release | foreign-key configuration_release_common_publication_id_fkey | postgresql/cislib/management/cis_management/configuration_publication | 0..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/configuration_session | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/configuration_session | foreign-key configuration_session_application_id_fkey | postgresql/cislib/management/cis_management/management_application | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/configuration_session | foreign-key configuration_session_registration_id_fkey | postgresql/cislib/management/cis_management/management_registration | 1..1 to 0..1 | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/configuration_source | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/configuration_source | foreign-key configuration_source_application_id_fkey | postgresql/cislib/management/cis_management/management_application | 0..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/configuration_source | foreign-key configuration_source_binding_id_fkey | postgresql/cislib/management/cis_management/configuration_binding | 0..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/configuration_source | foreign-key configuration_source_definition_id_fkey | postgresql/cislib/management/cis_management/configuration_definition | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/management_application | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/management_authority | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/management_capacity | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/management_registration | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/management_registration | foreign-key management_registration_application_id_fkey | postgresql/cislib/management/cis_management/management_application | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/management_schema_version | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/rule_engine_counter | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/rule_engine_counter | foreign-key rule_engine_counter_ruleset_key_rule_id_fkey | postgresql/cislib/management/cis_management/rule_engine_identity | 1..1 to 0..1 | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/rule_engine_counter_execution | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/rule_engine_counter_execution | foreign-key rule_engine_counter_execution_ruleset_key_execution_id_fkey | postgresql/cislib/management/cis_management/rule_engine_execution | 1..1 to 0..1 | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/rule_engine_counter_reset | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/rule_engine_counter_reset | foreign-key rule_engine_counter_reset_ruleset_key_fkey | postgresql/cislib/management/cis_management/rule_engine_ruleset | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/rule_engine_counter_scope | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/rule_engine_counter_scope | foreign-key rule_engine_counter_scope_ruleset_key_fkey | postgresql/cislib/management/cis_management/rule_engine_ruleset | 1..1 to 0..1 | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/rule_engine_deployed_version | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/rule_engine_deployed_version | foreign-key rule_engine_deployed_version_ruleset_key_version_id_fkey | postgresql/cislib/management/cis_management/rule_engine_version | 1..1 to 0..1 | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/rule_engine_deployment_release | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/rule_engine_deployment_release | foreign-key rule_engine_deployment_release_release_id_fkey | postgresql/cislib/management/cis_management/configuration_release | 1..1 to 0..1 | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/rule_engine_deployment_release | foreign-key rule_engine_deployment_release_ruleset_key_version_id_fkey | postgresql/cislib/management/cis_management/rule_engine_deployed_version | 1..1 to 0..1 | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/rule_engine_execution | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/rule_engine_execution | foreign-key rule_engine_execution_ruleset_key_version_id_fkey | postgresql/cislib/management/cis_management/rule_engine_deployed_version | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/rule_engine_execution_event | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/rule_engine_execution_event | foreign-key rule_engine_execution_event_ruleset_key_execution_id_fkey | postgresql/cislib/management/cis_management/rule_engine_execution | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/rule_engine_execution_rejection | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/rule_engine_identity | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/rule_engine_identity | foreign-key rule_engine_identity_ruleset_key_fkey | postgresql/cislib/management/cis_management/rule_engine_ruleset | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/rule_engine_release_history | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/rule_engine_release_history | foreign-key rule_engine_release_history_ruleset_key_version_id_fkey | postgresql/cislib/management/cis_management/rule_engine_deployed_version | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/rule_engine_ruleset | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/rule_engine_ruleset | foreign-key rule_engine_ruleset_application_id_fkey | postgresql/cislib/management/cis_management/management_application | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/rule_engine_ruleset | foreign-key rule_engine_ruleset_configuration_binding_id_fkey | postgresql/cislib/management/cis_management/configuration_binding | 0..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/rule_engine_schema | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/rule_engine_schema | foreign-key rule_engine_schema_ruleset_key_fkey | postgresql/cislib/management/cis_management/rule_engine_ruleset | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/rule_engine_version | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/rule_engine_version | foreign-key rule_engine_version_ruleset_key_fkey | postgresql/cislib/management/cis_management/rule_engine_ruleset | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/rule_engine_version | foreign-key rule_engine_version_ruleset_key_schema_revision_fkey | postgresql/cislib/management/cis_management/rule_engine_schema | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_attempt | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_attempt | foreign-key scheduler_attempt_run_id_fkey | postgresql/cislib/management/cis_management/scheduler_run | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_calendar | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_calendar | foreign-key scheduler_calendar_application_id_trigger_id_active_revisi_fkey | postgresql/cislib/management/cis_management/scheduler_trigger_revision | 1..1 to 0..1 | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_calendar | foreign-key scheduler_calendar_designated_application_id_designated_ta_fkey | postgresql/cislib/management/cis_management/scheduler_task | 0..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_calendar | foreign-key scheduler_calendar_predecessor_run_id_fkey | postgresql/cislib/management/cis_management/scheduler_run | 0..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_catalog | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_daily_aggregate | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_definition | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_event | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_event | foreign-key scheduler_event_application_id_trigger_id_trigger_revision_fkey | postgresql/cislib/management/cis_management/scheduler_trigger_revision | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_manual_event | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_manual_event | foreign-key scheduler_manual_event_application_id_task_id_fkey | postgresql/cislib/management/cis_management/scheduler_task | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_manual_event | foreign-key scheduler_manual_event_trigger_application_id_trigger_id_e_fkey | postgresql/cislib/management/cis_management/scheduler_event | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_registration_reference | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_registration_reference | foreign-key scheduler_registration_reference_registration_id_fkey | postgresql/cislib/management/cis_management/management_registration | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_run | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_run | foreign-key scheduler_run_application_id_task_id_task_revision_fkey | postgresql/cislib/management/cis_management/scheduler_task_revision | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_run | foreign-key scheduler_run_trigger_application_id_trigger_id_event_id_e_fkey | postgresql/cislib/management/cis_management/scheduler_event | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_run_capsule | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_run_capsule | foreign-key scheduler_run_capsule_application_id_task_id_task_revision_fkey | postgresql/cislib/management/cis_management/scheduler_task_revision | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_settings_reference | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_settings_reference | foreign-key scheduler_settings_reference_binding_id_fkey | postgresql/cislib/management/cis_management/configuration_binding | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_settings_reference | foreign-key scheduler_settings_reference_release_id_fkey | postgresql/cislib/management/cis_management/configuration_release | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_task | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_task | foreign-key scheduler_task_active_revision | postgresql/cislib/management/cis_management/scheduler_task_revision | 0..1 to 0..1 | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_task | foreign-key scheduler_task_application_id_fkey | postgresql/cislib/management/cis_management/management_application | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_task | foreign-key scheduler_task_desired_revision | postgresql/cislib/management/cis_management/scheduler_task_revision | 1..1 to 0..1 | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_task | foreign-key scheduler_task_trigger_application_id_trigger_id_fkey | postgresql/cislib/management/cis_management/scheduler_trigger | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_task_revision | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_task_revision | foreign-key scheduler_task_revision_application_id_task_id_fkey | postgresql/cislib/management/cis_management/scheduler_task | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_task_revision | foreign-key scheduler_task_revision_definition_key_fkey | postgresql/cislib/management/cis_management/scheduler_definition | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_task_revision | foreign-key scheduler_task_revision_trigger_source | postgresql/cislib/management/cis_management/scheduler_trigger_revision | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_trigger | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_trigger | foreign-key scheduler_trigger_application_id_fkey | postgresql/cislib/management/cis_management/management_application | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_trigger | foreign-key scheduler_trigger_current_revision | postgresql/cislib/management/cis_management/scheduler_trigger_revision | 1..1 to 0..1 | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_trigger_revision | physical table | — | — | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_trigger_revision | foreign-key scheduler_trigger_revision_application_id_trigger_id_fkey | postgresql/cislib/management/cis_management/scheduler_trigger | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/management/cis_management/scheduler_trigger_revision | foreign-key scheduler_trigger_revision_definition_key_fkey | postgresql/cislib/management/cis_management/scheduler_definition | 1..1 to 0..many | management | Draft | contracts/postgresql/management.schema-export.json |
| postgresql/cislib/messaging/cis_messaging/outbox | physical table | — | — | messaging | Draft | contracts/postgresql/messaging.schema-export.json |
| postgresql/cislib/messaging/cis_messaging/outbox | foreign-key outbox_processing_application_processing_environment_subsc_fkey | postgresql/cislib/messaging/cis_messaging/processing | 0..1 to 0..many | messaging | Draft | contracts/postgresql/messaging.schema-export.json |
| postgresql/cislib/messaging/cis_messaging/outbox | foreign-key outbox_rejection_id_fkey | postgresql/cislib/messaging/cis_messaging/rejections | 0..1 to 0..many | messaging | Draft | contracts/postgresql/messaging.schema-export.json |
| postgresql/cislib/messaging/cis_messaging/processing | physical table | — | — | messaging | Draft | contracts/postgresql/messaging.schema-export.json |
| postgresql/cislib/messaging/cis_messaging/processing | foreign-key processing_handoff_id_fkey | postgresql/cislib/messaging/cis_messaging/outbox | 0..1 to 0..many | messaging | Draft | contracts/postgresql/messaging.schema-export.json |
| postgresql/cislib/messaging/cis_messaging/processing | foreign-key processing_reply_id_fkey | postgresql/cislib/messaging/cis_messaging/outbox | 0..1 to 0..many | messaging | Draft | contracts/postgresql/messaging.schema-export.json |
| postgresql/cislib/messaging/cis_messaging/rejections | physical table | — | — | messaging | Draft | contracts/postgresql/messaging.schema-export.json |
| postgresql/cislib/messaging/cis_messaging/rejections | foreign-key rejections_handoff_id_fkey | postgresql/cislib/messaging/cis_messaging/outbox | 1..1 to 0..many | messaging | Draft | contracts/postgresql/messaging.schema-export.json |
| postgresql/cislib/messaging/cis_messaging/rejections | foreign-key rejections_reply_id_fkey | postgresql/cislib/messaging/cis_messaging/outbox | 0..1 to 0..many | messaging | Draft | contracts/postgresql/messaging.schema-export.json |
| postgresql/cislib/messaging/cis_messaging/schema_version | physical table | — | — | messaging | Draft | contracts/postgresql/messaging.schema-export.json |
| postgresql/cislib/messaging/cis_messaging/storage_budget | physical table | — | — | messaging | Draft | contracts/postgresql/messaging.schema-export.json |
| postgresql/cislib/operations/cis_operations/operation_journal | physical table | — | — | operations | Draft | contracts/postgresql/operations.schema-export.json |
| postgresql/cislib/operations/cis_operations/schema_version | physical table | — | — | operations | Draft | contracts/postgresql/operations.schema-export.json |
| postgresql/cislib/portal/public/accounts | physical table | — | — | portal | Draft | implementations/typescript/applications/management-portal/sql/001-sessions.sql |
| postgresql/cislib/portal/public/accounts | foreign-key accounts_userId_fkey | postgresql/cislib/portal/public/users | 1..1 to 0..many | portal | Draft | implementations/typescript/applications/management-portal/sql/001-sessions.sql |
| postgresql/cislib/portal/public/portal_schema_version | physical table | — | — | portal | Draft | implementations/typescript/applications/management-portal/sql/001-sessions.sql |
| postgresql/cislib/portal/public/sessions | physical table | — | — | portal | Draft | implementations/typescript/applications/management-portal/sql/001-sessions.sql |
| postgresql/cislib/portal/public/sessions | foreign-key sessions_userId_fkey | postgresql/cislib/portal/public/users | 1..1 to 0..many | portal | Draft | implementations/typescript/applications/management-portal/sql/001-sessions.sql |
| postgresql/cislib/portal/public/users | physical table | — | — | portal | Draft | implementations/typescript/applications/management-portal/sql/001-sessions.sql |
| postgresql/cislib/portal/public/verification_token | physical table | — | — | portal | Draft | implementations/typescript/applications/management-portal/sql/001-sessions.sql |

### Physical schema diagram

```mermaid
flowchart LR
    table1["postgresql cislib coordination cis_coordination authority_metadata"]
    table2["postgresql cislib coordination cis_coordination ownership_grant"]
    table3["postgresql cislib management cis_management configuration_adoption"]
    table4["postgresql cislib management cis_management configuration_assignment"]
    table5["postgresql cislib management cis_management configuration_binding"]
    table6["postgresql cislib management cis_management configuration_catalog"]
    table7["postgresql cislib management cis_management configuration_cohort"]
    table8["postgresql cislib management cis_management configuration_definition"]
    table9["postgresql cislib management cis_management configuration_override"]
    table10["postgresql cislib management cis_management configuration_publication"]
    table11["postgresql cislib management cis_management configuration_release"]
    table12["postgresql cislib management cis_management configuration_session"]
    table13["postgresql cislib management cis_management configuration_source"]
    table14["postgresql cislib management cis_management management_application"]
    table15["postgresql cislib management cis_management management_authority"]
    table16["postgresql cislib management cis_management management_capacity"]
    table17["postgresql cislib management cis_management management_registration"]
    table18["postgresql cislib management cis_management management_schema_version"]
    table19["postgresql cislib management cis_management rule_engine_counter"]
    table20["postgresql cislib management cis_management rule_engine_counter_execution"]
    table21["postgresql cislib management cis_management rule_engine_counter_reset"]
    table22["postgresql cislib management cis_management rule_engine_counter_scope"]
    table23["postgresql cislib management cis_management rule_engine_deployed_version"]
    table24["postgresql cislib management cis_management rule_engine_deployment_release"]
    table25["postgresql cislib management cis_management rule_engine_execution"]
    table26["postgresql cislib management cis_management rule_engine_execution_event"]
    table27["postgresql cislib management cis_management rule_engine_execution_rejection"]
    table28["postgresql cislib management cis_management rule_engine_identity"]
    table29["postgresql cislib management cis_management rule_engine_release_history"]
    table30["postgresql cislib management cis_management rule_engine_ruleset"]
    table31["postgresql cislib management cis_management rule_engine_schema"]
    table32["postgresql cislib management cis_management rule_engine_version"]
    table33["postgresql cislib management cis_management scheduler_attempt"]
    table34["postgresql cislib management cis_management scheduler_calendar"]
    table35["postgresql cislib management cis_management scheduler_catalog"]
    table36["postgresql cislib management cis_management scheduler_daily_aggregate"]
    table37["postgresql cislib management cis_management scheduler_definition"]
    table38["postgresql cislib management cis_management scheduler_event"]
    table39["postgresql cislib management cis_management scheduler_manual_event"]
    table40["postgresql cislib management cis_management scheduler_registration_reference"]
    table41["postgresql cislib management cis_management scheduler_run"]
    table42["postgresql cislib management cis_management scheduler_run_capsule"]
    table43["postgresql cislib management cis_management scheduler_settings_reference"]
    table44["postgresql cislib management cis_management scheduler_task"]
    table45["postgresql cislib management cis_management scheduler_task_revision"]
    table46["postgresql cislib management cis_management scheduler_trigger"]
    table47["postgresql cislib management cis_management scheduler_trigger_revision"]
    table48["postgresql cislib messaging cis_messaging outbox"]
    table49["postgresql cislib messaging cis_messaging processing"]
    table50["postgresql cislib messaging cis_messaging rejections"]
    table51["postgresql cislib messaging cis_messaging schema_version"]
    table52["postgresql cislib messaging cis_messaging storage_budget"]
    table53["postgresql cislib operations cis_operations operation_journal"]
    table54["postgresql cislib operations cis_operations schema_version"]
    table55["postgresql cislib portal public accounts"]
    table56["postgresql cislib portal public portal_schema_version"]
    table57["postgresql cislib portal public sessions"]
    table58["postgresql cislib portal public users"]
    table59["postgresql cislib portal public verification_token"]
    table3 --> table12
    table4 --> table5
    table4 --> table11
    table5 --> table14
    table5 --> table8
    table7 --> table14
    table9 --> table4
    table9 --> table11
    table10 --> table13
    table11 --> table10
    table11 --> table5
    table11 --> table10
    table12 --> table14
    table12 --> table17
    table13 --> table14
    table13 --> table5
    table13 --> table8
    table17 --> table14
    table19 --> table28
    table20 --> table25
    table21 --> table30
    table22 --> table30
    table23 --> table32
    table24 --> table11
    table24 --> table23
    table25 --> table23
    table26 --> table25
    table28 --> table30
    table29 --> table23
    table30 --> table14
    table30 --> table5
    table31 --> table30
    table32 --> table30
    table32 --> table31
    table33 --> table41
    table34 --> table47
    table34 --> table44
    table34 --> table41
    table38 --> table47
    table39 --> table44
    table39 --> table38
    table40 --> table17
    table41 --> table45
    table41 --> table38
    table42 --> table45
    table43 --> table5
    table43 --> table11
    table44 --> table45
    table44 --> table14
    table44 --> table45
    table44 --> table46
    table45 --> table44
    table45 --> table37
    table45 --> table47
    table46 --> table14
    table46 --> table47
    table47 --> table46
    table47 --> table37
    table48 --> table49
    table48 --> table50
    table49 --> table48
    table49 --> table48
    table50 --> table48
    table50 --> table48
    table55 --> table58
    table57 --> table58
```

<!-- cis:documentation-maintenance:end -->
