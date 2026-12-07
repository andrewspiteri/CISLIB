---
title: "CISLIB PostgreSQL data dictionary"
type: reference
status: Draft
owner: Repository maintainers
review_cadence: on change
cis:
  stable_id: cislib:reference:postgresql-data-dictionary
---

# CISLIB PostgreSQL data dictionary

The 756 physical observations cover 46 tables, 390 columns, 195 CHECK constraints, 46 primary keys, 44 foreign keys, 17 unique constraints, and 18 indexes. The [PostgreSQL ERD](postgresql-erd.md) maps their foreign keys and cardinalities.

A dash marks an attribute with no value in the bound facts. The sensitivity column reports explicit source markings.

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

### operation_journal

[Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 37

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `application` | `text` | No | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 38 |
| `authority_database` | `text` | Yes | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 59 |
| `base_duplicate_microseconds` | `bigint` | Yes | — | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 66 |
| `base_policy_id` | `text` | Yes | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 63 |
| `base_policy_version` | `integer` | Yes | — | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 64 |
| `base_result_microseconds` | `bigint` | Yes | — | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 65 |
| `base_retention_format` | `integer` | Yes | — | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 62 |
| `business_decision` | `smallint` | Yes | — | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 50 |
| `claim_xid` | `xid8` | No | `pg_current_xact_id ( )` | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 46 |
| `environment` | `text` | No | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 39 |
| `error_code` | `text` | Yes | — | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 52 |
| `error_message` | `text` | Yes | — | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 53 |
| `finalized` | `boolean` | No | `false` | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 47 |
| `fingerprint` | `bytea` | No | — | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 45 |
| `fingerprint_contract` | `text` | No | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 43 |
| `fingerprint_version` | `integer` | No | — | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 44 |
| `idempotency_key` | `text` | No | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 42 |
| `incarnation_id` | `uuid` | No | `gen_random_uuid ( )` | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 57 |
| `membership_count` | `smallint` | No | `0` | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 58 |
| `operation_name` | `text` | No | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 41 |
| `protection_expires_at` | `timestamp with time zone` | Yes | — | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 56 |
| `recorded_at` | `timestamp with time zone` | Yes | — | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 54 |
| `resource_identifier` | `text` | Yes | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 61 |
| `resource_type` | `text` | Yes | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 60 |
| `result_contract` | `text` | Yes | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 48 |
| `result_expires_at` | `timestamp with time zone` | Yes | — | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 55 |
| `result_payload` | `bytea` | Yes | — | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 51 |
| `result_version` | `integer` | Yes | — | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 49 |
| `scope` | `text` | No | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 40 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `operation_journal_application_check` | — | `( ( ( char_length ( application ) >= 1 ) and ( char_length ( application ) <= 255 ) ) and ( octet_length ( application ) <= 1020 ) )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 67 |
| Check | `operation_journal_authority_database_check` | — | `( ( octet_length ( authority_database ) >= 1 ) and ( octet_length ( authority_database ) <= 256 ) )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 68 |
| Check | `operation_journal_base_duplicate_microseconds_check` | — | `( base_duplicate_microseconds > 0 )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 69 |
| Check | `operation_journal_base_policy_id_check` | — | `( base_policy_id ~ '^[A-Za-z0-9][A-Za-z0-9_.:/-]{0,127}$' :: text )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 70 |
| Check | `operation_journal_base_policy_shape` | — | `( ( ( base_policy_id is null ) = ( base_policy_version is null ) ) and ( ( base_retention_format is not null ) or ( ( base_policy_id is null ) and ( base_result_microseconds is null ) and ( base_duplicate_microseconds is null ) ) ) and ( ( base_duplicate_microseconds is null ) or ( ( base_result_microseconds is not null ) and ( base_duplicate_microseconds >= base_result_microseconds ) ) ) )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 71 |
| Check | `operation_journal_base_policy_version_check` | — | `( base_policy_version > 0 )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 72 |
| Check | `operation_journal_base_result_microseconds_check` | — | `( base_result_microseconds > 0 )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 73 |
| Check | `operation_journal_base_retention_format_check` | — | `( base_retention_format > 0 )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 74 |
| Check | `operation_journal_business_decision_check` | — | `( business_decision = any ( array [ 0 , 1 ] ) )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 75 |
| Check | `operation_journal_check` | — | `( ( protection_expires_at is null ) or ( ( result_expires_at is not null ) and ( protection_expires_at >= result_expires_at ) ) )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 76 |
| Check | `operation_journal_check1` | — | `( ( result_expires_at is null ) or ( result_expires_at > recorded_at ) )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 77 |
| Check | `operation_journal_check2` | — | `( ( ( not finalized ) and ( result_contract is null ) and ( result_version is null ) and ( business_decision is null ) and ( result_payload is null ) and ( error_code is null ) and ( error_message is null ) and ( recorded_at is null ) and ( result_expires_at is null ) and ( protection_expires_at is null ) ) or ( finalized and ( result_contract is not null ) and ( result_version is not null ) and ( business_decision is not null ) and ( recorded_at is not null ) and ( ( ( business_decision = 0 ) and ( result_payload is not null ) and ( error_code is null ) and ( error_message is null ) ) or ( ( business_decision = 1 ) and ( result_payload is null ) and ( error_code is not null ) and ( error_message is not null ) ) or ( ( result_expires_at is not null ) and ( result_payload is null ) and ( error_code is null ) and ( error_message is null ) ) ) ) )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 78 |
| Check | `operation_journal_environment_check` | — | `( ( ( char_length ( environment ) >= 1 ) and ( char_length ( environment ) <= 255 ) ) and ( octet_length ( environment ) <= 1020 ) )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 79 |
| Check | `operation_journal_error_code_check` | — | `( ( ( char_length ( error_code ) >= 1 ) and ( char_length ( error_code ) <= 128 ) ) and ( error_code ~ '^[ -~]+$' :: text ) )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 80 |
| Check | `operation_journal_error_message_check` | — | `( ( octet_length ( error_message ) >= 1 ) and ( octet_length ( error_message ) <= 1024 ) )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 81 |
| Check | `operation_journal_fingerprint_check` | — | `( octet_length ( fingerprint ) = 32 )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 82 |
| Check | `operation_journal_fingerprint_contract_check` | — | `( fingerprint_contract ~ '^[A-Za-z0-9][A-Za-z0-9_.:/-]{0,127}$' :: text )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 83 |
| Check | `operation_journal_fingerprint_version_check` | — | `( fingerprint_version > 0 )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 84 |
| Check | `operation_journal_idempotency_key_check` | — | `( idempotency_key ~ '^[!-~]{1,128}$' :: text )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 85 |
| Check | `operation_journal_incarnation_nonempty` | — | `( incarnation_id <> '00000000-0000-0000-0000-000000000000' :: uuid )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 86 |
| Check | `operation_journal_membership_count_check` | — | `( ( membership_count >= 0 ) and ( membership_count <= 16 ) )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 87 |
| Check | `operation_journal_operation_name_check` | — | `( operation_name ~ '^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$' :: text )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 88 |
| Check | `operation_journal_resource_identifier_check` | — | `( ( octet_length ( resource_identifier ) >= 1 ) and ( octet_length ( resource_identifier ) <= 4096 ) )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 89 |
| Check | `operation_journal_resource_shape` | — | `( ( ( authority_database is null ) and ( resource_type is null ) and ( resource_identifier is null ) and ( membership_count = 0 ) ) or ( ( authority_database is not null ) and ( resource_type is not null ) and ( resource_identifier is not null ) ) )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 90 |
| Check | `operation_journal_resource_type_check` | — | `( ( octet_length ( resource_type ) >= 1 ) and ( octet_length ( resource_type ) <= 4096 ) )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 91 |
| Check | `operation_journal_result_contract_check` | — | `( result_contract ~ '^[A-Za-z0-9][A-Za-z0-9_.:/-]{0,127}$' :: text )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 92 |
| Check | `operation_journal_result_payload_check` | — | `( octet_length ( result_payload ) <= 1048576 )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 93 |
| Check | `operation_journal_result_version_check` | — | `( result_version > 0 )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 94 |
| Check | `operation_journal_scope_check` | — | `( ( octet_length ( scope ) >= 1 ) and ( octet_length ( scope ) <= 256 ) )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 95 |
| Index | `operation_journal_duplicate_deadline` | `"application", "environment", "scope", "operation_name", "protection_expires_at", "idempotency_key"` | `Partial · using btree (application , environment , scope , operation_name , protection_expires_at , idempotency_key) where ( finalized and ( protection_expires_at is not null ) )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 227 |
| Index | `operation_journal_result_deadline` | `"application", "environment", "scope", "operation_name", "result_expires_at", "idempotency_key"` | `Partial · using btree (application , environment , scope , operation_name , result_expires_at , idempotency_key) where ( finalized and ( result_expires_at is not null ) )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 234 |
| Primary key | `operation_journal_pkey` | `"application", "environment", "scope", "operation_name", "idempotency_key"` | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 180 |
| Unique | `operation_journal_incarnation_unique` | `"incarnation_id"` | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 172 |

### operation_protection

[Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 103

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `allowed_operation_names` | `text [ ]` | No | — | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 114 |
| `application` | `text` | No | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 105 |
| `authority_database` | `text` | No | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 111 |
| `closed_recorded_at` | `timestamp with time zone` | Yes | — | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 120 |
| `duplicate_tail_microseconds` | `bigint` | No | — | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 119 |
| `environment` | `text` | No | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 106 |
| `generation_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 110 |
| `lifecycle_id` | `text` | No | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 109 |
| `policy_id` | `text` | No | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 115 |
| `policy_version` | `integer` | No | — | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 116 |
| `protection_id` | `uuid` | No | `gen_random_uuid ( )` | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 104 |
| `protection_kind` | `text` | No | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 108 |
| `release_observed_at` | `timestamp with time zone` | Yes | — | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 121 |
| `resource_identifier` | `text` | No | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 113 |
| `resource_type` | `text` | No | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 112 |
| `result_tail_microseconds` | `bigint` | No | — | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 118 |
| `retention_format` | `integer` | No | — | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 117 |
| `scope` | `text` | No | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 107 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `operation_protection_allowed_operation_names_check` | — | `( ( array_ndims ( allowed_operation_names ) = 1 ) and ( ( cardinality ( allowed_operation_names ) >= 1 ) and ( cardinality ( allowed_operation_names ) <= 16 ) ) and ( array_position ( allowed_operation_names , null :: text ) is null ) )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 122 |
| Check | `operation_protection_application_check` | — | `( ( ( char_length ( application ) >= 1 ) and ( char_length ( application ) <= 255 ) ) and ( octet_length ( application ) <= 1020 ) )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 123 |
| Check | `operation_protection_authority_database_check` | — | `( ( octet_length ( authority_database ) >= 1 ) and ( octet_length ( authority_database ) <= 256 ) )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 124 |
| Check | `operation_protection_check` | — | `( duplicate_tail_microseconds >= result_tail_microseconds )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 125 |
| Check | `operation_protection_check1` | — | `( ( release_observed_at is null ) or ( closed_recorded_at is not null ) )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 126 |
| Check | `operation_protection_closed_recorded_at_check` | — | `isfinite ( closed_recorded_at )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 127 |
| Check | `operation_protection_environment_check` | — | `( ( ( char_length ( environment ) >= 1 ) and ( char_length ( environment ) <= 255 ) ) and ( octet_length ( environment ) <= 1020 ) )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 128 |
| Check | `operation_protection_generation_id_check` | — | `( generation_id <> '00000000-0000-0000-0000-000000000000' :: uuid )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 129 |
| Check | `operation_protection_lifecycle_id_check` | — | `( lifecycle_id ~ '^[!-~]{1,128}$' :: text )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 130 |
| Check | `operation_protection_policy_id_check` | — | `( policy_id ~ '^[A-Za-z0-9][A-Za-z0-9_.:/-]{0,127}$' :: text )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 131 |
| Check | `operation_protection_policy_version_check` | — | `( policy_version > 0 )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 132 |
| Check | `operation_protection_protection_kind_check` | — | `( protection_kind ~ '^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$' :: text )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 133 |
| Check | `operation_protection_release_observed_at_check` | — | `isfinite ( release_observed_at )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 134 |
| Check | `operation_protection_resource_identifier_check` | — | `( ( octet_length ( resource_identifier ) >= 1 ) and ( octet_length ( resource_identifier ) <= 4096 ) )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 135 |
| Check | `operation_protection_resource_type_check` | — | `( ( octet_length ( resource_type ) >= 1 ) and ( octet_length ( resource_type ) <= 4096 ) )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 136 |
| Check | `operation_protection_result_tail_microseconds_check` | — | `( result_tail_microseconds > 0 )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 137 |
| Check | `operation_protection_retention_format_check` | — | `( retention_format > 0 )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 138 |
| Check | `operation_protection_scope_check` | — | `( ( octet_length ( scope ) >= 1 ) and ( octet_length ( scope ) <= 256 ) )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 139 |
| Index | `operation_protection_pending_page` | `"application", "environment", "scope", "protection_kind", "lifecycle_id"` | `Partial · using btree (application , environment , scope , protection_kind , lifecycle_id) where ( ( closed_recorded_at is not null ) and ( release_observed_at is null ) )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 248 |
| Primary key | `operation_protection_pkey` | `"protection_id"` | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 204 |
| Unique | `operation_protection_application_environment_scope_protecti_key` | `"application", "environment", "scope", "protection_kind", "lifecycle_id"` | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 188 |
| Unique | `operation_protection_protection_id_generation_id_key` | `"protection_id", "generation_id"` | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 212 |

### operation_protection_membership

[Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 147

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `attached_at` | `timestamp with time zone` | No | — | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 151 |
| `generation_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 150 |
| `incarnation_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 148 |
| `protection_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 149 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `operation_protection_membership_attached_at_check` | — | `isfinite ( attached_at )` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 152 |
| Foreign key | `operation_protection_membership_incarnation_id_fkey` | `"incarnation_id"` | `"cis_operations"."operation_journal" ("incarnation_id") MATCH simple ON DELETE cascade ON UPDATE no action` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 271 |
| Foreign key | `operation_protection_membershi_protection_id_generation_id_fkey` | `"protection_id", "generation_id"` | `"cis_operations"."operation_protection" ("protection_id", "generation_id") MATCH simple ON DELETE restrict ON UPDATE no action` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 263 |
| Index | `operation_protection_member_page` | `"protection_id", "generation_id", "incarnation_id"` | `using btree (protection_id , generation_id , incarnation_id)` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 241 |
| Primary key | `operation_protection_membership_pkey` | `"incarnation_id", "protection_id"` | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 196 |

### schema_version

[Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 160

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `singleton` | `boolean` | No | — | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 161 |
| `version` | `integer` | No | — | — | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 162 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `schema_version_singleton_check` | — | `singleton` | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 163 |
| Primary key | `schema_version_pkey` | `"singleton"` | — | [Schema export](../../contracts/postgresql/operations.schema-export.json) · SQL line 220 |

## Coordination v1

### authority_metadata

[Schema export](../../contracts/postgresql/coordination.schema-export.json) · SQL line 13

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `authority_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/coordination.schema-export.json) · SQL line 16 |
| `singleton` | `boolean` | No | — | — | — | [Schema export](../../contracts/postgresql/coordination.schema-export.json) · SQL line 14 |
| `version` | `integer` | No | — | — | — | [Schema export](../../contracts/postgresql/coordination.schema-export.json) · SQL line 15 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `authority_metadata_authority_id_check` | — | `( authority_id <> '00000000-0000-0000-0000-000000000000' :: uuid )` | [Schema export](../../contracts/postgresql/coordination.schema-export.json) · SQL line 17 |
| Check | `authority_metadata_singleton_check` | — | `singleton` | [Schema export](../../contracts/postgresql/coordination.schema-export.json) · SQL line 18 |
| Check | `authority_metadata_version_check` | — | `( version = 1 )` | [Schema export](../../contracts/postgresql/coordination.schema-export.json) · SQL line 19 |
| Primary key | `authority_metadata_pkey` | `"singleton"` | — | [Schema export](../../contracts/postgresql/coordination.schema-export.json) · SQL line 67 |

### ownership_grant

[Schema export](../../contracts/postgresql/coordination.schema-export.json) · SQL line 39

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `acquisition_id` | `uuid` | Yes | — | — | — | [Schema export](../../contracts/postgresql/coordination.schema-export.json) · SQL line 46 |
| `duty_id` | `text` | No | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/coordination.schema-export.json) · SQL line 42 |
| `environment` | `text` | No | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/coordination.schema-export.json) · SQL line 40 |
| `execution_scope` | `text` | No | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/coordination.schema-export.json) · SQL line 41 |
| `expires_at` | `timestamp with time zone` | Yes | — | — | — | [Schema export](../../contracts/postgresql/coordination.schema-export.json) · SQL line 48 |
| `generation` | `bigint` | Yes | — | — | — | [Schema export](../../contracts/postgresql/coordination.schema-export.json) · SQL line 47 |
| `instance_id` | `text` | Yes | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/coordination.schema-export.json) · SQL line 45 |
| `owner_application` | `text` | Yes | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/coordination.schema-export.json) · SQL line 44 |
| `released` | `boolean` | No | `true` | — | — | [Schema export](../../contracts/postgresql/coordination.schema-export.json) · SQL line 49 |
| `resource_id` | `text` | No | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/coordination.schema-export.json) · SQL line 43 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `ownership_grant_acquisition_id_check` | — | `( acquisition_id <> '00000000-0000-0000-0000-000000000000' :: uuid )` | [Schema export](../../contracts/postgresql/coordination.schema-export.json) · SQL line 50 |
| Check | `ownership_grant_check` | — | `( ( ( owner_application is null ) and ( instance_id is null ) and ( acquisition_id is null ) and ( generation is null ) and ( expires_at is null ) and released ) or ( ( owner_application is not null ) and ( instance_id is not null ) and ( acquisition_id is not null ) and ( generation is not null ) and ( expires_at is not null ) ) )` | [Schema export](../../contracts/postgresql/coordination.schema-export.json) · SQL line 51 |
| Check | `ownership_grant_duty_id_check` | — | `( ( octet_length ( duty_id ) >= 1 ) and ( octet_length ( duty_id ) <= 128 ) )` | [Schema export](../../contracts/postgresql/coordination.schema-export.json) · SQL line 52 |
| Check | `ownership_grant_environment_check` | — | `( ( octet_length ( environment ) >= 1 ) and ( octet_length ( environment ) <= 1024 ) )` | [Schema export](../../contracts/postgresql/coordination.schema-export.json) · SQL line 53 |
| Check | `ownership_grant_execution_scope_check` | — | `( ( octet_length ( execution_scope ) >= 1 ) and ( octet_length ( execution_scope ) <= 256 ) )` | [Schema export](../../contracts/postgresql/coordination.schema-export.json) · SQL line 54 |
| Check | `ownership_grant_generation_check` | — | `( generation > 0 )` | [Schema export](../../contracts/postgresql/coordination.schema-export.json) · SQL line 55 |
| Check | `ownership_grant_instance_id_check` | — | `( ( octet_length ( instance_id ) >= 1 ) and ( octet_length ( instance_id ) <= 128 ) )` | [Schema export](../../contracts/postgresql/coordination.schema-export.json) · SQL line 56 |
| Check | `ownership_grant_owner_application_check` | — | `( ( octet_length ( owner_application ) >= 1 ) and ( octet_length ( owner_application ) <= 1024 ) )` | [Schema export](../../contracts/postgresql/coordination.schema-export.json) · SQL line 57 |
| Check | `ownership_grant_resource_id_check` | — | `( ( octet_length ( resource_id ) >= 1 ) and ( octet_length ( resource_id ) <= 512 ) )` | [Schema export](../../contracts/postgresql/coordination.schema-export.json) · SQL line 58 |
| Primary key | `ownership_grant_pkey` | `"environment", "execution_scope", "duty_id", "resource_id"` | — | [Schema export](../../contracts/postgresql/coordination.schema-export.json) · SQL line 75 |

## Messaging offline v3

### outbox

[Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 65

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `application` | `text` | No | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 67 |
| `attempts` | `integer` | No | `0` | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 97 |
| `created_at` | `timestamp with time zone` | No | `clock_timestamp ( )` | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 92 |
| `digest` | `bytea` | No | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 77 |
| `eligible_at` | `timestamp with time zone` | No | `clock_timestamp ( )` | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 90 |
| `encoded_length` | `integer` | No | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 79 |
| `envelope` | `bytea` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 78 |
| `environment` | `text` | No | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 68 |
| `expiry_admission_sequence` | `bigint` | No | `0` | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 115 |
| `expiry_admitted_at` | `timestamp with time zone` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 118 |
| `expiry_admitted_owner` | `uuid` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 116 |
| `expiry_admitted_version` | `bigint` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 117 |
| `expiry_configuration_revision` | `text` | Yes | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 105 |
| `expiry_confirmation_observed` | `boolean` | No | `false` | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 123 |
| `expiry_contract_name` | `text` | Yes | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 107 |
| `expiry_contract_version` | `integer` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 108 |
| `expiry_deadline` | `timestamp with time zone` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 110 |
| `expiry_last_disposition` | `smallint` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 119 |
| `expiry_last_not_invoked_reason` | `smallint` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 120 |
| `expiry_last_outcome_at` | `timestamp with time zone` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 121 |
| `expiry_last_safe_code` | `text` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 122 |
| `expiry_metadata_deadline` | `timestamp with time zone` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 112 |
| `expiry_metadata_micros` | `bigint` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 111 |
| `expiry_payload_removed_at` | `timestamp with time zone` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 114 |
| `expiry_policy_fingerprint` | `bytea` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 104 |
| `expiry_policy_id` | `text` | Yes | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 102 |
| `expiry_policy_version` | `integer` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 103 |
| `expiry_recorded_at` | `timestamp with time zone` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 113 |
| `expiry_store_alias` | `text` | Yes | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 106 |
| `expiry_uncertainty_observed` | `boolean` | No | `false` | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 124 |
| `expiry_window_micros` | `bigint` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 109 |
| `generation` | `integer` | No | `0` | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 87 |
| `message_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 69 |
| `ordinal` | `integer` | No | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 86 |
| `original_message_id` | `uuid` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 83 |
| `payload_expires` | `timestamp with time zone` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 96 |
| `payload_retention_micros` | `bigint` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 95 |
| `processing_application` | `text` | Yes | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 80 |
| `processing_environment` | `text` | Yes | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 81 |
| `provenance` | `text` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 88 |
| `published_at` | `timestamp with time zone` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 94 |
| `purpose` | `smallint` | No | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 76 |
| `record_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 66 |
| `rejection_id` | `uuid` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 84 |
| `reply_application` | `text` | Yes | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 72 |
| `reply_endpoint` | `uuid` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 74 |
| `reply_environment` | `text` | Yes | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 73 |
| `reply_expired` | `boolean` | No | `false` | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 91 |
| `reply_to_message_id` | `uuid` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 75 |
| `reservation_owner` | `uuid` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 98 |
| `reservation_version` | `bigint` | No | `0` | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 99 |
| `reserved_until` | `timestamp with time zone` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 100 |
| `route_alias` | `text` | No | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 70 |
| `safe_code` | `text` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 101 |
| `staged_xid` | `xid8` | No | `pg_current_xact_id ( )` | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 85 |
| `state` | `smallint` | No | `0` | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 89 |
| `subscription` | `text` | Yes | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 82 |
| `target_subscription` | `text` | Yes | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 71 |
| `updated_at` | `timestamp with time zone` | No | `clock_timestamp ( )` | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 93 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `outbox_application_check` | — | `( ( ( char_length ( application ) >= 1 ) and ( char_length ( application ) <= 255 ) ) and ( octet_length ( application ) <= 1020 ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 125 |
| Check | `outbox_attempts_check` | — | `( attempts >= 0 )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 126 |
| Check | `outbox_check` | — | `( ( ( reply_application is null ) and ( reply_environment is null ) and ( reply_endpoint is null ) ) or ( ( reply_application is not null ) and ( reply_environment is not null ) and ( reply_endpoint is not null ) ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 127 |
| Check | `outbox_check1` | — | `( ( ( processing_application is null ) and ( processing_environment is null ) and ( subscription is null ) and ( original_message_id is null ) ) or ( ( processing_application is not null ) and ( processing_environment is not null ) and ( subscription is not null ) and ( original_message_id is not null ) ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 128 |
| Check | `outbox_check2` | — | `( ( processing_application is null ) or ( rejection_id is null ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 129 |
| Check | `outbox_check3` | — | `( ( rejection_id is null ) or ( purpose = 3 ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 130 |
| Check | `outbox_check4` | — | `( ( purpose = 3 ) = ( reply_to_message_id is not null ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 131 |
| Check | `outbox_check5` | — | `( ( purpose <> 3 ) or ( state = 2 ) or reply_expired or ( ( processing_application is not null ) <> ( rejection_id is not null ) ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 132 |
| Check | `outbox_check6` | — | `( ( state <> 1 ) or ( ( reservation_owner is not null ) and ( reserved_until is not null ) ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 133 |
| Check | `outbox_check7` | — | `( ( not reply_expired ) or ( ( purpose = 3 ) and ( state = 3 ) and ( safe_code is not null ) and ( safe_code = 'messaging.reply_destination_expired' :: text ) ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 134 |
| Check | `outbox_check9` | — | `( ( envelope is null ) or ( octet_length ( envelope ) = encoded_length ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 135 |
| Check | `outbox_digest_check` | — | `( octet_length ( digest ) = 32 )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 136 |
| Check | `outbox_encoded_length_check` | — | `( ( encoded_length >= 1 ) and ( encoded_length <= 1064960 ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 137 |
| Check | `outbox_envelope_check` | — | `( ( octet_length ( envelope ) >= 1 ) and ( octet_length ( envelope ) <= 1064960 ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 138 |
| Check | `outbox_environment_check` | — | `( ( ( char_length ( environment ) >= 1 ) and ( char_length ( environment ) <= 255 ) ) and ( octet_length ( environment ) <= 1020 ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 139 |
| Check | `outbox_expiry_evidence_v3` | — | `( ( ( expiry_admission_sequence = 0 ) and ( expiry_admitted_owner is null ) and ( expiry_admitted_version is null ) and ( expiry_admitted_at is null ) and ( expiry_last_disposition is null ) and ( expiry_last_not_invoked_reason is null ) and ( expiry_last_outcome_at is null ) and ( expiry_last_safe_code is null ) ) or ( ( expiry_admission_sequence > 0 ) and ( expiry_policy_id is not null ) and ( expiry_admitted_owner is not null ) and ( expiry_admitted_owner <> '00000000-0000-0000-0000-000000000000' :: uuid ) and ( expiry_admitted_version is not null ) and ( ( expiry_admitted_version >= 1 ) and ( expiry_admitted_version <= reservation_version ) ) and ( expiry_admitted_at is not null ) and ( expiry_admitted_at < expiry_deadline ) and ( ( expiry_last_disposition is null ) or ( ( expiry_last_disposition >= 0 ) and ( expiry_last_disposition <= 2 ) ) ) and ( ( expiry_last_not_invoked_reason is null ) or ( ( expiry_last_not_invoked_reason >= 0 ) and ( expiry_last_not_invoked_reason <= 2 ) ) ) and ( not ( ( expiry_last_disposition is not null ) and ( expiry_last_not_invoked_reason is not null ) ) ) and ( ( expiry_last_outcome_at is not null ) = ( ( expiry_last_disposition is not null ) or ( expiry_last_not_invoked_reason is not null ) ) ) and ( ( expiry_last_safe_code is null ) or ( ( expiry_last_disposition is not null ) and ( ( octet_length ( expiry_last_safe_code ) >= 1 ) and ( octet_length ( expiry_last_safe_code ) <= 128 ) ) ) ) ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 140 |
| Check | `outbox_expiry_policy_v3` | — | `( ( ( expiry_policy_id is null ) and ( expiry_policy_version is null ) and ( expiry_policy_fingerprint is null ) and ( expiry_configuration_revision is null ) and ( expiry_store_alias is null ) and ( expiry_contract_name is null ) and ( expiry_contract_version is null ) and ( expiry_window_micros is null ) and ( expiry_deadline is null ) and ( expiry_metadata_micros is null ) and ( expiry_metadata_deadline is null ) and ( expiry_recorded_at is null ) and ( expiry_payload_removed_at is null ) and ( expiry_admission_sequence = 0 ) and ( not expiry_confirmation_observed ) and ( not expiry_uncertainty_observed ) ) or ( ( expiry_policy_id is not null ) and ( expiry_policy_id ~ '^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$' :: text ) and ( expiry_policy_version is not null ) and ( expiry_policy_version > 0 ) and ( expiry_policy_fingerprint is not null ) and ( octet_length ( expiry_policy_fingerprint ) = 32 ) and ( expiry_configuration_revision is not null ) and ( ( octet_length ( expiry_configuration_revision ) >= 1 ) and ( octet_length ( expiry_configuration_revision ) <= 256 ) ) and ( expiry_store_alias is not null ) and ( expiry_store_alias ~ '^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$' :: text ) and ( expiry_contract_name is not null ) and ( ( octet_length ( expiry_contract_name ) >= 1 ) and ( octet_length ( expiry_contract_name ) <= 128 ) ) and ( expiry_contract_version is not null ) and ( expiry_contract_version > 0 ) and ( expiry_window_micros is not null ) and ( ( expiry_window_micros >= 1 ) and ( expiry_window_micros <= '3153600000000000' :: bigint ) ) and ( expiry_deadline is not null ) and ( expiry_deadline = ( created_at + ( ( expiry_window_micros ) :: double precision * '00:00:00.000001' :: interval ) ) ) and ( created_at >= '0001-01-01 00:00:00+00' :: timestamp with time zone ) and ( expiry_deadline <= '9999-12-31 23:59:59.999999+00' :: timestamp with time zone ) and ( ( ( expiry_metadata_micros is null ) and ( expiry_metadata_deadline is null ) ) or ( ( expiry_metadata_micros is not null ) and ( ( expiry_metadata_micros >= 1 ) and ( expiry_metadata_micros <= '3153600000000000' :: bigint ) ) and ( expiry_metadata_deadline is not null ) and ( expiry_metadata_deadline = ( expiry_deadline + ( ( expiry_metadata_micros ) :: double precision * '00:00:00.000001' :: interval ) ) ) and ( expiry_metadata_deadline <= '9999-12-31 23:59:59.999999+00' :: timestamp with time zone ) ) ) and ( purpose = 0 ) and ( ordinal = 1 ) and ( generation = 0 ) and ( target_subscription is null ) and ( processing_application is null ) and ( rejection_id is null ) and ( provenance is null ) and ( reply_endpoint is null ) and ( reply_to_message_id is null ) and ( not reply_expired ) and ( payload_retention_micros is null ) and ( payload_expires is null ) and ( ( expiry_recorded_at is null ) or ( ( expiry_recorded_at >= expiry_deadline ) and ( state = any ( array [ 2 , 4 ] ) ) ) ) and ( ( expiry_payload_removed_at is null ) or ( expiry_recorded_at is not null ) ) and ( ( state <> 1 ) or ( reserved_until <= expiry_deadline ) ) ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 141 |
| Check | `outbox_generation_check` | — | `( generation >= 0 )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 142 |
| Check | `outbox_ordinal_check` | — | `( ( ordinal >= 1 ) and ( ordinal <= 32 ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 143 |
| Check | `outbox_payload_retention_micros_check` | — | `( payload_retention_micros > 0 )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 144 |
| Check | `outbox_payload_v3` | — | `( ( ( expiry_policy_id is null ) and ( ( state = 2 ) or reply_expired or ( envelope is not null ) ) ) or ( ( expiry_policy_id is not null ) and ( ( envelope is null ) = ( expiry_payload_removed_at is not null ) ) ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 145 |
| Check | `outbox_provenance_check` | — | `( ( octet_length ( provenance ) >= 1 ) and ( octet_length ( provenance ) <= 32768 ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 146 |
| Check | `outbox_purpose_check` | — | `( ( purpose >= 0 ) and ( purpose <= 5 ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 147 |
| Check | `outbox_reservation_version_check` | — | `( reservation_version >= 0 )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 148 |
| Check | `outbox_route_alias_check` | — | `( route_alias ~ '^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$' :: text )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 149 |
| Check | `outbox_safe_code_check` | — | `( ( octet_length ( safe_code ) >= 1 ) and ( octet_length ( safe_code ) <= 128 ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 150 |
| Check | `outbox_state_v3` | — | `( ( ( state >= 0 ) and ( state <= 4 ) ) and ( ( state <> 4 ) or ( expiry_recorded_at is not null ) ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 151 |
| Check | `outbox_target_subscription_check` | — | `( target_subscription ~ '^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$' :: text )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 152 |
| Foreign key | `outbox_processing_application_processing_environment_subsc_fkey` | `"processing_application", "processing_environment", "subscription", "original_message_id"` | `"cis_messaging"."processing" ("application", "environment", "subscription", "message_id") MATCH simple ON DELETE set null ON UPDATE no action` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 389 |
| Foreign key | `outbox_rejection_id_fkey` | `"rejection_id"` | `"cis_messaging"."rejections" ("record_id") MATCH simple ON DELETE set null ON UPDATE no action` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 397 |
| Index | `outbox_admission` | `"application", "environment", "eligible_at", "record_id"` | `Partial · using btree (application , environment , eligible_at , record_id) where ( state = any ( array [ 0 , 1 ] ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 318 |
| Index | `outbox_backlog` | `"application", "environment", "created_at", "record_id"` | `Partial · using btree (application , environment , created_at , record_id) where ( ( state <> 2 ) and ( not reply_expired ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 325 |
| Index | `outbox_delivery_expiry_due` | `"application", "environment", "expiry_deadline", "record_id"` | `Partial · using btree (application , environment , expiry_deadline , record_id) where ( expiry_policy_id is not null )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 332 |
| Index | `outbox_delivery_expiry_metadata` | `"application", "environment", "expiry_metadata_deadline", "record_id"` | `Partial · using btree (application , environment , expiry_metadata_deadline , record_id) where ( ( expiry_policy_id is not null ) and ( expiry_metadata_deadline is not null ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 339 |
| Index | `outbox_delivery_expiry_open` | `"application", "environment", "expiry_deadline", "record_id"` | `Partial · using btree (application , environment , expiry_deadline , record_id) where ( ( expiry_policy_id is not null ) and ( ( expiry_recorded_at is null ) or ( envelope is not null ) ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 346 |
| Index | `outbox_handoff_identity` | `"processing_application", "processing_environment", "subscription", "original_message_id", "purpose", "generation", "ordinal"` | `Unique · Partial · using btree (processing_application , processing_environment , subscription , original_message_id , purpose , generation , ordinal) where ( processing_application is not null )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 353 |
| Index | `outbox_rejection_reply` | `"rejection_id"` | `Unique · Partial · using btree (rejection_id) where ( rejection_id is not null )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 360 |
| Primary key | `outbox_pkey` | `"record_id"` | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 271 |

### processing

[Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 160

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `application` | `text` | No | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 162 |
| `claim_xid` | `xid8` | No | `pg_current_xact_id ( )` | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 180 |
| `created_at` | `timestamp with time zone` | No | `clock_timestamp ( )` | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 184 |
| `delivery_horizon_micros` | `bigint` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 174 |
| `digest` | `bytea` | No | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 166 |
| `envelope` | `bytea` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 167 |
| `environment` | `text` | No | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 163 |
| `generation` | `integer` | No | `0` | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 177 |
| `handoff_id` | `uuid` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 181 |
| `message_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 165 |
| `operation_binding` | `text` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 169 |
| `ordinal` | `integer` | No | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 176 |
| `payload_expires` | `timestamp with time zone` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 175 |
| `payload_retention_micros` | `bigint` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 172 |
| `protection_expires` | `timestamp with time zone` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 186 |
| `protection_retention_micros` | `bigint` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 170 |
| `provenance` | `text` | No | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 168 |
| `record_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 161 |
| `redrive_horizon_micros` | `bigint` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 173 |
| `reply_id` | `uuid` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 182 |
| `safe_code` | `text` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 183 |
| `state` | `smallint` | No | `0` | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 178 |
| `subscription` | `text` | No | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 164 |
| `terminal_expires` | `timestamp with time zone` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 187 |
| `terminal_retention_micros` | `bigint` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 171 |
| `updated_at` | `timestamp with time zone` | No | `clock_timestamp ( )` | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 185 |
| `version` | `bigint` | No | `1` | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 179 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `processing_application_check` | — | `( ( ( char_length ( application ) >= 1 ) and ( char_length ( application ) <= 255 ) ) and ( octet_length ( application ) <= 1020 ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 188 |
| Check | `processing_check` | — | `( ( state <> 2 ) or ( handoff_id is not null ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 189 |
| Check | `processing_check1` | — | `( ( state <> 3 ) or ( handoff_id is not null ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 190 |
| Check | `processing_delivery_horizon_micros_check` | — | `( delivery_horizon_micros > 0 )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 191 |
| Check | `processing_digest_check` | — | `( octet_length ( digest ) = 32 )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 192 |
| Check | `processing_envelope_check` | — | `( ( octet_length ( envelope ) >= 1 ) and ( octet_length ( envelope ) <= 1064960 ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 193 |
| Check | `processing_environment_check` | — | `( ( ( char_length ( environment ) >= 1 ) and ( char_length ( environment ) <= 255 ) ) and ( octet_length ( environment ) <= 1020 ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 194 |
| Check | `processing_generation_check` | — | `( generation >= 0 )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 195 |
| Check | `processing_operation_binding_check` | — | `( ( octet_length ( operation_binding ) >= 1 ) and ( octet_length ( operation_binding ) <= 65536 ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 196 |
| Check | `processing_ordinal_check` | — | `( ( ordinal >= 1 ) and ( ordinal <= 32 ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 197 |
| Check | `processing_payload_retention_micros_check` | — | `( payload_retention_micros > 0 )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 198 |
| Check | `processing_protection_retention_micros_check` | — | `( protection_retention_micros > 0 )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 199 |
| Check | `processing_provenance_check` | — | `( ( octet_length ( provenance ) >= 1 ) and ( octet_length ( provenance ) <= 32768 ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 200 |
| Check | `processing_redrive_horizon_micros_check` | — | `( redrive_horizon_micros > 0 )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 201 |
| Check | `processing_safe_code_check` | — | `( ( octet_length ( safe_code ) >= 1 ) and ( octet_length ( safe_code ) <= 128 ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 202 |
| Check | `processing_state_check` | — | `( ( state >= 0 ) and ( state <= 3 ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 203 |
| Check | `processing_subscription_check` | — | `( subscription ~ '^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$' :: text )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 204 |
| Check | `processing_terminal_retention_micros_check` | — | `( terminal_retention_micros > 0 )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 205 |
| Check | `processing_version_check` | — | `( version > 0 )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 206 |
| Foreign key | `processing_handoff_id_fkey` | `"handoff_id"` | `"cis_messaging"."outbox" ("record_id") MATCH simple ON DELETE no action ON UPDATE no action` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 405 |
| Foreign key | `processing_reply_id_fkey` | `"reply_id"` | `"cis_messaging"."outbox" ("record_id") MATCH simple ON DELETE no action ON UPDATE no action` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 413 |
| Primary key | `processing_pkey` | `"application", "environment", "subscription", "message_id"` | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 279 |
| Unique | `processing_record_id_key` | `"record_id"` | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 287 |

### rejections

[Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 214

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `application` | `text` | No | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 216 |
| `created_at` | `timestamp with time zone` | No | `clock_timestamp ( )` | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 226 |
| `created_xid` | `xid8` | No | `pg_current_xact_id ( )` | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 224 |
| `digest` | `bytea` | No | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 220 |
| `environment` | `text` | No | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 217 |
| `handoff_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 222 |
| `message_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 219 |
| `provenance` | `text` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 221 |
| `record_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 215 |
| `reply_id` | `uuid` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 223 |
| `safe_code` | `text` | No | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 225 |
| `subscription` | `text` | No | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 218 |
| `terminal_expires` | `timestamp with time zone` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 227 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `rejections_application_check` | — | `( ( ( char_length ( application ) >= 1 ) and ( char_length ( application ) <= 255 ) ) and ( octet_length ( application ) <= 1020 ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 228 |
| Check | `rejections_digest_check` | — | `( octet_length ( digest ) = 32 )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 229 |
| Check | `rejections_environment_check` | — | `( ( ( char_length ( environment ) >= 1 ) and ( char_length ( environment ) <= 255 ) ) and ( octet_length ( environment ) <= 1020 ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 230 |
| Check | `rejections_provenance_check` | — | `( ( octet_length ( provenance ) >= 1 ) and ( octet_length ( provenance ) <= 32768 ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 231 |
| Check | `rejections_safe_code_check` | — | `( ( octet_length ( safe_code ) >= 1 ) and ( octet_length ( safe_code ) <= 128 ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 232 |
| Check | `rejections_subscription_check` | — | `( subscription ~ '^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$' :: text )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 233 |
| Foreign key | `rejections_handoff_id_fkey` | `"handoff_id"` | `"cis_messaging"."outbox" ("record_id") MATCH simple ON DELETE no action ON UPDATE no action` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 421 |
| Foreign key | `rejections_reply_id_fkey` | `"reply_id"` | `"cis_messaging"."outbox" ("record_id") MATCH simple ON DELETE no action ON UPDATE no action` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 429 |
| Primary key | `rejections_pkey` | `"record_id"` | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 295 |

### schema_version

[Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 241

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `singleton` | `boolean` | No | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 242 |
| `version` | `integer` | No | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 243 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `schema_version_singleton_check` | — | `singleton` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 244 |
| Check | `schema_version_v3` | — | `( version = 3 )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 245 |
| Primary key | `schema_version_pkey` | `"singleton"` | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 303 |

### storage_budget

[Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 253

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `application` | `text` | No | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 254 |
| `environment` | `text` | No | — | `"pg_catalog"."C"` | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 255 |
| `last_expiry_maintenance_at` | `timestamp with time zone` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 258 |
| `maximum_bytes` | `bigint` | Yes | — | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 256 |
| `retained_bytes` | `bigint` | No | `0` | — | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 257 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `storage_budget_application_check` | — | `( ( ( char_length ( application ) >= 1 ) and ( char_length ( application ) <= 255 ) ) and ( octet_length ( application ) <= 1020 ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 259 |
| Check | `storage_budget_check` | — | `( ( retained_bytes >= 0 ) and ( ( maximum_bytes is null ) or ( retained_bytes <= maximum_bytes ) ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 260 |
| Check | `storage_budget_environment_check` | — | `( ( ( char_length ( environment ) >= 1 ) and ( char_length ( environment ) <= 255 ) ) and ( octet_length ( environment ) <= 1020 ) )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 261 |
| Check | `storage_budget_maximum_bytes_check` | — | `( maximum_bytes > 0 )` | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 262 |
| Primary key | `storage_budget_pkey` | `"application", "environment"` | — | [Schema export](../../contracts/postgresql/messaging.schema-export.json) · SQL line 311 |

## Management v11

### configuration_adoption

[Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 91

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `body` | `bytea` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 93 |
| `digest` | `bytea` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 93 |
| `logical_bytes` | `bigint` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 94 |
| `observed_at` | `timestamptz` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 94 |
| `received_at` | `timestamptz` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 94 |
| `registration_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 92 |
| `sequence` | `bigint` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 93 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `configuration_adoption_digest_check` | `"digest"` | `octet_length ( digest ) = 32` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 93 |
| Check | `configuration_adoption_logical_bytes_check` | `"logical_bytes"` | `logical_bytes > 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 94 |
| Check | `configuration_adoption_sequence_check` | `"sequence"` | `sequence > 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 93 |
| Foreign key | `configuration_adoption_registration_id_fkey` | `"registration_id"` | `"cis_management"."configuration_session" ("registration_id") MATCH simple ON DELETE cascade ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 92 |
| Primary key | `configuration_adoption_pkey` | `"registration_id"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 92 |

### configuration_assignment

[Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 75

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `binding_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 76 |
| `default_release_id` | `uuid` | Yes | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 77 |
| `generation` | `bigint` | Yes | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 77 |
| `logical_bytes` | `bigint` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 78 |
| `revision` | `bigint` | No | `1` | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 76 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `configuration_assignment_check` | — | `( generation is null ) = ( default_release_id is null )` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 78 |
| Check | `configuration_assignment_generation_check` | `"generation"` | `generation > 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 77 |
| Check | `configuration_assignment_logical_bytes_check` | `"logical_bytes"` | `logical_bytes > 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 78 |
| Check | `configuration_assignment_revision_check` | `"revision"` | `revision > 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 76 |
| Foreign key | `configuration_assignment_binding_id_fkey` | `"binding_id"` | `"cis_management"."configuration_binding" ("binding_id") MATCH simple ON DELETE no action ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 76 |
| Foreign key | `configuration_assignment_default_release_id_fkey` | `"default_release_id"` | `"cis_management"."configuration_release" ("release_id") MATCH simple ON DELETE restrict ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 77 |
| Primary key | `configuration_assignment_pkey` | `"binding_id"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 76 |

### configuration_binding

[Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 51

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `application_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 52 |
| `binding_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 52 |
| `definition_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 53 |
| `enabled` | `boolean` | No | `true` | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 54 |
| `host_scope` | `text` | No | — | `"C"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 53 |
| `logical_bytes` | `bigint` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 54 |
| `manifest_managed` | `boolean` | No | `true` | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 98 |
| `predeployment_created` | `boolean` | No | `false` | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 99 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `configuration_binding_logical_bytes_check` | `"logical_bytes"` | `logical_bytes > 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 54 |
| Foreign key | `configuration_binding_application_id_fkey` | `"application_id"` | `"cis_management"."management_application" ("application_id") MATCH simple ON DELETE no action ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 52 |
| Foreign key | `configuration_binding_definition_id_fkey` | `"definition_id"` | `"cis_management"."configuration_definition" ("definition_id") MATCH simple ON DELETE no action ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 53 |
| Primary key | `configuration_binding_pkey` | `"binding_id"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 52 |
| Unique | `configuration_binding_application_id_definition_id_key` | `"application_id", "definition_id"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 54 |

### configuration_catalog

[Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 37

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `catalog_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 38 |
| `manifest_digest` | `text` | Yes | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 39 |
| `metadata_bytes` | `bigint` | No | `0` | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 42 |
| `pins_body` | `bytea` | Yes | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 41 |
| `quota_bytes` | `bigint` | Yes | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 40 |
| `retained_releases` | `integer` | Yes | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 41 |
| `revision` | `bigint` | No | `1` | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 39 |
| `singleton` | `boolean` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 38 |
| `used_bytes` | `bigint` | No | `0` | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 40 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `configuration_catalog_check` | — | `( manifest_digest is null ) = ( quota_bytes is null )` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 43 |
| Check | `configuration_catalog_check1` | — | `quota_bytes is null or used_bytes <= quota_bytes` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 43 |
| Check | `configuration_catalog_metadata_bytes_check` | `"metadata_bytes"` | `metadata_bytes >= 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 42 |
| Check | `configuration_catalog_quota_bytes_check` | `"quota_bytes"` | `quota_bytes > 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 40 |
| Check | `configuration_catalog_retained_releases_check` | `"retained_releases"` | `retained_releases >= 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 41 |
| Check | `configuration_catalog_revision_check` | `"revision"` | `revision > 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 39 |
| Check | `configuration_catalog_singleton_check` | `"singleton"` | `singleton` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 38 |
| Check | `configuration_catalog_used_bytes_check` | `"used_bytes"` | `used_bytes >= 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 40 |
| Primary key | `configuration_catalog_pkey` | `"singleton"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 38 |
| Unique | `configuration_catalog_catalog_id_key` | `"catalog_id"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 38 |

### configuration_cohort

[Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 83

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `application_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 84 |
| `cohort_id` | `text` | No | — | `"C"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 85 |
| `issuer` | `text` | No | — | `"C"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 84 |
| `logical_bytes` | `bigint` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 85 |
| `subject` | `text` | No | — | `"C"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 85 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `configuration_cohort_logical_bytes_check` | `"logical_bytes"` | `logical_bytes > 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 85 |
| Foreign key | `configuration_cohort_application_id_fkey` | `"application_id"` | `"cis_management"."management_application" ("application_id") MATCH simple ON DELETE no action ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 84 |
| Primary key | `configuration_cohort_pkey` | `"application_id", "issuer", "subject"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 86 |

### configuration_definition

[Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 45

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `configuration_id` | `text` | No | — | `"C"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 46 |
| `definition_body` | `bytea` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 47 |
| `definition_digest` | `bytea` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 48 |
| `definition_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 46 |
| `enabled` | `boolean` | No | `true` | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 49 |
| `logical_bytes` | `bigint` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 48 |
| `manifest_managed` | `boolean` | No | `true` | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 97 |
| `schema_version` | `bigint` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 47 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `configuration_definition_definition_digest_check` | `"definition_digest"` | `octet_length ( definition_digest ) = 32` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 48 |
| Check | `configuration_definition_logical_bytes_check` | `"logical_bytes"` | `logical_bytes > 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 48 |
| Check | `configuration_definition_schema_version_check` | `"schema_version"` | `schema_version > 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 47 |
| Primary key | `configuration_definition_pkey` | `"definition_id"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 46 |
| Unique | `configuration_definition_configuration_id_schema_version_key` | `"configuration_id", "schema_version"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 50 |

### configuration_override

[Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 79

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `binding_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 80 |
| `cohort_id` | `text` | No | — | `"C"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 80 |
| `logical_bytes` | `bigint` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 82 |
| `release_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 81 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `configuration_override_logical_bytes_check` | `"logical_bytes"` | `logical_bytes > 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 82 |
| Foreign key | `configuration_override_binding_id_fkey` | `"binding_id"` | `"cis_management"."configuration_assignment" ("binding_id") MATCH simple ON DELETE no action ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 80 |
| Foreign key | `configuration_override_release_id_fkey` | `"release_id"` | `"cis_management"."configuration_release" ("release_id") MATCH simple ON DELETE restrict ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 81 |
| Primary key | `configuration_override_pkey` | `"binding_id", "cohort_id"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 82 |

### configuration_publication

[Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 62

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `actor` | `text` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 65 |
| `created_at` | `timestamptz` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 65 |
| `logical_bytes` | `bigint` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 66 |
| `payload` | `bytea` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 64 |
| `publication_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 63 |
| `reason` | `text` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 65 |
| `sha256` | `text` | No | — | `"C"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 64 |
| `source_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 63 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `configuration_publication_logical_bytes_check` | `"logical_bytes"` | `logical_bytes > 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 66 |
| Check | `configuration_publication_sha256_check` | `"sha256"` | `length ( sha256 ) = 64` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 64 |
| Foreign key | `configuration_publication_source_id_fkey` | `"source_id"` | `"cis_management"."configuration_source" ("source_id") MATCH simple ON DELETE no action ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 63 |
| Index | `configuration_publication_source` | `"source_id", "publication_id"` | `using btree (source_id , publication_id)` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 67 |
| Primary key | `configuration_publication_pkey` | `"publication_id"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 63 |

### configuration_release

[Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 68

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `actor` | `text` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 72 |
| `application_publication_id` | `uuid` | Yes | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 71 |
| `binding_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 69 |
| `common_publication_id` | `uuid` | Yes | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 70 |
| `created_at` | `timestamptz` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 72 |
| `encoded_bytes` | `bigint` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 73 |
| `logical_bytes` | `bigint` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 73 |
| `pinned` | `boolean` | No | `false` | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 73 |
| `reason` | `text` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 72 |
| `release_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 69 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `configuration_release_encoded_bytes_check` | `"encoded_bytes"` | `encoded_bytes > 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 73 |
| Check | `configuration_release_logical_bytes_check` | `"logical_bytes"` | `logical_bytes > 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 73 |
| Foreign key | `configuration_release_application_publication_id_fkey` | `"application_publication_id"` | `"cis_management"."configuration_publication" ("publication_id") MATCH simple ON DELETE restrict ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 71 |
| Foreign key | `configuration_release_binding_id_fkey` | `"binding_id"` | `"cis_management"."configuration_binding" ("binding_id") MATCH simple ON DELETE no action ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 69 |
| Foreign key | `configuration_release_common_publication_id_fkey` | `"common_publication_id"` | `"cis_management"."configuration_publication" ("publication_id") MATCH simple ON DELETE restrict ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 70 |
| Index | `configuration_release_binding` | `"binding_id", "created_at", "release_id"` | `using btree (binding_id , created_at , release_id)` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 74 |
| Primary key | `configuration_release_pkey` | `"release_id"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 69 |

### configuration_session

[Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 87

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `application_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 89 |
| `catalog_revision` | `bigint` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 90 |
| `cohort_id` | `text` | Yes | — | `"C"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 89 |
| `logical_bytes` | `bigint` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 90 |
| `registration_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 88 |
| `supported_body` | `bytea` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 90 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `configuration_session_catalog_revision_check` | `"catalog_revision"` | `catalog_revision > 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 90 |
| Check | `configuration_session_logical_bytes_check` | `"logical_bytes"` | `logical_bytes > 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 90 |
| Foreign key | `configuration_session_application_id_fkey` | `"application_id"` | `"cis_management"."management_application" ("application_id") MATCH simple ON DELETE no action ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 89 |
| Foreign key | `configuration_session_registration_id_fkey` | `"registration_id"` | `"cis_management"."management_registration" ("registration_id") MATCH simple ON DELETE cascade ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 88 |
| Primary key | `configuration_session_pkey` | `"registration_id"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 88 |

### configuration_source

[Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 55

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `application_id` | `uuid` | Yes | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 57 |
| `binding_id` | `uuid` | Yes | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 58 |
| `definition_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 56 |
| `enabled` | `boolean` | No | `true` | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 59 |
| `environment` | `text` | No | — | `"C"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 57 |
| `logical_bytes` | `bigint` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 59 |
| `revision` | `bigint` | No | `1` | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 58 |
| `source_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 56 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `configuration_source_check` | — | `( application_id is null ) = ( binding_id is null )` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 60 |
| Check | `configuration_source_logical_bytes_check` | `"logical_bytes"` | `logical_bytes > 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 59 |
| Check | `configuration_source_revision_check` | `"revision"` | `revision > 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 58 |
| Foreign key | `configuration_source_application_id_fkey` | `"application_id"` | `"cis_management"."management_application" ("application_id") MATCH simple ON DELETE no action ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 57 |
| Foreign key | `configuration_source_binding_id_fkey` | `"binding_id"` | `"cis_management"."configuration_binding" ("binding_id") MATCH simple ON DELETE no action ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 58 |
| Foreign key | `configuration_source_definition_id_fkey` | `"definition_id"` | `"cis_management"."configuration_definition" ("definition_id") MATCH simple ON DELETE no action ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 56 |
| Index | `configuration_source_binding` | `"binding_id"` | `using btree (binding_id)` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 61 |
| Primary key | `configuration_source_pkey` | `"source_id"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 56 |
| Unique | `configuration_source_definition_id_environment_application__key` | `"definition_id", "environment", "application_id"` | `nulls not distinct` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 60 |

### management_application

[Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 13

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `application` | `text` | No | — | `"C"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 14 |
| `application_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 14 |
| `description` | `text` | Yes | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 15 |
| `display_name` | `text` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 15 |
| `environment` | `text` | No | — | `"C"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 14 |
| `metadata_revision` | `bigint` | No | `1` | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 15 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `management_application_metadata_revision_check` | `"metadata_revision"` | `metadata_revision > 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 15 |
| Primary key | `management_application_pkey` | `"application_id"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 14 |
| Unique | `management_application_application_environment_key` | `"application", "environment"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 16 |

### management_authority

[Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 27

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `authority_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 29 |
| `control_revision` | `text` | No | — | `"C"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 30 |
| `namespace_name` | `text` | No | — | `"C"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 28 |
| `recovery_epoch` | `bigint` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 30 |
| `recovery_hold` | `boolean` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 31 |
| `singleton` | `boolean` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 28 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `management_authority_authority_id_check` | `"authority_id"` | `authority_id <> '00000000-0000-0000-0000-000000000000' :: uuid` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 29 |
| Check | `management_authority_check` | — | `char_length ( namespace_name ) between 1 and 128` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 32 |
| Check | `management_authority_check1` | — | `char_length ( control_revision ) between 1 and 256` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 32 |
| Check | `management_authority_recovery_epoch_check` | `"recovery_epoch"` | `recovery_epoch > 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 30 |
| Check | `management_authority_singleton_check` | `"singleton"` | `singleton` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 28 |
| Primary key | `management_authority_pkey` | `"singleton"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 28 |

### management_capacity

[Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 8

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `application_count` | `integer` | No | `0` | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 9 |
| `inventory_bytes` | `bigint` | No | `0` | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 10 |
| `registration_count` | `integer` | No | `0` | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 10 |
| `singleton` | `boolean` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 9 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `management_capacity_check` | — | `application_count >= 0 and registration_count >= 0 and inventory_bytes >= 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 11 |
| Check | `management_capacity_singleton_check` | `"singleton"` | `singleton` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 9 |
| Primary key | `management_capacity_pkey` | `"singleton"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 9 |

### management_registration

[Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 17

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `application_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 18 |
| `application_version` | `text` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 20 |
| `closed_at` | `timestamptz` | Yes | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 25 |
| `instance_evidence` | `bytea` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 20 |
| `inventory_body` | `bytea` | Yes | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 24 |
| `inventory_bytes` | `bigint` | No | `0` | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 24 |
| `inventory_digest` | `bytea` | Yes | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 23 |
| `inventory_received_at` | `timestamptz` | Yes | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 25 |
| `inventory_sequence` | `bigint` | Yes | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 23 |
| `issuer` | `text` | No | — | `"C"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 19 |
| `observation_body` | `bytea` | Yes | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 22 |
| `observation_digest` | `bytea` | Yes | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 21 |
| `observation_received_at` | `timestamptz` | Yes | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 22 |
| `observation_sequence` | `bigint` | Yes | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 21 |
| `registered_at` | `timestamptz` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 20 |
| `registration_body` | `bytea` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 20 |
| `registration_digest` | `bytea` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 19 |
| `registration_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 18 |
| `subject` | `text` | No | — | `"C"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 19 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `management_registration_inventory_bytes_check` | `"inventory_bytes"` | `inventory_bytes >= 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 24 |
| Check | `management_registration_inventory_sequence_check` | `"inventory_sequence"` | `inventory_sequence > 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 23 |
| Check | `management_registration_observation_sequence_check` | `"observation_sequence"` | `observation_sequence > 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 21 |
| Foreign key | `management_registration_application_id_fkey` | `"application_id"` | `"cis_management"."management_application" ("application_id") MATCH simple ON DELETE no action ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 18 |
| Index | `management_registration_application` | `"application_id", "registration_id"` | `using btree (application_id , registration_id)` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 26 |
| Primary key | `management_registration_pkey` | `"registration_id"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 18 |

### management_schema_version

[Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 3

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `version` | `integer` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 3 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `management_schema_version_version_check` | — | `version = 11` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 247 |
| Primary key | `management_schema_version_pkey` | `"version"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 3 |

### rule_engine_counter

[Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 218

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `hit_count` | `bigint` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 222 |
| `reset_at` | `timestamptz` | Yes | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 223 |
| `ruleset_key` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 219 |
| `rule_id` | `text` | No | — | `"C"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 220 |
| `scope_epoch` | `bigint` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 221 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `rule_engine_counter_hit_count_check` | `"hit_count"` | `hit_count >= 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 222 |
| Check | `rule_engine_counter_scope_epoch_check` | `"scope_epoch"` | `scope_epoch >= 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 221 |
| Foreign key | `rule_engine_counter_ruleset_key_rule_id_fkey` | `"ruleset_key", "rule_id"` | `"cis_management"."rule_engine_identity" ("ruleset_key", "rule_id") MATCH simple ON DELETE no action ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 225 |
| Primary key | `rule_engine_counter_pkey` | `"ruleset_key", "rule_id"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 224 |

### rule_engine_counter_execution

[Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 226

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `accepted_at` | `timestamptz` | No | `clock_timestamp ( )` | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 230 |
| `execution_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 228 |
| `ruleset_key` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 227 |
| `scope_epoch` | `bigint` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 229 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `rule_engine_counter_execution_scope_epoch_check` | `"scope_epoch"` | `scope_epoch >= 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 229 |
| Foreign key | `rule_engine_counter_execution_ruleset_key_execution_id_fkey` | `"ruleset_key", "execution_id"` | `"cis_management"."rule_engine_execution" ("ruleset_key", "execution_id") MATCH simple ON DELETE no action ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 232 |
| Primary key | `rule_engine_counter_execution_pkey` | `"ruleset_key", "execution_id"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 231 |

### rule_engine_counter_reset

[Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 233

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `basis_revision` | `bigint` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 238 |
| `operation_key` | `text` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 235 |
| `operation_scope` | `text` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 234 |
| `outcomes` | `bytea` | Yes | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 239 |
| `reset_at` | `timestamptz` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 240 |
| `ruleset_key` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 236 |
| `selection` | `text` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 237 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `rule_engine_counter_reset_basis_revision_check` | `"basis_revision"` | `basis_revision > 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 238 |
| Check | `rule_engine_counter_reset_check` | — | `( selection = 'all' ) = ( outcomes is null )` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 242 |
| Check | `rule_engine_counter_reset_outcomes_check` | `"outcomes"` | `outcomes is null or octet_length ( outcomes ) between 1 and 65536` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 239 |
| Check | `rule_engine_counter_reset_selection_check` | `"selection"` | `selection in ( 'one' , 'selected' , 'all' )` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 237 |
| Foreign key | `rule_engine_counter_reset_ruleset_key_fkey` | `"ruleset_key"` | `"cis_management"."rule_engine_ruleset" ("ruleset_key") MATCH simple ON DELETE no action ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 236 |
| Primary key | `rule_engine_counter_reset_pkey` | `"operation_scope", "operation_key"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 241 |

### rule_engine_counter_scope

[Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 213

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `all_reset_at` | `timestamptz` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 216 |
| `all_reset_revision` | `bigint` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 217 |
| `reset_epoch` | `bigint` | No | `0` | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 215 |
| `ruleset_key` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 214 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `rule_engine_counter_scope_all_reset_revision_check` | `"all_reset_revision"` | `all_reset_revision > 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 217 |
| Check | `rule_engine_counter_scope_reset_epoch_check` | `"reset_epoch"` | `reset_epoch >= 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 215 |
| Foreign key | `rule_engine_counter_scope_ruleset_key_fkey` | `"ruleset_key"` | `"cis_management"."rule_engine_ruleset" ("ruleset_key") MATCH simple ON DELETE no action ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 214 |
| Primary key | `rule_engine_counter_scope_pkey` | `"ruleset_key"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 214 |

### rule_engine_deployed_version

[Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 137

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `first_assigned_at` | `timestamptz` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 140 |
| `ruleset_key` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 138 |
| `version_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 139 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Foreign key | `rule_engine_deployed_version_ruleset_key_version_id_fkey` | `"ruleset_key", "version_id"` | `"cis_management"."rule_engine_version" ("ruleset_key", "version_id") MATCH simple ON DELETE no action ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 142 |
| Primary key | `rule_engine_deployed_version_pkey` | `"ruleset_key", "version_id"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 141 |

### rule_engine_deployment_release

[Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 143

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `release_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 144 |
| `ruleset_key` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 145 |
| `version_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 146 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Foreign key | `rule_engine_deployment_release_release_id_fkey` | `"release_id"` | `"cis_management"."configuration_release" ("release_id") MATCH simple ON DELETE cascade ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 144 |
| Foreign key | `rule_engine_deployment_release_ruleset_key_version_id_fkey` | `"ruleset_key", "version_id"` | `"cis_management"."rule_engine_deployed_version" ("ruleset_key", "version_id") MATCH simple ON DELETE no action ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 148 |
| Primary key | `rule_engine_deployment_release_pkey` | `"release_id"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 144 |
| Unique | `rule_engine_deployment_release_ruleset_key_version_id_key` | `"ruleset_key", "version_id"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 147 |

### rule_engine_execution

[Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 169

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `application_build` | `text` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 176 |
| `correlation_id` | `text` | Yes | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 177 |
| `execution_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 171 |
| `finished_ticks` | `bigint` | Yes | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 179 |
| `instance_id` | `text` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 174 |
| `last_received_at` | `timestamptz` | No | `clock_timestamp ( )` | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 182 |
| `logical_bytes` | `bigint` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 183 |
| `producer_application` | `text` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 173 |
| `registration_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 175 |
| `returned_match_count` | `integer` | Yes | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 181 |
| `ruleset_key` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 170 |
| `started_ticks` | `bigint` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 178 |
| `terminal_status` | `text` | Yes | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 180 |
| `version_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 172 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `rule_engine_execution_check` | — | `( finished_ticks is null ) = ( terminal_status is null )` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 186 |
| Check | `rule_engine_execution_check1` | — | `( terminal_status is not distinct from 'Completed' ) = ( returned_match_count is not null )` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 187 |
| Check | `rule_engine_execution_logical_bytes_check` | `"logical_bytes"` | `logical_bytes > 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 183 |
| Check | `rule_engine_execution_returned_match_count_check` | `"returned_match_count"` | `returned_match_count between 0 and 48` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 181 |
| Check | `rule_engine_execution_started_ticks_check` | `"started_ticks"` | `started_ticks > 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 178 |
| Check | `rule_engine_execution_terminal_status_check` | `"terminal_status"` | `terminal_status in ( 'Completed' , 'Failed' , 'Cancelled' )` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 180 |
| Foreign key | `rule_engine_execution_ruleset_key_version_id_fkey` | `"ruleset_key", "version_id"` | `"cis_management"."rule_engine_deployed_version" ("ruleset_key", "version_id") MATCH simple ON DELETE no action ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 185 |
| Index | `rule_engine_execution_recency` | `"ruleset_key", "started_ticks", "execution_id"` | `using btree (ruleset_key , started_ticks desc , execution_id desc)` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 188 |
| Index | `rule_engine_execution_version` | `"ruleset_key", "version_id", "started_ticks", "execution_id"` | `using btree (ruleset_key , version_id , started_ticks desc , execution_id desc)` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 190 |
| Primary key | `rule_engine_execution_pkey` | `"ruleset_key", "execution_id"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 184 |

### rule_engine_execution_event

[Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 192

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `audit_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 196 |
| `body` | `bytea` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 198 |
| `causation_audit_id` | `uuid` | Yes | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 197 |
| `execution_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 194 |
| `phase` | `smallint` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 195 |
| `received_at` | `timestamptz` | No | `clock_timestamp ( )` | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 199 |
| `ruleset_key` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 193 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `rule_engine_execution_event_body_check` | `"body"` | `octet_length ( body ) between 1 and 131072` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 198 |
| Check | `rule_engine_execution_event_check` | — | `( phase = 0 ) = ( causation_audit_id is null )` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 202 |
| Check | `rule_engine_execution_event_phase_check` | `"phase"` | `phase in ( 0 , 1 )` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 195 |
| Foreign key | `rule_engine_execution_event_ruleset_key_execution_id_fkey` | `"ruleset_key", "execution_id"` | `"cis_management"."rule_engine_execution" ("ruleset_key", "execution_id") MATCH simple ON DELETE cascade ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 201 |
| Primary key | `rule_engine_execution_event_pkey` | `"ruleset_key", "execution_id", "phase"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 200 |
| Unique | `rule_engine_execution_event_audit_id_key` | `"audit_id"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 196 |

### rule_engine_execution_rejection

[Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 203

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `audit_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 204 |
| `payload_digest` | `bytea` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 205 |
| `received_at` | `timestamptz` | No | `clock_timestamp ( )` | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 207 |
| `safe_code` | `text` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 206 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `rule_engine_execution_rejection_payload_digest_check` | `"payload_digest"` | `octet_length ( payload_digest ) = 32` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 205 |
| Primary key | `rule_engine_execution_rejection_pkey` | `"audit_id", "payload_digest"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 208 |

### rule_engine_identity

[Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 129

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `counter_visible_from_revision` | `bigint` | No | `1` | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 211 |
| `ruleset_key` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 130 |
| `rule_id` | `text` | No | — | `"C"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 131 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `rule_engine_identity_counter_visible_from_revision_check` | `"counter_visible_from_revision"` | `counter_visible_from_revision > 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 212 |
| Foreign key | `rule_engine_identity_ruleset_key_fkey` | `"ruleset_key"` | `"cis_management"."rule_engine_ruleset" ("ruleset_key") MATCH simple ON DELETE no action ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 130 |
| Primary key | `rule_engine_identity_pkey` | `"ruleset_key", "rule_id"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 132 |

### rule_engine_release_history

[Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 151

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `release_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 152 |
| `ruleset_key` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 153 |
| `version_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 154 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Foreign key | `rule_engine_release_history_ruleset_key_version_id_fkey` | `"ruleset_key", "version_id"` | `"cis_management"."rule_engine_deployed_version" ("ruleset_key", "version_id") MATCH simple ON DELETE no action ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 155 |
| Primary key | `rule_engine_release_history_pkey` | `"release_id"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 152 |

### rule_engine_ruleset

[Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 102

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `active_schema_revision` | `text` | No | — | `"C"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 107 |
| `application_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 104 |
| `configuration_binding_id` | `uuid` | Yes | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 135 |
| `configuration_id` | `text` | No | — | `"C"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 106 |
| `deployment_requested_at` | `timestamptz` | Yes | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 164 |
| `deployment_requested_generation` | `bigint` | Yes | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 165 |
| `display_name` | `text` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 108 |
| `edit_revision` | `bigint` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 110 |
| `enabled` | `boolean` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 109 |
| `latest_version` | `uuid` | Yes | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 111 |
| `ruleset_id` | `text` | No | — | `"C"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 105 |
| `ruleset_key` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 103 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `rule_engine_ruleset_check` | — | `( deployment_requested_at is null ) = ( deployment_requested_generation is null )` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 166 |
| Check | `rule_engine_ruleset_deployment_requested_generation_check` | `"deployment_requested_generation"` | `deployment_requested_generation > 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 165 |
| Check | `rule_engine_ruleset_edit_revision_check` | `"edit_revision"` | `edit_revision > 0` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 110 |
| Foreign key | `rule_engine_ruleset_application_id_fkey` | `"application_id"` | `"cis_management"."management_application" ("application_id") MATCH simple ON DELETE no action ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 104 |
| Foreign key | `rule_engine_ruleset_configuration_binding_id_fkey` | `"configuration_binding_id"` | `"cis_management"."configuration_binding" ("binding_id") MATCH simple ON DELETE no action ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 136 |
| Primary key | `rule_engine_ruleset_pkey` | `"ruleset_key"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 103 |
| Unique | `rule_engine_ruleset_application_id_configuration_id_key` | `"application_id", "configuration_id"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 113 |
| Unique | `rule_engine_ruleset_application_id_ruleset_id_key` | `"application_id", "ruleset_id"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 112 |

### rule_engine_schema

[Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 114

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `definition` | `bytea` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 117 |
| `ruleset_key` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 115 |
| `schema_revision` | `text` | No | — | `"C"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 116 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `rule_engine_schema_definition_check` | `"definition"` | `octet_length ( definition ) between 1 and 131072` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 117 |
| Foreign key | `rule_engine_schema_ruleset_key_fkey` | `"ruleset_key"` | `"cis_management"."rule_engine_ruleset" ("ruleset_key") MATCH simple ON DELETE no action ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 115 |
| Primary key | `rule_engine_schema_pkey` | `"ruleset_key", "schema_revision"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 118 |

### rule_engine_version

[Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 119

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `definition` | `bytea` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 124 |
| `edit_revision` | `bigint` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 123 |
| `ruleset_key` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 120 |
| `saved_at` | `timestamptz` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 125 |
| `schema_revision` | `text` | No | — | `"C"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 122 |
| `version_id` | `uuid` | No | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 121 |
| `version_note` | `text` | Yes | — | — | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 162 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `rule_engine_version_definition_check` | `"definition"` | `octet_length ( definition ) between 1 and 131072` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 124 |
| Check | `rule_engine_version_edit_revision_check` | `"edit_revision"` | `edit_revision > 1` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 123 |
| Check | `rule_engine_version_version_note_check` | `"version_note"` | `octet_length ( version_note ) between 1 and 1024` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 163 |
| Foreign key | `rule_engine_version_ruleset_key_fkey` | `"ruleset_key"` | `"cis_management"."rule_engine_ruleset" ("ruleset_key") MATCH simple ON DELETE no action ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 120 |
| Foreign key | `rule_engine_version_ruleset_key_schema_revision_fkey` | `"ruleset_key", "schema_revision"` | `"cis_management"."rule_engine_schema" ("ruleset_key", "schema_revision") MATCH simple ON DELETE no action ON UPDATE no action` | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 128 |
| Primary key | `rule_engine_version_pkey` | `"ruleset_key", "version_id"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 126 |
| Unique | `rule_engine_version_ruleset_key_edit_revision_key` | `"ruleset_key", "edit_revision"` | — | [Schema export](../../contracts/postgresql/management.schema-export.json) · SQL line 127 |

## Management Portal sessions

### accounts

[SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 11

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `access_token` | `text` | Yes | — | — | Yes | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 17 |
| `expires_at` | `bigint` | Yes | — | — | — | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 18 |
| `id` | `uuid` | No | `gen_random_uuid ( )` | — | — | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 12 |
| `id_token` | `text` | Yes | — | — | Yes | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 20 |
| `provider` | `varchar ( 64 )` | No | — | — | — | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 14 |
| `providerAccountId` | `varchar ( 80 )` | No | — | — | — | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 16 |
| `refresh_token` | `text` | Yes | — | — | Yes | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 19 |
| `scope` | `varchar ( 2048 )` | Yes | — | — | — | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 21 |
| `session_state` | `varchar ( 512 )` | Yes | — | — | — | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 22 |
| `token_type` | `varchar ( 32 )` | Yes | — | — | Yes | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 23 |
| `type` | `varchar ( 16 )` | No | — | — | — | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 15 |
| `userId` | `uuid` | No | — | — | — | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 13 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `accounts_access_token_check` | `"access_token"` | `octet_length ( access_token ) <= 16384` | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 17 |
| Check | `accounts_id_token_check` | `"id_token"` | `id_token is null` | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 20 |
| Check | `accounts_provider_check` | `"provider"` | `provider = 'cis-management'` | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 14 |
| Check | `accounts_refresh_token_check` | `"refresh_token"` | `refresh_token is null` | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 19 |
| Check | `accounts_type_check` | `"type"` | `type = 'oauth'` | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 15 |
| Foreign key | `accounts_userId_fkey` | `"userId"` | `"public"."users" ("id") MATCH simple ON DELETE cascade ON UPDATE no action` | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 13 |
| Primary key | `accounts_pkey` | `"id"` | — | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 12 |
| Unique | `accounts_provider_providerAccountId_key` | `"provider", "providerAccountId"` | — | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 24 |

### portal_schema_version

[SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 1

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `version` | `integer` | No | — | — | — | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 1 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Check | `portal_schema_version_version_check` | `"version"` | `version = 1` | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 1 |
| Primary key | `portal_schema_version_pkey` | `"version"` | — | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 1 |

### sessions

[SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 26

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `expires` | `timestamptz` | No | — | — | — | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 29 |
| `id` | `uuid` | No | `gen_random_uuid ( )` | — | — | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 27 |
| `sessionToken` | `varchar ( 255 )` | No | — | — | Yes | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 30 |
| `userId` | `uuid` | No | — | — | — | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 28 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Foreign key | `sessions_userId_fkey` | `"userId"` | `"public"."users" ("id") MATCH simple ON DELETE cascade ON UPDATE no action` | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 28 |
| Index | `sessions_expiry` | `"expires"` | `using btree (expires)` | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 32 |
| Primary key | `sessions_pkey` | `"id"` | — | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 27 |
| Unique | `sessions_sessionToken_key` | `"sessionToken"` | — | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 30 |

### users

[SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 4

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `email` | `varchar ( 320 )` | Yes | — | — | — | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 7 |
| `emailVerified` | `timestamptz` | Yes | — | — | — | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 8 |
| `id` | `uuid` | No | `gen_random_uuid ( )` | — | — | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 5 |
| `image` | `text` | Yes | — | — | — | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 9 |
| `name` | `varchar ( 256 )` | Yes | — | — | — | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 6 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Primary key | `users_pkey` | `"id"` | — | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 5 |
| Unique | `users_email_key` | `"email"` | — | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 7 |

### verification_token

[SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 33

| Column | Type | Nullable | Default | Collation | Sensitive | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| `expires` | `timestamptz` | No | — | — | — | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 36 |
| `identifier` | `text` | No | — | — | — | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 34 |
| `token` | `text` | No | — | — | Yes | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 35 |

| Kind | Name | Columns | Definition / target | Evidence |
| --- | --- | --- | --- | --- |
| Primary key | `verification_token_pkey` | `"identifier", "token"` | — | [SQL source](../../implementations/typescript/applications/management-portal/sql/001-sessions.sql) · SQL line 37 |
