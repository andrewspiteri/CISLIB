# Native quality checks

From `implementations/csharp`, collect coverage using the ordinary solution:

```powershell
dotnet test CisLib.slnx -c Release --settings verification/coverage/shipping.runsettings --collect "Code Coverage" --filter "TestCategory!=PerformanceObservation&TestCategory!=ExtendedStress"
```

The collector includes Core, the packaged Type Manager build helper and real
child processes, without source/function exclusions. Read its native Cobertura
reports against the accepted 95% line and 90% branch requirements. Collection
does not enforce those thresholds or establish full release readiness. Keep OS
lane results separate; performance/stress verification remains a separate
ordinary test selection.

Native CompatibilityTests exercise the retained unpublished development
baselines. The pinned `dotnet apicompat` command remains available for exact
accepted baseline/candidate assemblies; no published consumer version is
invented by this cleanup.

Restore the pinned tools from `implementations/csharp`:

```powershell
dotnet tool restore --configfile eng/Tools.NuGet.config
```

Run Stryker from the product project directory. Set the process-local
`CisMutationTesting` environment variable to `true` for these invocations, then
restore its previous value. This selects serialized MSTest execution while
keeping ordinary IDE and `dotnet test` runs unchanged.

```powershell
# From implementations/csharp/src/CIS.Core:
dotnet stryker --config-file ../../verification/mutation/core-release-config.json --skip-version-check

# From implementations/csharp/eng/CIS.TypeManager.Build:
dotnet stryker --config-file ../../verification/mutation/build-helper-config.json --skip-version-check
```

The Core release, build helper and both atomic profiles stop on a failed initial
test run. Resolve those failures before interpreting any score. The mutation
build of the integration project embeds its existing
[service fixture settings](../../tests/CIS.Core.IntegrationTests/Infrastructure/integration.runsettings).
Its test assembly initializer sets just the fixture application and environment
in the test process. Direct VSTest execution, including Stryker, otherwise
misses the project-level RunSettingsFilePath. No production identity or
project-wide default changes. Keep the fixture build separate from ordinary
test and package outputs.

Both configurations use the retained native test projects, VSTest, Complete
mutation level and a 90% break threshold. Core selects Unit, Integration,
Architecture and Business tests; performance observations and extended stress
runs remain ordinary test obligations. The helper selects the direct
`WriteTypeInventoryTests` in ArchitectureTests. No generated test project,
source snapshot, producer receipt or campaign runner is required.

Core's transport tests start real child processes. A small integration fixture
stages the parent-loaded instrumented Core and actual active-mutant selector
into those child outputs. Coverage analysis is disabled so Stryker runs the
selected tests for every mutant, including child-only behavior. This adapter
does not establish that every child path or release mutation obligation passed.

Review the native JSON/HTML results. The accepted release measure remains
`Killed / (Killed + Survived + NoCoverage + Timeout) >= 90%`; timeouts do not
receive kill credit. Review compiler rollbacks, noncompiling/ignored mutants
and untested child paths explicitly. Stryker's displayed score alone does not
establish this stricter release claim. Keep unresolved product failures visible.

For the [atomic PostgreSQL contract](atomic-operation-config.json) use the
same pinned tools and run the following from `implementations/csharp/src/CIS.Core`.
This selection checks v1 and v2 deployment bounds, group and final proof phases,
SQL expansion, registration and the native refusal map with `PostgreSqlAtomicContractTests`. The real database
tests independently check execution, rollback and concurrency.

```powershell
$previous = $env:CisMutationTesting
try {
    $env:CisMutationTesting = 'true'
    dotnet stryker --config-file ../../verification/mutation/atomic-operation-config.json --skip-version-check
} finally {
    $env:CisMutationTesting = $previous
}
```

For the [intent classifier](atomic-classification-config.json), use the same
project directory and environment in an isolated worktree. This profile runs
the native PostgreSQL fixtures for each mutation of
`PostgreSqlAtomicOperation.Classification.cs`. Docker and the integration
test prerequisites must be available. The filter selects original intent,
authority changes, stored evidence, capacity, cleanup and the lookup timer.

Stryker 4.16 can replace the bare cancellation rethrow with an empty statement.
That replacement gives the async method a path without a return value
(CS0161). Safe mode then rolls back **all** its mutations, writes a report
with no score and exits successfully. Check the report even on exit code zero.

For this bounded diagnostic only, add the following temporary comment
immediately before the single `throw;` in the classifier's cancellation catch.

```csharp
// Stryker disable once Statement : Removing the required rethrow yields CS0161 and drops the entire method.
```

Run `dotnet stryker --config-file ../../verification/mutation/atomic-classification-config.json --skip-version-check`.
Confirm exactly one ignored statement with that reason, a positive number
of tested mutants and a clean baseline. Record the compiler rollbacks and
the stricter score above. Remove just that comment and verify the source
matches the original before rebuilding. This workaround leaves the
cancellation checks, outcome assignment and rethrow in place during each
test. The release configuration and packaged source have no such directive.
Keep this diagnostic separate from deployment tests and whole Core.

The projects list a conditional target framework so Buildalyzer can select
the .NET SDK before evaluating `Directory.Build.props`. Keep that hint aligned
with the shared target when upgrading. Run Stryker separately from builds
and package checks. Project discovery can clear Release outputs, and
Stryker stages instrumented assemblies in test directories. Rebuild the
ordinary projects before using `--no-build` for packaging or tests.
See [CIS-0034 verification](../../../../docs/changes/CIS-0034/verification.md)
for the scope, scores and outstanding release checks.

The focused [RestClient mapping configuration](rest-client-mapping.json) selects
the entire `RestClient/Extensions/RestResponseMapping.cs`, the existing REST unit
tests and the same 90% break threshold. From the Core project directory use
`dotnet stryker --config-file ../../verification/mutation/rest-client-mapping.json --skip-version-check`.
Its actual observations, remaining survivors and normal-build restoration are
recorded in [CIS-0010 verification](../../../../docs/changes/CIS-0010/verification.md).
This component check does not replace whole-library release mutation or coverage.

These are native routes for future scoped execution. Cleanup did not run a
whole-library mutation campaign or qualify either supported release lane.
See [Stryker configuration](https://stryker-mutator.io/docs/stryker-net/configuration/)
for the native options.
