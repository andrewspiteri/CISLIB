---
title: "CISLIB PostgreSQL entity relationships"
type: reference
status: Draft
owner: Repository maintainers
review_cadence: on change
cis:
  stable_id: cislib:reference:postgresql-erd
---

# CISLIB PostgreSQL entity relationships

The entity and relationship inventory covers 46 tables and 44 physical foreign keys. The [PostgreSQL data dictionary](postgresql-data-dictionary.md) records columns and constraints for the same profiles.

## Scope and evidence

This Draft describes five PostgreSQL profiles at public CISLIB revision `8196a7c110635008182d831efd24ccbe62adc168`. The repository’s [schema target bindings](../../.cis/schema-targets.json) select the schema-only exports and Portal SQL used as evidence.

Operations and Messaging cover the offline install and upgrade paths. Their online migration and maintenance paths are outside this scope. CIS reports partial repository-wide coverage for the additional paths. References marked SQL line point to the ordered SQL in the linked source or export, including SQL embedded in JSON.

| Profile | Schema | Tables | Foreign keys | Physical dictionary observations | Source |
| --- | --- | --- | --- | --- | --- |
| Operations offline v2 | `cis_operations` | 4 | 2 | 119 | [Schema export](../../contracts/postgresql/operations.schema-export.json) |
| Coordination v1 | `cis_coordination` | 2 | 0 | 29 | [Schema export](../../contracts/postgresql/coordination.schema-export.json) |
| Messaging offline v3 | `cis_messaging` | 5 | 6 | 189 | [Schema export](../../contracts/postgresql/messaging.schema-export.json) |
| Management v11 | `cis_management` | 30 | 34 | 372 | [Schema export](../../contracts/postgresql/management.schema-export.json) |
| Management Portal sessions | `public` | 5 | 2 | 47 | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) |

## Operations offline v2

### Tables

| Table | Outgoing foreign keys | Evidence |
| --- | --- | --- |
| `"cis_operations"."operation_journal"` | 0 | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 37 |
| `"cis_operations"."operation_protection"` | 0 | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 103 |
| `"cis_operations"."operation_protection_membership"` | 2 | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 147 |
| `"cis_operations"."schema_version"` | 0 | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 160 |

### Foreign keys

Solid lines mark foreign keys whose columns belong to the child table’s primary key.

```mermaid
erDiagram
    operation_journal ||--o{ operation_protection_membership : "incarnation_id"
    operation_protection ||..o{ operation_protection_membership : "protection_id, generation_id"
```

| Foreign key | Source table and columns | Referenced table and columns | Parents per child | Children per parent | Delete / update | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `operation_protection_membership_incarnation_id_fkey` | `"cis_operations"."operation_protection_membership" ("incarnation_id")` | `"cis_operations"."operation_journal" ("incarnation_id")` | 1–1 | 0–many | cascade / no action | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 271 |
| `operation_protection_membershi_protection_id_generation_id_fkey` | `"cis_operations"."operation_protection_membership" ("protection_id", "generation_id")` | `"cis_operations"."operation_protection" ("protection_id", "generation_id")` | 1–1 | 0–many | restrict / no action | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 263 |

## Coordination v1

### Tables

| Table | Outgoing foreign keys | Evidence |
| --- | --- | --- |
| `"cis_coordination"."authority_metadata"` | 0 | [Schema export](../../contracts/postgresql/coordination.schema-export.json) · SQL line 13 |
| `"cis_coordination"."ownership_grant"` | 0 | [Schema export](../../contracts/postgresql/coordination.schema-export.json) · SQL line 39 |

## Messaging offline v3

### Tables

| Table | Outgoing foreign keys | Evidence |
| --- | --- | --- |
| `"cis_messaging"."outbox"` | 2 | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 65 |
| `"cis_messaging"."processing"` | 2 | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 160 |
| `"cis_messaging"."rejections"` | 2 | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 214 |
| `"cis_messaging"."schema_version"` | 0 | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 241 |
| `"cis_messaging"."storage_budget"` | 0 | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 253 |

### Foreign keys

Solid lines mark foreign keys whose columns belong to the child table’s primary key.

```mermaid
erDiagram
    processing |o..o{ outbox : "processing_application, processing_environment, subscription, original_message_id"
    rejections |o..o| outbox : "rejection_id"
    outbox |o..o{ processing : "handoff_id"
    outbox |o..o{ processing : "reply_id"
    outbox ||..o{ rejections : "handoff_id"
    outbox |o..o{ rejections : "reply_id"
```

| Foreign key | Source table and columns | Referenced table and columns | Parents per child | Children per parent | Delete / update | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `outbox_processing_application_processing_environment_subsc_fkey` | `"cis_messaging"."outbox" ("processing_application", "processing_environment", "subscription", "original_message_id")` | `"cis_messaging"."processing" ("application", "environment", "subscription", "message_id")` | 0–1 | 0–many | set null / no action | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 389 |
| `outbox_rejection_id_fkey` | `"cis_messaging"."outbox" ("rejection_id")` | `"cis_messaging"."rejections" ("record_id")` | 0–1 | 0–1 | set null / no action | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL lines 360 and 397 |
| `processing_handoff_id_fkey` | `"cis_messaging"."processing" ("handoff_id")` | `"cis_messaging"."outbox" ("record_id")` | 0–1 | 0–many | no action / no action | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 405 |
| `processing_reply_id_fkey` | `"cis_messaging"."processing" ("reply_id")` | `"cis_messaging"."outbox" ("record_id")` | 0–1 | 0–many | no action / no action | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 413 |
| `rejections_handoff_id_fkey` | `"cis_messaging"."rejections" ("handoff_id")` | `"cis_messaging"."outbox" ("record_id")` | 1–1 | 0–many | no action / no action | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 421 |
| `rejections_reply_id_fkey` | `"cis_messaging"."rejections" ("reply_id")` | `"cis_messaging"."outbox" ("record_id")` | 0–1 | 0–many | no action / no action | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 429 |

## Management v11

### Tables

| Table | Outgoing foreign keys | Evidence |
| --- | --- | --- |
| `"cis_management"."configuration_adoption"` | 1 | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 91 |
| `"cis_management"."configuration_assignment"` | 2 | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 75 |
| `"cis_management"."configuration_binding"` | 2 | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 51 |
| `"cis_management"."configuration_catalog"` | 0 | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 37 |
| `"cis_management"."configuration_cohort"` | 1 | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 83 |
| `"cis_management"."configuration_definition"` | 0 | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 45 |
| `"cis_management"."configuration_override"` | 2 | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 79 |
| `"cis_management"."configuration_publication"` | 1 | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 62 |
| `"cis_management"."configuration_release"` | 3 | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 68 |
| `"cis_management"."configuration_session"` | 2 | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 87 |
| `"cis_management"."configuration_source"` | 3 | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 55 |
| `"cis_management"."management_application"` | 0 | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 13 |
| `"cis_management"."management_authority"` | 0 | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 27 |
| `"cis_management"."management_capacity"` | 0 | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 8 |
| `"cis_management"."management_registration"` | 1 | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 17 |
| `"cis_management"."management_schema_version"` | 0 | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 3 |
| `"cis_management"."rule_engine_counter"` | 1 | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 218 |
| `"cis_management"."rule_engine_counter_execution"` | 1 | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 226 |
| `"cis_management"."rule_engine_counter_reset"` | 1 | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 233 |
| `"cis_management"."rule_engine_counter_scope"` | 1 | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 213 |
| `"cis_management"."rule_engine_deployed_version"` | 1 | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 137 |
| `"cis_management"."rule_engine_deployment_release"` | 2 | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 143 |
| `"cis_management"."rule_engine_execution"` | 1 | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 169 |
| `"cis_management"."rule_engine_execution_event"` | 1 | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 192 |
| `"cis_management"."rule_engine_execution_rejection"` | 0 | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 203 |
| `"cis_management"."rule_engine_identity"` | 1 | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 129 |
| `"cis_management"."rule_engine_release_history"` | 1 | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 151 |
| `"cis_management"."rule_engine_ruleset"` | 2 | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 102 |
| `"cis_management"."rule_engine_schema"` | 1 | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 114 |
| `"cis_management"."rule_engine_version"` | 2 | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 119 |

### Foreign keys

| Foreign key | Source table and columns | Referenced table and columns | Parents per child | Children per parent | Delete / update | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `configuration_adoption_registration_id_fkey` | `"cis_management"."configuration_adoption" ("registration_id")` | `"cis_management"."configuration_session" ("registration_id")` | 1–1 | 0–1 | cascade / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 92 |
| `configuration_assignment_binding_id_fkey` | `"cis_management"."configuration_assignment" ("binding_id")` | `"cis_management"."configuration_binding" ("binding_id")` | 1–1 | 0–1 | no action / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 76 |
| `configuration_assignment_default_release_id_fkey` | `"cis_management"."configuration_assignment" ("default_release_id")` | `"cis_management"."configuration_release" ("release_id")` | 0–1 | 0–many | restrict / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 77 |
| `configuration_binding_application_id_fkey` | `"cis_management"."configuration_binding" ("application_id")` | `"cis_management"."management_application" ("application_id")` | 1–1 | 0–many | no action / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 52 |
| `configuration_binding_definition_id_fkey` | `"cis_management"."configuration_binding" ("definition_id")` | `"cis_management"."configuration_definition" ("definition_id")` | 1–1 | 0–many | no action / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 53 |
| `configuration_cohort_application_id_fkey` | `"cis_management"."configuration_cohort" ("application_id")` | `"cis_management"."management_application" ("application_id")` | 1–1 | 0–many | no action / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 84 |
| `configuration_override_binding_id_fkey` | `"cis_management"."configuration_override" ("binding_id")` | `"cis_management"."configuration_assignment" ("binding_id")` | 1–1 | 0–many | no action / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 80 |
| `configuration_override_release_id_fkey` | `"cis_management"."configuration_override" ("release_id")` | `"cis_management"."configuration_release" ("release_id")` | 1–1 | 0–many | restrict / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 81 |
| `configuration_publication_source_id_fkey` | `"cis_management"."configuration_publication" ("source_id")` | `"cis_management"."configuration_source" ("source_id")` | 1–1 | 0–many | no action / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 63 |
| `configuration_release_application_publication_id_fkey` | `"cis_management"."configuration_release" ("application_publication_id")` | `"cis_management"."configuration_publication" ("publication_id")` | 0–1 | 0–many | restrict / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 71 |
| `configuration_release_binding_id_fkey` | `"cis_management"."configuration_release" ("binding_id")` | `"cis_management"."configuration_binding" ("binding_id")` | 1–1 | 0–many | no action / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 69 |
| `configuration_release_common_publication_id_fkey` | `"cis_management"."configuration_release" ("common_publication_id")` | `"cis_management"."configuration_publication" ("publication_id")` | 0–1 | 0–many | restrict / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 70 |
| `configuration_session_application_id_fkey` | `"cis_management"."configuration_session" ("application_id")` | `"cis_management"."management_application" ("application_id")` | 1–1 | 0–many | no action / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 89 |
| `configuration_session_registration_id_fkey` | `"cis_management"."configuration_session" ("registration_id")` | `"cis_management"."management_registration" ("registration_id")` | 1–1 | 0–1 | cascade / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 88 |
| `configuration_source_application_id_fkey` | `"cis_management"."configuration_source" ("application_id")` | `"cis_management"."management_application" ("application_id")` | 0–1 | 0–many | no action / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 57 |
| `configuration_source_binding_id_fkey` | `"cis_management"."configuration_source" ("binding_id")` | `"cis_management"."configuration_binding" ("binding_id")` | 0–1 | 0–many | no action / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 58 |
| `configuration_source_definition_id_fkey` | `"cis_management"."configuration_source" ("definition_id")` | `"cis_management"."configuration_definition" ("definition_id")` | 1–1 | 0–many | no action / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 56 |
| `management_registration_application_id_fkey` | `"cis_management"."management_registration" ("application_id")` | `"cis_management"."management_application" ("application_id")` | 1–1 | 0–many | no action / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 18 |
| `rule_engine_counter_ruleset_key_rule_id_fkey` | `"cis_management"."rule_engine_counter" ("ruleset_key", "rule_id")` | `"cis_management"."rule_engine_identity" ("ruleset_key", "rule_id")` | 1–1 | 0–1 | no action / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 225 |
| `rule_engine_counter_execution_ruleset_key_execution_id_fkey` | `"cis_management"."rule_engine_counter_execution" ("ruleset_key", "execution_id")` | `"cis_management"."rule_engine_execution" ("ruleset_key", "execution_id")` | 1–1 | 0–1 | no action / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 232 |
| `rule_engine_counter_reset_ruleset_key_fkey` | `"cis_management"."rule_engine_counter_reset" ("ruleset_key")` | `"cis_management"."rule_engine_ruleset" ("ruleset_key")` | 1–1 | 0–many | no action / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 236 |
| `rule_engine_counter_scope_ruleset_key_fkey` | `"cis_management"."rule_engine_counter_scope" ("ruleset_key")` | `"cis_management"."rule_engine_ruleset" ("ruleset_key")` | 1–1 | 0–1 | no action / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 214 |
| `rule_engine_deployed_version_ruleset_key_version_id_fkey` | `"cis_management"."rule_engine_deployed_version" ("ruleset_key", "version_id")` | `"cis_management"."rule_engine_version" ("ruleset_key", "version_id")` | 1–1 | 0–1 | no action / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 142 |
| `rule_engine_deployment_release_release_id_fkey` | `"cis_management"."rule_engine_deployment_release" ("release_id")` | `"cis_management"."configuration_release" ("release_id")` | 1–1 | 0–1 | cascade / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 144 |
| `rule_engine_deployment_release_ruleset_key_version_id_fkey` | `"cis_management"."rule_engine_deployment_release" ("ruleset_key", "version_id")` | `"cis_management"."rule_engine_deployed_version" ("ruleset_key", "version_id")` | 1–1 | 0–1 | no action / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 148 |
| `rule_engine_execution_ruleset_key_version_id_fkey` | `"cis_management"."rule_engine_execution" ("ruleset_key", "version_id")` | `"cis_management"."rule_engine_deployed_version" ("ruleset_key", "version_id")` | 1–1 | 0–many | no action / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 185 |
| `rule_engine_execution_event_ruleset_key_execution_id_fkey` | `"cis_management"."rule_engine_execution_event" ("ruleset_key", "execution_id")` | `"cis_management"."rule_engine_execution" ("ruleset_key", "execution_id")` | 1–1 | 0–many | cascade / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 201 |
| `rule_engine_identity_ruleset_key_fkey` | `"cis_management"."rule_engine_identity" ("ruleset_key")` | `"cis_management"."rule_engine_ruleset" ("ruleset_key")` | 1–1 | 0–many | no action / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 130 |
| `rule_engine_release_history_ruleset_key_version_id_fkey` | `"cis_management"."rule_engine_release_history" ("ruleset_key", "version_id")` | `"cis_management"."rule_engine_deployed_version" ("ruleset_key", "version_id")` | 1–1 | 0–many | no action / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 155 |
| `rule_engine_ruleset_application_id_fkey` | `"cis_management"."rule_engine_ruleset" ("application_id")` | `"cis_management"."management_application" ("application_id")` | 1–1 | 0–many | no action / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 104 |
| `rule_engine_ruleset_configuration_binding_id_fkey` | `"cis_management"."rule_engine_ruleset" ("configuration_binding_id")` | `"cis_management"."configuration_binding" ("binding_id")` | 0–1 | 0–many | no action / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 136 |
| `rule_engine_schema_ruleset_key_fkey` | `"cis_management"."rule_engine_schema" ("ruleset_key")` | `"cis_management"."rule_engine_ruleset" ("ruleset_key")` | 1–1 | 0–many | no action / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 115 |
| `rule_engine_version_ruleset_key_fkey` | `"cis_management"."rule_engine_version" ("ruleset_key")` | `"cis_management"."rule_engine_ruleset" ("ruleset_key")` | 1–1 | 0–many | no action / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 120 |
| `rule_engine_version_ruleset_key_schema_revision_fkey` | `"cis_management"."rule_engine_version" ("ruleset_key", "schema_revision")` | `"cis_management"."rule_engine_schema" ("ruleset_key", "schema_revision")` | 1–1 | 0–many | no action / no action | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 128 |

## Management Portal sessions

### Tables

| Table | Outgoing foreign keys | Evidence |
| --- | --- | --- |
| `"public"."accounts"` | 1 | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 11 |
| `"public"."portal_schema_version"` | 0 | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 1 |
| `"public"."sessions"` | 1 | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 26 |
| `"public"."users"` | 0 | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 4 |
| `"public"."verification_token"` | 0 | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 33 |

### Foreign keys

Solid lines mark foreign keys whose columns belong to the child table’s primary key.

```mermaid
erDiagram
    users ||..o{ accounts : "userId"
    users ||..o{ sessions : "userId"
```

| Foreign key | Source table and columns | Referenced table and columns | Parents per child | Children per parent | Delete / update | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `accounts_userId_fkey` | `"public"."accounts" ("userId")` | `"public"."users" ("id")` | 1–1 | 0–many | cascade / no action | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 13 |
| `sessions_userId_fkey` | `"public"."sessions" ("userId")` | `"public"."users" ("id")` | 1–1 | 0–many | cascade / no action | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 28 |
