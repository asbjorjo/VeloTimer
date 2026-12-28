#!/usr/bin/env bash
# Run `dotnet test` with the PostgreSQL and Valkey environment of the CI integration job.
#
#   test-with-postgres.sh [dotnet test args...]   start (or reuse) the test servers, then run tests
#   test-with-postgres.sh --env                   start the servers and print export lines only
#   test-with-postgres.sh --stop                  remove the test server containers
#
# The containers are disposable and test-only. Override the host ports with
# VELOTIME_TEST_PG_PORT (default 55432) and VELOTIME_TEST_REDIS_PORT (default 56379),
# chosen to avoid an AppHost PostgreSQL/Redis. Keep the variable list in sync with the
# integration job in .github/workflows/ci.yml.
set -euo pipefail

pg_container=velotime-test-postgres
redis_container=velotime-test-valkey
pg_port="${VELOTIME_TEST_PG_PORT:-55432}"
redis_port="${VELOTIME_TEST_REDIS_PORT:-56379}"
password=outbox-tests
pg_image=postgis/postgis:18-3.7-alpine
redis_image=valkey/valkey:8-alpine

if [[ "${1:-}" == "--stop" ]]; then
  docker rm -f "$pg_container" "$redis_container" >/dev/null 2>&1 || true
  echo "Removed $pg_container and $redis_container"
  exit 0
fi

# start NAME IMAGE [docker run args...]: reuse a running container only when it runs IMAGE,
# so an older container (for example plain postgres without PostGIS) is replaced.
start() {
  local name=$1 image=$2; shift 2
  if [[ -z "$(docker ps -q --filter "name=^${name}$")" ]] \
    || [[ "$(docker inspect -f '{{.Config.Image}}' "$name" 2>/dev/null)" != "$image" ]]; then
    docker rm -f "$name" >/dev/null 2>&1 || true
    docker run -d --rm --name "$name" "$@" "$image" >/dev/null
  fi
}
start "$pg_container" "$pg_image" -p "127.0.0.1:${pg_port}:5432" -e POSTGRES_PASSWORD="$password"
start "$redis_container" "$redis_image" -p "127.0.0.1:${redis_port}:6379"

for _ in $(seq 1 60); do
  if docker exec "$pg_container" pg_isready -U postgres >/dev/null 2>&1; then break; fi
  sleep 1
done
docker exec "$pg_container" pg_isready -U postgres >/dev/null
docker exec "$redis_container" valkey-cli ping >/dev/null

connection="Host=localhost;Port=${pg_port};Database=postgres;Username=postgres;Password=${password}"
vars=(
  VELOTIME_TEST_POSTGRES
  VELOTIME_TEST_OUTBOX_POSTGRES
  VELOTIME_TEST_STATISTICS_POSTGRES
  VELOTIMER_PUBLIC_STATISTICS_POSTGRES
  FACILITIES_TEST_POSTGRES_ADMIN_CONNECTION
  PROFILES_TEST_POSTGRES_ADMIN_CONNECTION
  NOTIFICATIONS_API_TEST_ADMIN_CONNECTION
  DISPLAYS_API_TEST_ADMIN_CONNECTION
  EXPORT_API_TEST_ADMIN_CONNECTION
  CHALLENGES_API_TEST_ADMIN_CONNECTION
  ACCESS_API_TEST_ADMIN_CONNECTION
  CONDITIONS_API_TEST_ADMIN_CONNECTION
)

if [[ "${1:-}" == "--env" ]]; then
  echo "export OIDC_AUDIENCE=https://build.invalid"
  echo "export VELOTIME_TEST_REQUIRE_INTEGRATION=true"
  echo "export VELOTIME_TEST_REDIS='localhost:${redis_port}'"
  for v in "${vars[@]}"; do echo "export $v='$connection'"; done
  exit 0
fi

export OIDC_AUDIENCE=https://build.invalid
# Missing integration variables fail tests instead of skipping them, as in CI.
export VELOTIME_TEST_REQUIRE_INTEGRATION=true
export VELOTIME_TEST_REDIS="localhost:${redis_port}"
for v in "${vars[@]}"; do export "$v=$connection"; done

exec dotnet test "$@"
