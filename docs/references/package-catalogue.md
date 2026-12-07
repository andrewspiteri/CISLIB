---
title: 'Package Catalogue'
type: reference
status: Draft
owner: Repository maintainers
cis:
  stable_id: 'cislib:reference:package-catalogue'
---

# Package Catalogue

For centrally managed C# dependencies, including `Azure.Identity`, resolve the version in [Directory.Packages.props](../../implementations/csharp/Directory.Packages.props). The individual project files cited in the table identify which projects use each dependency.

<!-- cis:documentation-maintenance:v1 sha256=c8c83b1b68acd166460d7d67b3d530d287a2a362cb5bd23b43b7e5fd04a7b946 -->

## Observed implementation

Repository `cislib`. Semantic basis `1960efa125b198948855f3533dff1a601090d0818e5f420953d7105525bdad06`.

| Package | Component | Purpose | Version policy | Dependency class | Status | Evidence |
| --- | --- | --- | --- | --- | --- | --- |
| @auth/pg-adapter | cislib/management-portal | Declared package dependency | 1.11.3 | dependencies | Draft | implementations/typescript/applications/management-portal/package.json |
| @cislib/client-core | cislib/management-client | Declared package dependency | 0.1.0 | dependencies | Draft | implementations/typescript/packages/management-client/package.json |
| @cislib/client-core | cislib/management-portal | Declared package dependency | 0.1.0 | dependencies | Draft | implementations/typescript/applications/management-portal/package.json |
| @cislib/management-client | cislib/management-portal | Declared package dependency | 0.1.0 | dependencies | Draft | implementations/typescript/applications/management-portal/package.json |
| @playwright/test | cislib/management-portal | Declared package dependency | 1.65.1 | devDependencies | Draft | implementations/typescript/applications/management-portal/package.json |
| @radix-ui/react-dialog | cislib/management-portal | Declared package dependency | 1.3.1 | dependencies | Draft | implementations/typescript/applications/management-portal/package.json |
| @radix-ui/react-tabs | cislib/management-portal | Declared package dependency | 1.2.1 | dependencies | Draft | implementations/typescript/applications/management-portal/package.json |
| @types/node | cislib/management-portal | Declared package dependency | 24.13.6 | devDependencies | Draft | implementations/typescript/applications/management-portal/package.json |
| @types/pg | cislib/management-portal | Declared package dependency | 8.23.1 | devDependencies | Draft | implementations/typescript/applications/management-portal/package.json |
| @types/react-dom | cislib/management-portal | Declared package dependency | 19.3.0 | devDependencies | Draft | implementations/typescript/applications/management-portal/package.json |
| @types/react | cislib/management-portal | Declared package dependency | 19.3.1 | devDependencies | Draft | implementations/typescript/applications/management-portal/package.json |
| Azure.Identity | cis-security-entra | Declared package dependency | See dependency manifest | PackageReference | Draft | implementations/csharp/src/CIS.Security.Entra/CIS.Security.Entra.csproj |
| BenchmarkDotNet | cis-core-benchmarks | Declared package dependency | See dependency manifest | PackageReference | Draft | implementations/csharp/tests/CIS.Core.Benchmarks/CIS.Core.Benchmarks.csproj |
| BenchmarkDotNet | cis-metrics-benchmarks | Declared package dependency | See dependency manifest | PackageReference | Draft | implementations/csharp/tests/CIS.Metrics.Benchmarks/CIS.Metrics.Benchmarks.csproj |
| CIS.Core | sdk | Declared package dependency | [$(_CisCoreSdkPackageVersion)] | PackageReference | Draft | implementations/csharp/build/type-manager/sdk/Sdk.targets |
| MSTest.TestAdapter | country-data-unit-tests | Declared package dependency | See dependency manifest | PackageReference | Draft | implementations/csharp/examples/CountryData.UnitTests/CountryData.UnitTests.csproj |
| MSTest.TestAdapter | directory-build | Declared package dependency | See dependency manifest | PackageReference | Draft | implementations/csharp/tests/Directory.Build.targets |
| MSTest.TestFramework | country-data-unit-tests | Declared package dependency | See dependency manifest | PackageReference | Draft | implementations/csharp/examples/CountryData.UnitTests/CountryData.UnitTests.csproj |
| MSTest.TestFramework | directory-build | Declared package dependency | See dependency manifest | PackageReference | Draft | implementations/csharp/tests/Directory.Build.targets |
| Microsoft.AspNetCore.Authentication.Certificate | cis-security-certificates | Declared package dependency | See dependency manifest | PackageReference | Draft | implementations/csharp/src/CIS.Security.Certificates/CIS.Security.Certificates.csproj |
| Microsoft.AspNetCore.Authentication.JwtBearer | cis-security-entra | Declared package dependency | See dependency manifest | PackageReference | Draft | implementations/csharp/src/CIS.Security.Entra/CIS.Security.Entra.csproj |
| Microsoft.Extensions.Logging.Abstractions | cis-core | Declared package dependency | See dependency manifest | PackageReference | Draft | implementations/csharp/src/CIS.Core/CIS.Core.csproj |
| Microsoft.Extensions.Logging | cis-core-discovery-fixture | Declared package dependency | See dependency manifest | PackageReference | Draft | implementations/csharp/tests/fixtures/DiscoveryHost/CIS.Core.DiscoveryFixture.csproj |
| Microsoft.NET.Test.Sdk | country-data-unit-tests | Declared package dependency | See dependency manifest | PackageReference | Draft | implementations/csharp/examples/CountryData.UnitTests/CountryData.UnitTests.csproj |
| Microsoft.NET.Test.Sdk | directory-build | Declared package dependency | See dependency manifest | PackageReference | Draft | implementations/csharp/tests/Directory.Build.targets |
| Npgsql | cis-core-integration-tests | Declared package dependency | See dependency manifest | PackageReference | Draft | implementations/csharp/tests/CIS.Core.IntegrationTests/CIS.Core.IntegrationTests.csproj |
| Npgsql | cis-management-service | Declared package dependency | See dependency manifest | PackageReference | Draft | implementations/csharp/applications/CIS.Management.Service/CIS.Management.Service.csproj |
| Npgsql | crash-host | Declared package dependency | See dependency manifest | PackageReference | Draft | implementations/csharp/tests/CIS.Core.IntegrationTests/Messaging/CrashHost/CrashHost.csproj |
| OpenTelemetry.Exporter.Prometheus.AspNetCore | cis-metrics-open-telemetry | Declared package dependency | See dependency manifest | PackageReference | Draft | implementations/csharp/src/CIS.Metrics.OpenTelemetry/CIS.Metrics.OpenTelemetry.csproj |
| OpenTelemetry.Extensions.Hosting | cis-metrics-open-telemetry | Declared package dependency | See dependency manifest | PackageReference | Draft | implementations/csharp/src/CIS.Metrics.OpenTelemetry/CIS.Metrics.OpenTelemetry.csproj |
| OpenTelemetry | cis-metrics-open-telemetry | Declared package dependency | See dependency manifest | PackageReference | Draft | implementations/csharp/src/CIS.Metrics.OpenTelemetry/CIS.Metrics.OpenTelemetry.csproj |
| Polly.Core | cis-rest-client-resilience | Declared package dependency | See dependency manifest | PackageReference | Draft | implementations/csharp/src/CIS.RestClient.Resilience/CIS.RestClient.Resilience.csproj |
| RabbitMQ.Client | cis-messaging-rabbit-mq | Declared package dependency | See dependency manifest | PackageReference | Draft | implementations/csharp/src/CIS.Messaging.RabbitMQ/CIS.Messaging.RabbitMQ.csproj |
| Testcontainers.PostgreSql | cis-core-integration-tests | Declared package dependency | See dependency manifest | PackageReference | Draft | implementations/csharp/tests/CIS.Core.IntegrationTests/CIS.Core.IntegrationTests.csproj |
| Testcontainers.RabbitMq | cis-core-integration-tests | Declared package dependency | See dependency manifest | PackageReference | Draft | implementations/csharp/tests/CIS.Core.IntegrationTests/CIS.Core.IntegrationTests.csproj |
| next-auth | cislib/management-portal | Declared package dependency | 4.24.15 | dependencies | Draft | implementations/typescript/applications/management-portal/package.json |
| next | cislib/management-portal | Declared package dependency | 16.4.6 | dependencies | Draft | implementations/typescript/applications/management-portal/package.json |
| pg | cislib/management-portal | Declared package dependency | 8.23.1 | dependencies | Draft | implementations/typescript/applications/management-portal/package.json |
| react-dom | cislib/management-portal | Declared package dependency | 19.3.1 | dependencies | Draft | implementations/typescript/applications/management-portal/package.json |
| react | cislib/management-portal | Declared package dependency | 19.3.1 | dependencies | Draft | implementations/typescript/applications/management-portal/package.json |
| server-only | cislib/management-portal | Declared package dependency | 0.0.1 | dependencies | Draft | implementations/typescript/applications/management-portal/package.json |
| typescript | cislib-typescript | Declared package dependency | 5.9.3 | devDependencies | Draft | implementations/typescript/package.json |

<!-- cis:documentation-maintenance:end -->
