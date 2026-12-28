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

- [Entity relationships](references/erd.md) maps tables and foreign keys for the bound PostgreSQL targets.
- [Data dictionary](references/data-dictionary.md) records columns and constraints from the same source basis.
- [Reference index](references/README.md) lists the generated references and their ownership.

The [schema bindings](../.cis/schema-targets.json) select fresh installations for Operations v1, Coordination v1, Messaging v2, Management v15 (including Scheduler), and the Management Portal session store. Operations, Coordination, and Messaging use source-bound exports from disposable PostgreSQL. Management uses the ordered SQL from the current fresh-install C# path. The Portal binding reads its session SQL directly. All five targets were checked against disposable PostgreSQL 18.7 installations.

When a guarded installer changes, replay it on disposable PostgreSQL using its declared schema and the values in `contracts/postgresql/*-target.json`. Capture that schema with `pg_dump --schema-only --no-owner --no-acl --no-comments --schema=<name>`. Keep the DDL in dump order and omit the dump header, footer, and transport settings. For Management, extract the ordered declarative batches from the current `InstallAsync` fresh-install path. Update the export's `sourceDigests` for every bound input using SHA-256 of UTF-8 text with LF line endings.

Preview reference changes with `cis docs refresh --repo . --dry-run --format agent` from the repository root. Review the paths and use the returned plan hash with `--yes --plan-hash` to apply the preview.
