#!/usr/bin/env bash
# Liveness smoke test for the RadPlan.Server container image.
# Usage: smoke-test.sh <image> [host-port]
set -euo pipefail

IMAGE="${1:?Usage: smoke-test.sh <image> [host-port]}"
PORT="${2:-18080}"
CONTAINER="radplan-server-smoke-$$"

cleanup() {
  docker rm -f "$CONTAINER" >/dev/null 2>&1 || true
}
trap cleanup EXIT

docker run --rm --detach --name "$CONTAINER" \
  --publish "127.0.0.1:${PORT}:8080" \
  "$IMAGE" >/dev/null

for attempt in $(seq 1 30); do
  if body="$(curl -fsS "http://127.0.0.1:${PORT}/health/live" 2>/dev/null)"; then
    if printf '%s' "$body" | grep -q '"status":"Healthy"'; then
      echo "Server container liveness check passed (${attempt}s)"
      exit 0
    fi
  fi
  sleep 1
done

echo "Server container did not become live within 30 seconds." >&2
docker logs "$CONTAINER" >&2 || true
exit 1
