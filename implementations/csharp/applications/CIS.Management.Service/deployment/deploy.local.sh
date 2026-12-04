#!/bin/sh
set -eu
trap 'exit 130' INT
trap 'exit 143' TERM
cd "$(dirname "$0")"

# Build once using the caller's release-unique image tag. Force a fresh
# preparation on every invocation, even after an earlier successful retry.
docker compose -f compose.local.yml build management
docker compose -f compose.local.yml up -d --wait postgres
docker compose -f compose.local.yml up --no-deps --force-recreate --exit-code-from migrate migrate
migration=$(docker compose -f compose.local.yml ps -a -q migrate)
if [ -z "$migration" ] || [ "$(docker inspect --format '{{.State.Status}} {{.State.ExitCode}}' "$migration")" != 'exited 0' ]; then
    printf '%s\n' 'Management preparation did not exit successfully. The running service was left in place.' >&2
    exit 1
fi
docker compose -f compose.local.yml up -d --no-deps --wait management
