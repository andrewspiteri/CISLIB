# Local container deployment

This explicit local recipe runs the independent management service and a new
PostgreSQL database. It uses an externally provisioned AMQPS broker and supplied
certificates. It does not create an identity provider, broker, Audit archive or
production certificate authority. Native integration tests retain their own
Testcontainers owners; these Compose resources are separate operator-owned data.

The image pins SDK 10.0.401 and ASP.NET/.NET 10.0.12 on Noble, using verified
linux/amd64 manifest children. Their primary registry indexes are
[SDK](https://mcr.microsoft.com/v2/dotnet/sdk/manifests/10.0.401-noble) and
[ASP.NET](https://mcr.microsoft.com/v2/dotnet/aspnet/manifests/10.0.12-noble).
The PostgreSQL digest is the same PostgreSQL 18 image selected by the existing
native fixture. Framework-dependent `linux-x64` folder publication preserves the
generated TypeManager inventory and its complete DLL closure. No trimming,
single-file or AOT profile is selected.

Run the standalone image build from the repository root:

```sh
docker build --platform=linux/amd64 -f implementations/csharp/applications/CIS.Management.Service/Dockerfile -t cislib-management:rm07-local .
```

Its adjacent `Dockerfile.dockerignore` includes only the source/build closure for
the service and the existing health probe. Build outputs, launch settings,
deployment inputs and private PEM/env files are excluded. The application-local
ignore does not change another image's context. The image runs as the base image's
nonroot application user and includes no settings, password or private key.

## Supply the private inputs

From this deployment directory, choose a fresh `CIS_MANAGEMENT_COMPOSE_PROJECT`
name for this new database and volume. Export the project name and release image
before the first Compose command. Reuse the project name for subsequent releases
and choose a new image tag for each distinct build.

```sh
export CIS_MANAGEMENT_COMPOSE_PROJECT=cislib-management-local
export CIS_MANAGEMENT_RELEASE_IMAGE=cislib-management:replace-with-release-tag
```

Confirm that `172.28.7.0/24` is unused. If selecting another subnet, update both
the Compose address and the selected settings' exact `Security.BusinessAddress`.
Do not point this recipe at an existing application database.

Create an untracked owner-restricted `private` directory and copy
`settings.certificate.example.json` to `private/settings.json`. The checked-in
JSON contains public trust/mapping references and explicit example grants; it is
not automatically loaded. Replace the broker hostname, TLS name, virtual host,
principals and owned namespace with your deliberate broker selection. The broker
must already support the existing durable Messaging topology. For a private
broker CA, set the existing public `Delivery.Broker.TrustedRootCertificatePem`
field to the PEM content, or override it through
`Delivery__Broker__TrustedRootCertificatePem`. That field is PEM content, not a
file path. Omission retains native system trust.

Place the selected server leaf/chain, separate private key, server root bundle,
client root bundle and exact client issuing-authority bundle at the PEM paths in
the JSON. Certificate mode requires native server/client validation. The example
deliberately selects the existing ShortLived policy: actual client and server
leaves must have lifetimes no greater than 24 hours and valid usages/chains. The
server SAN must match the address used by its consumer, such as `127.0.0.1` for
this loopback host mapping. Clients trust that server root explicitly. Client
identities come from valid exact URI SANs and receiver-owned mappings, never CNs,
body labels or forwarded headers. Do not install these roots in a trust store.

The example grants CountryData registration only. A separate application
automation identity receives the three explicit `AllOfType` administrative
resource grants. It is an application actor, not a human portal login. Narrow
those grants to `ExactResource` plus an actual `ResourceIdentifier` after the
application has registered if that is the intended operator scope. Human/native
delegation uses the explicit configured `entra-management` reference described in
the [operator recipe](../../../../../docs/modules/management/operator-security.md).
For that selection start from `settings.entra-management.example.json`, replace
every example tenant/object/client/resource value and retain workload mappings
and role-bound grants alongside the human mappings. Existing `Mode=entra`
continues to admit app-only workloads; neither example dynamically loads a
provider or obtains trust from headers.

The exact container address is intentionally a certificate profile, even for
local work. `Mode=local` remains loopback-only and cannot bind this private
container interface. There is no development fallback. The service publishes
business TLS only to host `127.0.0.1:7443`; operational port 7080 remains inside
container loopback.

Create these untracked private files; enter actual secrets only in them:

| File | Contents |
| --- | --- |
| `private/postgres-setup-password.txt` | Password for the new local PostgreSQL deployment role; one secret line. |
| `private/runtime-db.env` | `CIS_MANAGEMENT_POSTGRES` with `Host=postgres`, `Database=cis_management`, and the restricted `cis_management` login. Set `CIS_MANAGEMENT_CURSOR_KEY` to a stable 32 to 64 byte key encoded as base64. Both preparation and the service use this file to connect with the runtime login. |
| `private/migration.env` | `CIS_MANAGEMENT_DEPLOYMENT_POSTGRES` with the same host and database and the separate `cis_management_setup` credential. Only the migration container receives this file. |
| `private/runtime.env` | `CIS_MANAGEMENT_RABBIT_PASSWORD` for the running publisher. |
| `private/topology.env` | `CIS_MANAGEMENT_RABBIT_SETUP_PASSWORD` for the distinct setup principal. |
| `private/pem/` | Only the server/private and public trust files named by the selected settings. |

The cursor key must remain the same across replicas/restarts. Do not generate a
new key per process. Keep environment files private, and make mounted PEM files
readable by the container's nonroot application UID (1654 for these images)
without making private keys world-readable. Runtime, migration and topology use
separate environment files; the running service never receives the setup broker
password. Optional `CIS_MANAGEMENT_*_ENV_FILE`,
`CIS_MANAGEMENT_POSTGRES_PASSWORD_FILE`, `CIS_MANAGEMENT_SETTINGS_FILE` and
`CIS_MANAGEMENT_PEM_DIRECTORY` variables in Compose can select other deliberate
paths. Relative paths resolve from this deployment directory. Do not commit or
include private inputs in an image build context.

## Apply the explicit deployment actions

For a new project, start PostgreSQL and create the runtime login and scoped
default grants once. Run these commands from this deployment directory and use
`psql`'s interactive prompt so the password stays out of command arguments.

```sh
docker compose -f compose.local.yml up -d --wait postgres
docker compose -f compose.local.yml exec postgres psql -U cis_management_setup -d cis_management
```

```sql
CREATE ROLE cis_management LOGIN;
\password cis_management
REVOKE CREATE ON SCHEMA public FROM PUBLIC;
GRANT CONNECT ON DATABASE cis_management TO cis_management;
CREATE SCHEMA cis_management;
CREATE SCHEMA cis_operations;
CREATE SCHEMA cis_messaging;
GRANT USAGE ON SCHEMA cis_management, cis_operations, cis_messaging TO cis_management;
ALTER DEFAULT PRIVILEGES IN SCHEMA cis_management, cis_operations, cis_messaging
    GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO cis_management;
ALTER DEFAULT PRIVILEGES IN SCHEMA cis_management, cis_operations, cis_messaging
    GRANT USAGE, SELECT ON SEQUENCES TO cis_management;
\quit
```

The runtime role requires schema `USAGE` and must lack schema `CREATE` and
ownership. Preparation normalizes the history grant to `SELECT`. For an existing
owned schema, keep its existing tables and roles. Apply the scoped default grants
for newly prepared domain tables under the same schema owner, and verify
existing grants before retrying. When selecting other namespaces, use the
`DatabaseSchemas:Management`, `DatabaseSchemas:Operations` and
`DatabaseSchemas:Messaging` settings consistently in both actions.

Provision the selected broker topology once with its setup principal. Build
from the selected release and run the supported rollout command for initial
installation and every later upgrade or retry.

```sh
docker compose -f compose.local.yml build management
docker compose -f compose.local.yml --profile deployment run --rm --no-deps topology
sh ./deploy.local.sh
```

The rollout command builds the exact selected image,
keeps any running service in place during database preparation, always creates a
fresh migration job and checks both its command exit and final container exit
before recreating the service. Recreating the service loads mounted settings at
startup even if the image and Compose configuration stayed the same. Compose
also requires migration success for a direct `up management`. Use the rollout
command for retries and settings changes so every replacement follows a fresh
preparation. This local recipe has one fixed-address, fixed-port service
instance and can have a brief outage during replacement. A replica deployment
runs the same preparation command once
per target before rolling replicas while maintaining its configured serving
capacity.

For status and a separate read-only readiness check, use the selected image and
runtime database inputs through the same recipe.

```sh
docker compose -f compose.local.yml run --rm --no-deps migrate --migration-status --settings /run/cis/settings.json
docker compose -f compose.local.yml run --rm --no-deps migrate --validate-schema --settings /run/cis/settings.json
```

Preparation prints a bounded operator summary on stderr and a JSON result on
stdout. Required release-history work blocks readiness until its final verified
batch commits. SQL lock, statement and batch limits are independently
configurable under `Migrations`; the default deadline is 600 seconds. On failure
or an uncertain result, leave the old service in place and rerun the same release
after correcting the reported prerequisite. Prior commits and the associated
accounting stay in place. Management's Operations adapter uses the prepared
journal. Set `DatabaseContracts:EnforceMessagingExpiry` to `true` for stores
whose retained expiry semantics must remain enforced, including offline
Messaging v3 or an activated Management owner. The same setting drives
preparation, publisher behavior, bounded maintenance and startup validation.
Management continues creating ordinary Audit envelopes.

Topology provisioning has its own two-minute cooperative deadline. It does not
load the database connection, cursor key or server private key. Existing broker
resource mismatches fail; it does not delete or replace resources. Ordinary
startup validates the installed graph and requires its provider prerequisites.
The example's runtime publisher needs only the existing provider's documented
rights on that owned graph, including narrow equivalence checks. It receives no
management administrative grant. `RequireLiveBrokerForReadiness=false` retains
the existing post-startup outbox behavior; it is not permission to skip the
selected native provider's startup prerequisites or claim an Audit destination
received a committed record.

## Observe and stop

The existing probe uses a current-user named pipe, not the operational HTTP
listener. The image enables `management-health` and runs the probe under the same
nonroot user:

```sh
docker compose -f compose.local.yml exec management dotnet /app/probe/CisHealthProbe.dll --pipe management-health --view readiness --timeout-ms 1000 --max-report-bytes 4194304
```

Exit 0 means the selected readiness view is healthy, 1 unhealthy, and 2 a transport
or protocol failure. If changing the pipe environment name, change the healthcheck
command with it. No curl package, anonymous business health route or new probe is
added. Same-user pipe communication uses the bounded writable `/tmp` tmpfs while
the application filesystem remains read-only.

The recipe bounds memory, processes, CPU and container log rotation; PostgreSQL
keeps fsync, full page writes and synchronous commit enabled. Application telemetry
and outbox have their existing finite retained-state limits. Those limits and
PostgreSQL WAL targets are not a filesystem disk quota; account for the owned
database volume and image/build cache separately. Keep the volume for a restart
when validating metadata/result recovery. `docker compose -f compose.local.yml down`
stops this selected project and retains its database volume. Removing that volume
is an explicit data-deletion choice, not service shutdown or a rollback proof.
The service receives a 120-second container stop grace period and PostgreSQL 60
seconds. The product still joins its real dependency/reporting drain. An eventual
infrastructure kill after that grace period does not establish completed cleanup
or remote rollback; recover uncertain commands with their original keys.

The recipe does not establish a real external Entra, AKS, cert-manager or broker
deployment proof. Native acceptance records identify the exact product host,
database, credentials and both-client calls that were actually executed.
