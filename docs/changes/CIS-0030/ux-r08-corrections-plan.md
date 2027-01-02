---
title: "R08 manual-review corrections"
type: delivery-plan
status: draft
change_id: CIS-0030
cis:
  stable_id: cislib:change:cis-0030:ux-r08-corrections-plan
---

# R08 manual-review corrections

The user's 26 November follow-up requests repairs to the existing desktop
backoffice screens: useful session duration, resizing, description below title,
metadata confirmation/Back navigation, Configuration modification dates,
Shared JSON copied into a new application override, an editable application
draft, and understandable publication/release language. These direct requested
repairs use the approved R08 direction. A materially different workflow or new
design still requires the user's screenshot checkpoint.

Three coherent owners include their implementation, focused tests, documentation
and independent review:

1. Session lifetime: observe sanitized expiry/rejection facts; distinguish the
   host lease, code admission, token expiry and portal session. Repair the actual
   cause without accepting expired credentials, storing refresh credentials or
   relaxing native authorization. The isolated manual token/session profile may
   match its finite host lease; production expiry remains explicit.
2. Application inspection and metadata: contain table overflow at narrower
   desktop widths, show description immediately below the title, and use the
   canonical exact application route for Back and a newly confirmed known
   metadata commit. Retain unknown/conflict recovery and dirty cancellation.
3. Configuration authoring: separate local draft editing from effect admission;
   retained originals still prevent a new effect. Copy exact authorized,
   default-assigned Shared publication bytes once for a new override, preserving
   dirty drafts, current session/tuple/ref ownership and independent Shared
   ContentRead. Report copy unavailability explicitly. Add an optional precise
   modification timestamp from the selected default-assigned JSON publication,
   independently authorized as metadata; never infer latest history or assignment
   time. Use plain publication/release explanations while preserving their
   separate native originals, effects and explicit assignment.

The controller transfers eleven unused hours/twelve attempts from unstarted
WORK-110: session 2h/2, application 3h/4, Configuration 6h/6. WORK-110 retains
1h/1. The shared 120h/128 attempts, 3h/3 restoration reserve, physical 6 GiB
ceiling/64 MiB reserve and Docker allowance remain unchanged. All actors and
already-performed intake share these totals; historical costs are retained.
Existing live review stays separately owned until a controlled replacement is
needed. No build overwrites its loaded output. Native commands remain serialized.

Use the existing unit/provider/browser fixtures and pinned SDK/Node. Focus on
session expiry evidence, resize measurements, exact metadata return/dirty Back,
read-only grants versus editable drafts, pending-original write blocking,
exact-token Shared copying and source-specific timestamp authorization. Preserve
the unresolved intermittent Windows Node exits and original rollout/adoption
acceptance. No new package, migration without demonstrated need, scheduler,
framework, test harness, qualification campaign, push, merge or release.

The follow-up request for better synthetic data uses the existing manual-only
fixture: Country Services and Billing Worker, readable descriptions and regional
instance names, separate version reports, a closed registration and an unreported
canary, plus native Shared-only, Application-only and Shared + Application
Configuration examples. Operator A edits both applications; Operator B has
read-only Billing access, including only its exact assigned release reference.
Temporary seed authority is removed before the chooser opens. Inventory is
reported data, not a Scheduler implementation or invented execution history.

Two unused hours move to WORK-186, one from WORK-188 and one from WORK-187,
for the data, observed sign-out repair and finite manual review lease:
session/manual review 4h/2, application 2h/4,
Configuration 5h/6. The correction pool remains 11h/12 attempts and all shared
limits/reserves remain unchanged. WORK-186 source accounting includes this
follow-up intake, data work and independent review; actual native costs are
retained separately. The bounded live lease remains InProgress until cleanup.

The later sign-out check identified a real protected-state/navigation race. Its
minimal correction captures the selected auth destination before local state
clear, preserving the actual Auth.js CSRF form and native revocation. The final
distribution above covers all actors working on the newly observed defect;
WORK-186 source accounting is two hours and two logical attempts, plus separately
retained native wall time and the reserved finite live lease.

