# Native C# tests

The ordinary [CisLib.slnx](../CisLib.slnx) contains the five Core MSTest/VSTest
families, native Security tests, CountryData unit examples and shared test
support. Use the same projects in the IDE or through `dotnet test`; no
preparation checkpoint, package campaign or custom runner is required.

Package and process fixtures set `DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=0` in their
child environments. Keep this setting when adding a launcher, especially when
`DOTNET_CLI_HOME` points to a new temporary directory. Use
`ProcessRunner.RunAsync` or apply `ProcessRunner.ProtectToolPath` to the final
`ProcessStartInfo` before starting a direct test process. Set the same variable
in the invoking shell before the first SDK command in a fresh test session.
In Bash use `export DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=0` before invoking the SDK.
Leave user and machine settings alone.

Keep executable fixture projects, including Messaging's `CrashHost`, in the
solution's Fixtures folder as well as their parent project's build references.
Visual Studio schedules loaded solution projects before the parent copies their
configuration-specific executable files. The copy checks require the fixture's
DLL, runtime configuration and dependency manifest; retain those checks.

| Project | Retained purpose |
| --- | --- |
| UnitTests | Core module behavior, bounds, ownership, errors and deterministic concurrency |
| IntegrationTests | Real consumers, streams, files, process/transport boundaries and lifecycle |
| ArchitectureTests | Actual shipping dependency/API/ownership boundaries and Type Manager MSBuild task regressions |
| CompatibilityTests | Accepted development API/configuration/wire behavior and frozen source/binary consumers; no released baseline is invented |
| BusinessCases | Meaningful application/developer/operator stories |
| Security.IntegrationTests | Native certificate, transport and identity boundaries |
| CountryData.UnitTests | Example consumer unit tests reusing CommonTesting |
| TestSupport | Deterministic clocks, signals, owned temporary directories and bounded child execution with drained output/cleanup |

Run from `implementations/csharp`, with SDK **10.0.401** and both selected
**.NET/ASP.NET Core 10.0.12** shared frameworks installed. Keep the runtime pin and
disabled roll-forward; installing only a newer patch does not satisfy it.

```powershell
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = '0'
dotnet restore CisLib.slnx --locked-mode
dotnet build CisLib.slnx -c Release --no-restore
```

## Fast regression

This selection uses no Docker or Node, including discovery and assembly cleanup.
It also excludes performance observations and extended stress tests:

```powershell
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = '0'
dotnet test CisLib.slnx -c Release --no-build --no-restore --filter "TestCategory!=RequiresDocker&TestCategory!=RequiresNode&TestCategory!=RequiresHostedRunner&TestCategory!=PerformanceObservation&TestCategory!=ExtendedStress"
```

The whole-solution command includes Compatibility, so its ApiCompat tool and
8.0.31 tool-host prerequisite below still apply. HTTP, file, scripted consumer and
passive package tests remain available without Docker. An unfiltered run or IDE
Run All also selects service, native Node, performance and extended stress cases.

## Logging intake benchmarks

From `implementations/csharp`, use the standalone BenchmarkDotNet project with
the pinned SDK and runtime. It uses the public `CIS.Core` APIs and has its own
locked dependency set.

```powershell
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = '0'
dotnet restore tests/CIS.Core.Benchmarks/CIS.Core.Benchmarks.csproj --locked-mode
dotnet run --project tests/CIS.Core.Benchmarks/CIS.Core.Benchmarks.csproj -c Release --no-restore -- --filter '*Logging*' --job Short --artifacts ../../.artifacts/benchmarks/logging
```

Use `--job Dry` to verify setup and cleanup. The filtered cases time disabled
calls individually. Enabled cases time 128 calls from one producer against the
default 1,024-slot ring. Unsaturated batches start empty and flush after timing.
Saturated batches hold the incoming worker at a known event and verify one
eviction per measured call. They cover prebuilt and lazy events, interpolation,
long Unicode input, critical severity and structured `ILogger` with one scope
per batch.

Reports include per-call mean time and managed process allocations. Enabled
samples are batch timings normalized per call. Their distribution describes
batch averages. The timing ends when the caller returns. Flush and the
saturation gate run outside that interval. In the unsaturated case, background
allocations can overlap the benchmark's allocation sample.

## Metrics recording benchmarks

Run the standalone Metrics benchmark executable from `implementations/csharp`.
It uses the same BenchmarkDotNet runner and its own locked dependency set for
the optional OpenTelemetry integration.

```powershell
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = '0'
dotnet restore tests/CIS.Metrics.Benchmarks/CIS.Metrics.Benchmarks.csproj --locked-mode
dotnet run --project tests/CIS.Metrics.Benchmarks/CIS.Metrics.Benchmarks.csproj -c Release --no-restore -- --filter '*MetricsRecordingBenchmarks*' --job Short --artifacts ../../.artifacts/benchmarks/metrics
```

The cases measure counter additions, histogram recordings and timer start and
dispose. They compare zero, one and three reused dimensions with three
dimensions constructed on each call. Every instrument and series is prepared
before timing. The numeric histogram uses bounds of 1, 4, 16 and 64. The five
collection modes use the inert facade, a CIS meter with
no listener, a no-op `MeterListener`, an active OpenTelemetry collector, or the
same collector under continuous uncached loopback scrapes. Setup verifies that
the listener receives the expected values and labels and that the collector
exports each warmed series. The scrape case checks for HTTP request overlap
across the benchmark workload and joins the client before stopping the host.

Each sample times a batch of 16,384 calls from one producer. BenchmarkDotNet
normalizes the batch times per call. Managed allocations cover the benchmark
process, including the loopback scrape workload when active.

Run the optimization comparisons with the same project.

```powershell
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = '0'
dotnet run --project tests/CIS.Metrics.Benchmarks/CIS.Metrics.Benchmarks.csproj -c Release --no-restore -- --filter '*Metrics*OptimizationBenchmarks*' --job Short --launchCount 2 --warmupCount 10 --iterationCount 16 --outliers DontRemove --artifacts ../../.artifacts/benchmarks/metrics/optimization
```

The label comparison reuses zero or three fixed labels. It compares the public
CIS call with a tag array prepared once for the exact same native instrument.
Setup verifies that both paths increment the same counter series and update the
same histogram series and buckets. The timer comparison measures a scope with
fixed labels, the current timer scope, and manual monotonic timing followed by
one `Record`. Fixed labels are known at start. The manual path assumes one
caller owns completion. Both comparisons use an idle collector and continuous
scrapes, and the timer comparison also covers disabled metrics.

## Native Management fetch integration

`RequiresNode` includes actual default-fetch HTTPS body disconnect, deadline and
caller-cancellation cases without Docker, plus portal host cases that also
require their declared services. First build the
[TypeScript workspace](../../typescript/README.md) using its pinned Node
24.16.0/npm 11.12.1 setup. Then select the existing integration project with
`--filter "TestCategory=RequiresNode"`. `CIS_TEST_NODE_EXECUTABLE` may explicitly
select that native Node executable; otherwise it must be on PATH. Missing Node or
unbuilt packages fail the selected test.

Portal host cases additionally require the production portal build and the
selected Microsoft Edge browser. Run `npm run build:portal` after the portable
workspace build; it prepares the pinned Next response-close correction and
production `.next` output. The version workflow uses a headed Edge window with
its actual size, so Linux needs Xvfb, `xvfb-run` and `xauth`. The existing service
CI job verifies the Ubuntu runner's supplied browser/display tools, builds the
portal with its selected npm CLI, and runs the service selection under Xvfb.
Missing prerequisites fail explicitly; a type check or portable SDK build is
not portal startup preparation.

## PostgreSQL and RabbitMQ integration

Selected external-service tests provision their own isolated services through
Testcontainers. Install a reachable local rootful Linux Docker engine, or Docker
Desktop in Linux-container mode on Windows. Default test execution creates new
owned services; it does not read an ambient developer database or require manual
provisioning, connection files or setup credentials. Unsupported Docker, image
pull and authenticated-readiness failures fail selected tests clearly.

```powershell
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = '0'
dotnet test tests/CIS.Core.IntegrationTests/CIS.Core.IntegrationTests.csproj -c Release --no-build --no-restore --settings tests/CIS.Core.IntegrationTests/service-tests.runsettings --filter "TestCategory=RequiresDocker&TestCategory!=PerformanceObservation&TestCategory!=ExtendedStress" --logger "trx;LogFileName=service-tests.trx" --results-directory ../../.artifacts/testcontainers/service-results
$serviceExit = $LASTEXITCODE
dotnet run --file eng/VerifyServiceTestReport.cs --artifacts-path ../../.artifacts/testcontainers/service-guard -- ../../.artifacts/testcontainers/service-results/service-tests.trx $serviceExit
```

The native run settings reject an empty selection, inconclusive cases and cleanup
warnings. The small BCL result check also requires a successful native exit/run
summary, a nonzero selection and every selected result Passed; skipped results
and inconsistent counters fail. It reads at most 16 MiB of native TRX and prints
counts and elapsed time. It does not run tests, provision services or certify
release readiness. In Bash, capture `$?` immediately after `dotnet test` and pass
that value to the same check.

The integration project's ordinary identity-only launch profile supplies its
known test application/environment before the host captures identity, in both
CLI and IDE runs. It starts no services and preserves ordinary empty-filter and
long-test behavior. The explicitly selected service profile adds the CI timeout,
empty-selection and cleanup gates. Neither profile contains credentials or
external endpoints; production unknown-identity guards remain unchanged.

For PostgreSQL-only work, exclude tests that also need RabbitMQ:

```powershell
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = '0'
dotnet test tests/CIS.Core.IntegrationTests/CIS.Core.IntegrationTests.csproj -c Release --no-build --no-restore --settings tests/CIS.Core.IntegrationTests/service-tests.runsettings --filter "TestCategory=RequiresDocker&TestCategory=PostgreSql&TestCategory!=RabbitMq&TestCategory!=PerformanceObservation&TestCategory!=ExtendedStress" --logger "trx;LogFileName=postgresql-tests.trx"
```

Categories describe actual dependencies. Combined delivery, host, RPC, process and
actual packaged-RPC cases carry both service categories. Synthetic Metrics and
the public-helper/passive Messaging package cases stay Docker-free. Keep the
existing `DoNotParallelize` restrictions; parallel service execution is not a goal.

### Ownership and real-provider guarantees

Services start lazily in the integration assembly and can be shared within one
test run. Each case retains independent PostgreSQL schemas and broker namespaces.
Restart/interruption cases own a dedicated or otherwise exclusive service and
keep its data through the interruption. The bound is one shared PostgreSQL, one shared RabbitMQ,
at most one additional dedicated service and one Resource Reaper. Cross-run reuse
is disabled. Startup/failure/disposal joins actual owned operations and clients;
an elapsed timeout alone does not establish cleanup.

RabbitMQ live-client recovery uses a real application stop/start, preserving the
Erlang VM, container network and original assigned endpoint. A separate full
container restart verifies retained persistent unacknowledged work with a fresh
transport at the current inspected endpoint. The observed Docker Desktop engine
reassigns random ports even on atomic container restart; that cannot prove live
recovery at the old endpoint. The fixtures never retarget a live transport or pin
a fixed host port. These observations have distinct evidence boundaries.

Docker chooses resource names and mapped host ports. Typed parent ownership binds
the discovered endpoint to this run's container. The selected PostgreSQL profile
requires loopback; non-loopback profiles fail rather than silently using plaintext
or an arbitrary existing database. Broader remote-Docker profiles are unqualified.
Service containers use 512 MiB/2 CPU caps and finite process, connection and log
limits. Ryuk stays enabled at the SDK's pinned image with privileged mode disabled;
its actual supported controls and observations remain distinct from service caps.

The selected images are PostgreSQL **18.7** and RabbitMQ **4.4.1**, pinned by
immutable digest in the test infrastructure. Reset the PostgreSQL module's
non-durable test defaults and assert `fsync`, `full_page_writes` and `synchronous_commit` are
all `on` through an authenticated client. Keep ordinary logged tables, independent
connections and the product's real installers. RabbitMQ retains TLS hostname and
custom-root validation, fresh restricted principals/vhost, production topology,
quorum queues, confirms, mandatory returns, manual acknowledgements and redelivery.
A successful confirm is separate from consumer processing.

Parents own containers and short-lived private child handoffs. RPC children and
outside-friend package consumers receive only their required endpoint, selected
credentials, public CA and scenario data. They do not acquire Testcontainers,
setup privileges or the broker server key. Pass descriptor paths explicitly to
each child; do not introduce process-global environment changes or restore the old
manual `CIS_RM02/03/04_*_CONNECTION_FILE` prerequisites.

Solution builds preserve the selected configuration for the RPC child and fail
if its executable metadata is missing. The safe-DLX recovery case permits 390
seconds for two native 180-second confirmation retry rounds under a capacity-one
target; this observation deadline does not promise production delivery latency.

Normal completion and failed startup/test paths attempt exact owned cleanup after
actual client/child drain. Preserve original and cleanup failures, capture capped
redacted fixture diagnostics in the native report, and keep the Resource Reaper as
fallback. Never prune Docker globally or remove unrelated containers, caches or
historical evidence. Temp assembly files mapped into the test host can be removed
only after that host exits; use run-owned scratch when measuring local storage.

Keep the dependency direction test-only: IntegrationTests references shipping
projects, and shipping projects never reference container infrastructure.
`PrivateAssets="all"` supplements project/package closure checks. CommonTesting
continues to support ordinary scripted consumer tests without Docker.

## CI and current evidence

The [service workflow](../../../.github/workflows/service-tests.yml) retains the
stable `PostgreSQL and RabbitMQ integration` check on Ubuntu 24.04 for pull
requests, manual dispatch, the corrective branch and `v*` tags. This aggregate
requires both core host jobs as well as the five service lanes. Require a green
aggregate for the exact release revision before publishing.

The Windows and Linux host jobs select six tests by name, including the actual
RestClient package workflow and the fixture launch guard. Only a disposable
hosted runner runs `RequiresHostedRunner`. It clears the test process's opt-out
for three fresh CLI homes, creates real console projects and checks the SDK
child policy with MSBuild. The parent compares its process PATH and, on Windows,
the presence, type and unexpanded contents of the user and machine PATH values.
Unreadable registry keys, missing tests, skips and changes fail qualification.
The 30-day artifacts identify the checked-out revision. They contain comparison
results and a sanitized TRX for successful runs. Raw paths stay on the runner.

All selected cases carrying `RequiresNode` go to
`node`, including cases that also require Docker. The remaining Docker cases run
in four disjoint groups. The table shows the initial case counts for this split.
New tests join the matching group automatically.

| Group | Selection within the non-Node Docker cases | Initial count |
| --- | --- | ---: |
| `services` | All namespaces outside Management and Messaging | 231 |
| `messaging` | Messaging except `RabbitMqTransportTests` | 176 |
| `transport` | Messaging's `RabbitMqTransportTests`, including actual dead-letter retry rounds | 23 |
| `management` | Management, including the compatibility runtime checks | 180 |

The `services` group includes Operations and any new namespaces. Both migration
groups have full Git history for historical consumers. The compatibility artifact
comes from the Management test build. Run one group at a time on a shared host,
using its exact workflow filter and a fresh results directory. A single ungrouped
run may exhaust its deadline before reaching all the fixtures.

Every group excludes performance and extended stress cases. Serial execution,
the twenty-minute native session limit and the strict TRX check apply to each
group, including `node`. Each runs on its own CI runner with independent container
ownership. A failure does not cancel other groups. A failed, cancelled or skipped
group fails the stable check.

Each lane installs/checks the exact SDK/shared frameworks, uses locked restore
and the same build, and lets Testcontainers own services. Its job remains bounded
at 45 minutes. Separate artifacts retain each native TRX and the Portal fixture's
existing redacted `phase.json` snapshots for seven days, including on failure.
Only fixed phases, bounded failure coordinates and owned-lifecycle observations
enter those snapshots. Private handoffs, raw host logs, screenshots and container
filesystems are not artifacts. The service jobs do not need ApiCompat's older
runtime because they do not execute the whole-solution fast selection.

The workflow definition and a local Linux pass are separate from an observed
successful CI run. Record the actual tested commit, runner, counts, duration,
image identities and cleanup in the current
[CIS-0021 verification](../../../docs/changes/CIS-0021/verification.md). Required
branch-check enforcement is repository configuration, not established by YAML.
A Linux pass does not establish Windows execution. Single-node restart, simulated
acknowledgement loss, application-process death and network faults are distinct
facts; these tests do not establish multi-node failover or deployment qualification.

For a future external-service adapter, add its supported test-only Testcontainers
module (or a small generic fixture where no module exists), pin its image,
authenticate readiness, isolate state, bound resources, categorize the actual
consumers and join owned cleanup. Reuse these conventions and the production
adapter without creating another service-management framework.

## Focused native work and existing fixtures

For focused edits, keep the native incremental build and select the affected behavior:

```powershell
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = '0'
dotnet test tests/CIS.Core.UnitTests/CIS.Core.UnitTests.csproj -c Release --filter FullyQualifiedName~Severity
dotnet test tests/CIS.Core.IntegrationTests/CIS.Core.IntegrationTests.csproj -c Release --filter FullyQualifiedName~Healthcheck
```

Projects build their real fixture dependencies directly. Shared setup stages the built product and fixture files needed by those tests; it does not create producer reports or claim another verification pass. Product-specific mutation child staging remains necessary when a real child must execute Stryker's instrumented Core and active-mutant selector. It is inactive in ordinary execution.

The Type Manager compatibility fixture tests the executing Core against specific frozen development API/source/binary consumers. Restore the pinned native tools with `dotnet tool restore --configfile eng/Tools.NuGet.config` before its API cases; ApiCompat 10.0.401 requires the pinned .NET 8.0.31 tool-host runtime. `CIS_COMPAT_API_TOOL` may select that exact tool entry DLL. `CIS_COMPAT_API_DOTNET` explicitly selects its host for API calls only. Without an override, the fixture uses a complete `.artifacts/tool-host-8.0.31/` installation under the repository when present, then ordinary `dotnet`. SDK and product execution still use ordinary `dotnet`; the exact API runtime pin and disabled roll-forward apply to every API host. Other producer/report/Core-source overrides are retired. Tests do not download tools internally.

Positive frozen consumers receive a separate generated runtime configuration for Core's approved .NET/ASP.NET shared frameworks, alongside the supplemental NuGet dependency manifest. Frozen source, binaries, dependency manifests and runtime configuration remain unchanged. Separate negative cases omit the NuGet deployment and the shared-framework configuration respectively, preserving complete-or-fail discovery checks. Passing these consumers establishes behavior with current approved dependencies, not unchanged historical deployment prerequisites.

[Native quality checks](../verification/mutation/README.md) describe coverage and mutation commands and the accepted release thresholds. Complete current release qualification and actual external integrations remain open in [current decisions](../../../planning/decisions.md). A focused pass establishes only its executed scope; performance/stress and platform claims require their actual selected runs.

### Historical migration consumers

The `HistoricalRuntime` PostgreSQL cases archive the pinned CISLIB commit
`3bf5973e6f42f1aceed37d063149bdbb8b3874bc` from the local Git checkout. The fixture
builds its unmodified Core sources in an owned temporary directory with the
pinned SDK and locked dependencies. It materializes the probe project template
there and runs each legacy consumer in a separate process with the pinned Core
assembly and the test suite's Npgsql assembly. Repository setup needs the Git
object, `tar`, the pinned SDK and the normal NuGet cache before the native test.
The service lane checks out history for that purpose. A missing prerequisite
fails the selected historical case with a diagnosis.

The Messaging watch records the held-open legacy worker's completed native
outbox round trips and the preparation interval. The test owns a single isolated
PostgreSQL service and uses independent logins in the same schema. The recorded
timings characterize those fixture operations.
