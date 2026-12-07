---
title: "cislib CIS documentation"
type: navigation
status: Active
owner: Repository maintainer
review_cadence: on change
cis:
  stable_id: cislib:docs:root
---

# CIS documentation

This is the selected root for new CIS artifacts. Existing project documents remain authoritative until explicitly reconciled.

Import installs CIS runtime configuration, scoped guidance and test bindings where a supported harness was detected. Existing profiles are preserved. Validate inferred commands before use; security scanner bindings, additional specifications, standards and capability packs remain explicit follow-up work.

## PostgreSQL schema references

- [Entity relationships](references/postgresql-erd.md) maps tables and foreign keys for the five verified PostgreSQL profiles.
- [Data dictionary](references/postgresql-data-dictionary.md) records columns and constraints from the same source basis.
- [Reference index](references/README.md) lists the observed implementation references.

The [schema bindings](../.cis/schema-targets.json) select Operations v2, Coordination v1, Messaging v3, Management v11, and the Management Portal session store. Operations and Messaging use the packaged install and offline migrations. Coordination uses its packaged installation. Management uses the ordered SQL from the current `InstallAsync` fresh-install path. The Portal binding reads its session SQL directly. All five profiles were verified with disposable PostgreSQL 18.7.

CIS reports partial repository-wide schema coverage because the separate online profiles and migration coordination have additional objects, including row-security policies that its PostgreSQL parser cannot model. The Draft schema references document the five verified profiles above.

After changing a bound source, replay the selected profile before updating its export. For the packaged profiles, use the schema and test values in `contracts/postgresql/*-target.json` and capture the deployed DDL with `pg_dump --schema-only --no-owner --no-acl --no-comments --schema=<name>`. Preserve definition order and omit dump transport settings. Compute the export `sourceDigests` as SHA-256 of UTF-8 input text with LF line endings.

Inspect the bound profiles with `cis references discover --repo . --format json` when updating the Draft schema references. To maintain the other observed references, preview with `cis docs refresh --repo . --dry-run --format agent`. Review the proposed paths and apply the preview with `--yes --plan-hash`.
