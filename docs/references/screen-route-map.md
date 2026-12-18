---
title: 'Screen Route Map'
type: reference
status: Draft
owner: Repository maintainers
cis:
  stable_id: 'cislib:reference:screen-route-map'
---

# Screen Route Map

## Portal URL forms

The generated table uses folder-segment placeholders. To open an application, use `/applications/<slug>?applicationId=<uuid>` or the legacy `/applications/<uuid>` path. The readable form requires the UUID query selector. When the legacy path includes the selector, its value must match the path UUID. [Application selector](../../implementations/typescript/applications/management-portal/src/page-input.ts)

The rule-engine page uses the optional `[[...rulePath]]` catch-all. It covers the base `/applications/<uuid>/rule-engines` path and supported nested paths such as `/applications/<uuid>/rule-engines/<ruleset-id>/versions`. For a readable application path, use `<slug>` in place of the path UUID and retain `?applicationId=<uuid>`.

<!-- cis:documentation-maintenance:v1 sha256=3c6019027f737d894508cace1b6868bbe2d10ef3db71724eb34e5b8482fe2d3d -->

## Observed implementation

Repository `cislib`. Semantic basis `0c842403b156f2a2671941997ba5d81d0591eddfbdb46b55500d5cdcda525ab8`.

| ID | Name | Status | Evidence |
| --- | --- | --- | --- |
| / | / | Draft | implementations/typescript/applications/management-portal/app/page.tsx |
| /api/auth/signin | /api/auth/signin | Draft | implementations/typescript/applications/management-portal/src/components/shared.tsx |
| /applications | /applications | Draft | implementations/typescript/applications/management-portal/app/applications/page.tsx |
| /applications/{applicationId} | /applications/{applicationId} | Draft | implementations/typescript/applications/management-portal/app/applications/[applicationId]/page.tsx |
| /applications/{applicationId}/capabilities | /applications/{applicationId}/capabilities | Draft | implementations/typescript/applications/management-portal/app/applications/[applicationId]/capabilities/page.tsx |
| /applications/{applicationId}/configuration | /applications/{applicationId}/configuration | Draft | implementations/typescript/applications/management-portal/app/applications/[applicationId]/configuration/page.tsx |
| /applications/{applicationId}/configuration/new | /applications/{applicationId}/configuration/new | Draft | implementations/typescript/applications/management-portal/app/applications/[applicationId]/configuration/new/page.tsx |
| /applications/{applicationId}/configuration/{configurationSlug} | /applications/{applicationId}/configuration/{configurationSlug} | Draft | implementations/typescript/applications/management-portal/app/applications/[applicationId]/configuration/[configurationSlug]/page.tsx |
| /applications/{applicationId}/configuration/{configurationSlug}/adoption | /applications/{applicationId}/configuration/{configurationSlug}/adoption | Draft | implementations/typescript/applications/management-portal/app/applications/[applicationId]/configuration/[configurationSlug]/adoption/page.tsx |
| /applications/{applicationId}/configuration/{configurationSlug}/assignment | /applications/{applicationId}/configuration/{configurationSlug}/assignment | Draft | implementations/typescript/applications/management-portal/app/applications/[applicationId]/configuration/[configurationSlug]/assignment/page.tsx |
| /applications/{applicationId}/configuration/{configurationSlug}/edit | /applications/{applicationId}/configuration/{configurationSlug}/edit | Draft | implementations/typescript/applications/management-portal/app/applications/[applicationId]/configuration/[configurationSlug]/edit/page.tsx |
| /applications/{applicationId}/configurations/{configurationId}/adoption | /applications/{applicationId}/configurations/{configurationId}/adoption | Draft | implementations/typescript/applications/management-portal/app/applications/[applicationId]/configurations/[configurationId]/adoption/page.tsx |
| /applications/{applicationId}/configurations/{configurationId}/assignment | /applications/{applicationId}/configurations/{configurationId}/assignment | Draft | implementations/typescript/applications/management-portal/app/applications/[applicationId]/configurations/[configurationId]/assignment/page.tsx |
| /applications/{applicationId}/configurations/{configurationId}/edit | /applications/{applicationId}/configurations/{configurationId}/edit | Draft | implementations/typescript/applications/management-portal/app/applications/[applicationId]/configurations/[configurationId]/edit/page.tsx |
| /applications/{applicationId}/instances | /applications/{applicationId}/instances | Draft | implementations/typescript/applications/management-portal/app/applications/[applicationId]/instances/page.tsx |
| /applications/{applicationId}/jobs | /applications/{applicationId}/jobs | Draft | implementations/typescript/applications/management-portal/app/applications/[applicationId]/jobs/page.tsx |
| /applications/{applicationId}/jobs/details | /applications/{applicationId}/jobs/details | Draft | implementations/typescript/applications/management-portal/app/applications/[applicationId]/jobs/details/page.tsx |
| /applications/{applicationId}/metadata | /applications/{applicationId}/metadata | Draft | implementations/typescript/applications/management-portal/app/applications/[applicationId]/metadata/page.tsx |
| /applications/{applicationId}/rule-engines/{[...rulePath}] | /applications/{applicationId}/rule-engines/{[...rulePath}] | Draft | implementations/typescript/applications/management-portal/app/applications/[applicationId]/rule-engines/[[...rulePath]]/page.tsx |

<!-- cis:documentation-maintenance:end -->
