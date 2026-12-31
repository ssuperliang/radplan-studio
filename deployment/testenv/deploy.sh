#!/usr/bin/env bash
# Deploy and rollback script for the RadPlan Studio internal test environment (F1.6).
#
# INTERNAL TEST ENVIRONMENT ONLY: synthetic/de-identified data, no PHI, and NOT part of the
# controlled clinical release pipeline (docs/engineering/controlled-deployment.md). This
# script deploys only the docker compose stack next to it and must never be reused as a
# clinical deployment channel — see docs/security/threat-model.md (T-20).
#
# Target: a single SSH-reachable Linux host with Docker Engine + the docker compose plugin.
# Executed by .github/workflows/deploy-testenv.yml over SSH and runnable by an operator.
#
# Usage:
#   deploy.sh --tar <image.tar[.gz]>   load the image archive with docker load, deploy it
#   deploy.sh --tag <image-reference>  deploy an image already present on the host
#   deploy.sh --rollback               redeploy the previously successful tag
#
# Configuration is read from the compose directory (this script's directory by default,
# override with TESTENV_COMPOSE_DIR): the .env file supplies database credentials, keys and
# ports; RADPLAN_SERVER_IMAGE is set per deployment by this script. Rollback history is kept
# in .deploy-state/current-tag and .deploy-state/previous-tag, each written to a temp file
# and renamed so an interrupted run cannot corrupt the records.
#
# Exit codes: 0 success; 1 deployment or health-check failure (rollback attempted);
# 2 rollback itself failed (manual intervention required); 3 usage/configuration error.
set -euo pipefail

COMPOSE_DIR="${TESTENV_COMPOSE_DIR:-$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)}"
COMPOSE_FILE="$COMPOSE_DIR/docker-compose.yml"
ENV_FILE="$COMPOSE_DIR/.env"
STATE_DIR="${TESTENV_STATE_DIR:-$COMPOSE_DIR/.deploy-state}"
CURRENT_TAG_FILE="$STATE_DIR/current-tag"
PREVIOUS_TAG_FILE="$STATE_DIR/previous-tag"
HEALTH_TIMEOUT_SECONDS="${TESTENV_HEALTH_TIMEOUT_SECONDS:-180}"
HEALTH_INTERVAL_SECONDS="${TESTENV_HEALTH_INTERVAL_SECONDS:-3}"

log() {
  # Progress logging goes to stderr so that function stdout stays reserved for returned
  # values (e.g. load_image_tar returns the loaded image reference via stdout).
  printf '[testenv-deploy %s] %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$*" >&2
}

die() {
  log "ERROR: $*" >&2
  exit 3
}

# ---------------------------------------------------------------------------
# State records (atomic: write temp file, then rename into place)
# ---------------------------------------------------------------------------

state_write() {
  local name="$1" value="$2"
  local target="$STATE_DIR/$name"
  mkdir -p "$STATE_DIR"
  local tmp="$target.tmp.$$"
  printf '%s\n' "$value" > "$tmp"
  mv -f "$tmp" "$target"
}

state_read() {
  local name="$1"
  local target="$STATE_DIR/$name"
  [[ -f "$target" ]] || return 1
  local value
  value="$(head -n 1 "$target")"
  [[ -n "$value" ]] || return 1
  printf '%s' "$value"
}

# Record a successful deployment: the old current tag becomes previous, the new tag becomes
# current. Only called after the health check passed, so both records always describe
# versions that were verified running at some point.
record_deployment() {
  local tag="$1"
  local current
  if current="$(state_read current-tag)"; then
    state_write previous-tag "$current"
  fi
  state_write current-tag "$tag"
  log "Recorded deployment: current=$tag previous=$(state_read previous-tag || echo none)"
}

# ---------------------------------------------------------------------------
# Compose and health helpers
# ---------------------------------------------------------------------------

compose_up() {
  local tag="$1"
  log " Bringing up stack with image $tag"
  ( cd "$COMPOSE_DIR" && RADPLAN_SERVER_IMAGE="$tag" docker compose -f "$COMPOSE_FILE" up -d )
}

health_url() {
  # Read the port from the environment (deploy.sh sources .env below); default matches
  # docker-compose.yml.
  printf 'http://127.0.0.1:%s/health/ready' "${RADPLAN_SERVER_PORT:-8080}"
}

# Poll the readiness endpoint until it reports Healthy or the timeout elapses.
wait_healthy() {
  local url
  url="$(health_url)"
  local deadline=$(( SECONDS + HEALTH_TIMEOUT_SECONDS ))
  while (( SECONDS < deadline )); do
    if body="$(curl -fsS "$url" 2>/dev/null)" && printf '%s' "$body" | grep -q '"status":"Healthy"'; then
      log "Health check passed: $url reports Healthy"
      return 0
    fi
    sleep "$HEALTH_INTERVAL_SECONDS"
  done
  log "Health check FAILED: $url did not report Healthy within ${HEALTH_TIMEOUT_SECONDS}s"
  return 1
}

# ---------------------------------------------------------------------------
# Deploy / rollback flows
# ---------------------------------------------------------------------------

load_image_tar() {
  local archive="$1"
  [[ -f "$archive" ]] || die "image archive not found: $archive"
  log "Loading image archive $archive"
  local output tag
  output="$(docker load -i "$archive")" || {
    log "ERROR: docker load failed for $archive"
    return 1
  }
  log "$output"
  # docker load prints one "Loaded image: <reference>" line per image in the archive.
  tag="$(printf '%s\n' "$output" | sed -n 's/^Loaded image: //p' | tail -n 1)"
  [[ -n "$tag" ]] || {
    log "ERROR: could not determine the loaded image reference from docker load output"
    return 1
  }
  printf '%s' "$tag"
}

# Deploy a tag and gate it on the readiness endpoint; roll back to the previous recorded
# tag when the health check fails. Returns 0 on success, 1 on deploy/health failure
# (rollback succeeded), 2 when the rollback itself failed.
run_deploy() {
  local tag="$1"
  log "Deploying $tag"

  if ! compose_up "$tag"; then
    log "compose up failed for $tag; attempting rollback"
    if rollback_to_previous; then
      return 1
    fi
    return 2
  fi

  if wait_healthy; then
    record_deployment "$tag"
    log "Deployment of $tag succeeded"
    return 0
  fi

  log "Deployment of $tag failed the health check; rolling back"
  log "Server logs: docker compose -f $COMPOSE_FILE logs server"
  if rollback_to_previous; then
    return 1
  fi
  return 2
}

rollback_to_previous() {
  local previous
  if ! previous="$(state_read previous-tag)"; then
    log "ROLLBACK ABORTED: no previous tag recorded in $PREVIOUS_TAG_FILE"
    log "Manual recovery: inspect 'docker images', pick a known-good radplan-server tag and run:"
    log "  cd $COMPOSE_DIR && RADPLAN_SERVER_IMAGE=<known-good-tag> docker compose -f $COMPOSE_FILE up -d"
    return 1
  fi

  log "Rolling back to previous tag $previous"
  if ! compose_up "$previous"; then
    log "ROLLBACK FAILED: compose up failed for $previous; manual intervention required"
    return 1
  fi

  if wait_healthy; then
    # Re-record so that current/previous stay consistent after a manual or automatic
    # rollback: the rolled-back tag becomes current, the failed tag is dropped.
    record_deployment "$previous"
    log "Rollback to $previous succeeded"
    return 0
  fi

  log "ROLLBACK FAILED: $previous also failed the health check; manual intervention required"
  return 1
}

# ---------------------------------------------------------------------------
# Main
# ---------------------------------------------------------------------------

main() {
  [[ -f "$COMPOSE_FILE" ]] || die "compose file not found: $COMPOSE_FILE"
  [[ -f "$ENV_FILE" ]] || die ".env not found at $ENV_FILE (copy deployment/testenv/.env.example and fill it in)"
  command -v docker >/dev/null || die "docker is not installed or not on PATH"
  docker compose version >/dev/null 2>&1 || die "docker compose plugin is not available"
  command -v curl >/dev/null || die "curl is not installed or not on PATH (needed for the health gate)"

  # Load host configuration; set -a exports it so compose and health_url see the values.
  # shellcheck disable=SC1090
  set -a
  # shellcheck disable=SC1090
  . "$ENV_FILE"
  set +a

  mkdir -p "$STATE_DIR"

  local mode="${1:-}"
  case "$mode" in
    --tar)
      [[ $# -eq 2 ]] || die "usage: deploy.sh --tar <image.tar[.gz]>"
      local tag
      tag="$(load_image_tar "$2")" || exit 2
      run_deploy "$tag"
      ;;
    --tag)
      [[ $# -eq 2 ]] || die "usage: deploy.sh --tag <image-reference>"
      run_deploy "$2"
      ;;
    --rollback)
      rollback_to_previous || exit 2
      ;;
    *)
      die "usage: deploy.sh --tar <image.tar[.gz]> | --tag <image-reference> | --rollback"
      ;;
  esac
}

if [[ "${BASH_SOURCE[0]}" == "$0" ]]; then
  main "$@"
fi
