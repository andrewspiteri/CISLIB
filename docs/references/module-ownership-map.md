---
title: 'Module Ownership Map'
type: reference
status: Draft
owner: Repository maintainers
cis:
  stable_id: 'cislib:reference:module-ownership-map'
---

# Module Ownership Map

The observed table inventories project and package manifests. Entries under `implementations/csharp/tests/fixtures/` are test fixtures. Use [Current implementation component ownership](current-component-ownership.md) to find the accepted mapping of implementation paths to components and module contracts.

<!-- cis:documentation-maintenance:v1 sha256=a0672695357ece8f938eb4c766d422dd060bbda52b5c98580788170a935a34c5 -->

## Observed implementation

Repository `cislib`. Semantic basis `2fbccd3835f1da094e55b157a66fc210afdf36de89e1a2b6f06d2696b485d703`.

| ID | Name | Status | Evidence |
| --- | --- | --- | --- |
| @cislib/client-core | @cislib/client-core | Draft | implementations/typescript/packages/client-core/package.json |
| @cislib/management-client | @cislib/management-client | Draft | implementations/typescript/packages/management-client/package.json |
| @cislib/management-portal | @cislib/management-portal | Draft | implementations/typescript/applications/management-portal/package.json |
| Broken | Broken | Draft | implementations/csharp/tests/fixtures/TypeManager/Runtime/Broken/Broken.csproj |
| CIS.CommonTesting | CIS.CommonTesting | Draft | implementations/csharp/src/CIS.CommonTesting/CIS.CommonTesting.csproj |
| CIS.Core | CIS.Core | Draft | implementations/csharp/src/CIS.Core/CIS.Core.csproj |
| CIS.Core.ArchitectureTests | CIS.Core.ArchitectureTests | Draft | implementations/csharp/tests/CIS.Core.ArchitectureTests/CIS.Core.ArchitectureTests.csproj |
| CIS.Core.Benchmarks | CIS.Core.Benchmarks | Draft | implementations/csharp/tests/CIS.Core.Benchmarks/CIS.Core.Benchmarks.csproj |
| CIS.Core.BusinessCases | CIS.Core.BusinessCases | Draft | implementations/csharp/tests/CIS.Core.BusinessCases/CIS.Core.BusinessCases.csproj |
| CIS.Core.CompatibilityTests | CIS.Core.CompatibilityTests | Draft | implementations/csharp/tests/CIS.Core.CompatibilityTests/CIS.Core.CompatibilityTests.csproj |
| CIS.Core.DiscoveryFixture | CIS.Core.DiscoveryFixture | Draft | implementations/csharp/tests/fixtures/DiscoveryHost/CIS.Core.DiscoveryFixture.csproj |
| CIS.Core.IntegrationTests | CIS.Core.IntegrationTests | Draft | implementations/csharp/tests/CIS.Core.IntegrationTests/CIS.Core.IntegrationTests.csproj |
| CIS.Core.TestSupport | CIS.Core.TestSupport | Draft | implementations/csharp/tests/CIS.Core.TestSupport/CIS.Core.TestSupport.csproj |
| CIS.Core.UnitTests | CIS.Core.UnitTests | Draft | implementations/csharp/tests/CIS.Core.UnitTests/CIS.Core.UnitTests.csproj |
| CIS.Management.Service | CIS.Management.Service | Draft | implementations/csharp/applications/CIS.Management.Service/CIS.Management.Service.csproj |
| CIS.Messaging.RabbitMQ | CIS.Messaging.RabbitMQ | Draft | implementations/csharp/src/CIS.Messaging.RabbitMQ/CIS.Messaging.RabbitMQ.csproj |
| CIS.Metrics.Benchmarks | CIS.Metrics.Benchmarks | Draft | implementations/csharp/tests/CIS.Metrics.Benchmarks/CIS.Metrics.Benchmarks.csproj |
| CIS.Metrics.OpenTelemetry | CIS.Metrics.OpenTelemetry | Draft | implementations/csharp/src/CIS.Metrics.OpenTelemetry/CIS.Metrics.OpenTelemetry.csproj |
| CIS.RestClient.Resilience | CIS.RestClient.Resilience | Draft | implementations/csharp/src/CIS.RestClient.Resilience/CIS.RestClient.Resilience.csproj |
| CIS.RuleEngine.HostFixture | CIS.RuleEngine.HostFixture | Draft | implementations/csharp/tests/CIS.Core.IntegrationTests/Management/RuleEngineHostFixture/CIS.RuleEngine.HostFixture.csproj |
| CIS.Security.Certificates | CIS.Security.Certificates | Draft | implementations/csharp/src/CIS.Security.Certificates/CIS.Security.Certificates.csproj |
| CIS.Security.Entra | CIS.Security.Entra | Draft | implementations/csharp/src/CIS.Security.Entra/CIS.Security.Entra.csproj |
| CIS.Security.IntegrationTests | CIS.Security.IntegrationTests | Draft | implementations/csharp/tests/CIS.Security.IntegrationTests/CIS.Security.IntegrationTests.csproj |
| CIS.TypeManager.Build | CIS.TypeManager.Build | Draft | implementations/csharp/eng/CIS.TypeManager.Build/CIS.TypeManager.Build.csproj |
| CisHealthProbe | CisHealthProbe | Draft | implementations/csharp/tools/CisHealthProbe/CisHealthProbe.csproj |
| CisSecurity.LocalDevelopment | CisSecurity.LocalDevelopment | Draft | implementations/csharp/tools/CisSecurity.LocalDevelopment/CisSecurity.LocalDevelopment.csproj |
| Conflict | Conflict | Draft | implementations/csharp/tests/fixtures/TypeManager/Runtime/Conflict/Conflict.csproj |
| Consumer | Consumer | Draft | implementations/csharp/verification/contracts/healthcheck/Consumer/Consumer.csproj |
| Contracts | Contracts | Draft | implementations/csharp/tests/fixtures/TypeManager/Contracts/Contracts.csproj |
| CountryData | CountryData | Draft | implementations/csharp/examples/CountryData/CountryData.csproj |
| CountryData.UnitTests | CountryData.UnitTests | Draft | implementations/csharp/examples/CountryData.UnitTests/CountryData.UnitTests.csproj |
| CrashHost | CrashHost | Draft | implementations/csharp/tests/CIS.Core.IntegrationTests/Messaging/CrashHost/CrashHost.csproj |
| Forwarded | Forwarded | Draft | implementations/csharp/tests/fixtures/TypeManager/Runtime/Forwarded/Forwarded.csproj |
| Forwarder | Forwarder | Draft | implementations/csharp/tests/fixtures/TypeManager/Runtime/Forwarder/Forwarder.csproj |
| HealthcheckHttpHost | HealthcheckHttpHost | Draft | implementations/csharp/tests/fixtures/HealthcheckHttpHost/HealthcheckHttpHost.csproj |
| Host | Host | Draft | implementations/csharp/tests/fixtures/TypeManager/Host/Host.csproj |
| MissingBase | MissingBase | Draft | implementations/csharp/tests/fixtures/TypeManager/Runtime/MissingBase/MissingBase.csproj |
| Transitive | Transitive | Draft | implementations/csharp/tests/fixtures/TypeManager/Transitive/Transitive.csproj |
| Unused | Unused | Draft | implementations/csharp/tests/fixtures/TypeManager/Unused/Unused.csproj |
| cislib-typescript | cislib-typescript | Draft | implementations/typescript/package.json |

<!-- cis:documentation-maintenance:end -->
