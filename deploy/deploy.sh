#!/usr/bin/env bash
# Zero-surprise deploy on the EC2 host. Invoked by GitHub Actions through SSM Run Command.
#
#   deploy.sh <registry> <tag>
#
# 1. Snapshot the SQLite database (online backup) so a bad migration can be undone.
# 2. Pull the new images and restart the stack.
# 3. Poll /health/ready; if it does not go healthy, roll back to the previous tag.
set -euo pipefail

REGISTRY="${1:?registry required}"
TAG="${2:?tag required}"
APP_DIR=/opt/parkops
STATE="$APP_DIR/.deployed-tag"
HEALTH_URL="http://127.0.0.1/health/ready"
ATTEMPTS=30

log() { echo "[deploy $(date -u +%H:%M:%S)] $*"; }

region() { curl -fsS -H "X-aws-ec2-metadata-token: $(curl -fsS -X PUT http://169.254.169.254/latest/api/token -H 'X-aws-ec2-metadata-token-ttl-seconds: 60')" http://169.254.169.254/latest/meta-data/placement/region; }

# Image tags are written to .env so cron jobs (`docker compose run ops ...`) use the deployed release.
write_env() {
  cat > "$APP_DIR/.env" <<ENV
API_IMAGE=$REGISTRY/parkops-api:$1
DISPATCHER_IMAGE=$REGISTRY/parkops-dispatcher:$1
OPS_IMAGE=$REGISTRY/parkops-ops:$1
NOTIFIER_IMAGE=$REGISTRY/parkops-notifier:$1
SITE_ADDRESS=$(cat "$APP_DIR/site-address" 2>/dev/null || echo ':80')
ENV
}

compose() {
  write_env "$1"
  docker compose --project-directory "$APP_DIR" -f "$APP_DIR/docker-compose.prod.yml" "${@:2}"
}

healthy() {
  for i in $(seq 1 "$ATTEMPTS"); do
    if body=$(curl -fsS --max-time 3 "$HEALTH_URL"); then
      log "healthy after $i checks: $body"
      return 0
    fi
    sleep 2
  done
  return 1
}

PREVIOUS="$(cat "$STATE" 2>/dev/null || true)"
log "deploying $TAG (previous: ${PREVIOUS:-none})"

# Secrets live in SSM Parameter Store, never in the image or the repo. Re-render each deploy
# so rotations take effect on the next release.
PREFIX="$(cat "$APP_DIR/ssm-prefix")"
secret() { aws ssm get-parameter --region "$(region)" --with-decryption --name "$PREFIX/$1" --query Parameter.Value --output text; }
NOTIFIER_TOKEN="$(secret notifier-internal-token)"
umask 077
{
  echo "Jwt__SigningKey=$(secret jwt-signing-key)"
  echo "Notifications__InternalToken=$NOTIFIER_TOKEN"
  echo "App__Version=$TAG"
  echo "App__Commit=$TAG"
} > "$APP_DIR/api.env.new"
mv "$APP_DIR/api.env.new" "$APP_DIR/api.env"
# Non-secret notifier settings come from Terraform (notifier.settings); the token from SSM.
{
  cat "$APP_DIR/notifier.settings" 2>/dev/null || echo "NOTIFIER_SENDER=log"
  echo "NOTIFIER_INTERNAL_TOKEN=$NOTIFIER_TOKEN"
} > "$APP_DIR/notifier.env.new"
mv "$APP_DIR/notifier.env.new" "$APP_DIR/notifier.env"
umask 022

aws ecr get-login-password --region "$(region)" | docker login --username AWS --password-stdin "$REGISTRY" >/dev/null

compose "$TAG" pull --quiet
compose "$TAG" --profile ops pull --quiet ops

# Back up with the Go ops tool from the release being deployed (verified, gzip, S3).
if [[ -f "$APP_DIR/data/parkops.db" ]]; then
  compose "$TAG" run --rm ops backup --bucket "$(cat "$APP_DIR/backup-bucket")" --label "pre-deploy-$TAG" \
    || log "WARNING: pre-deploy backup failed; continuing"
fi
compose "$TAG" up -d --remove-orphans

if healthy; then
  echo "$TAG" > "$STATE"
  docker image prune -af --filter "until=168h" >/dev/null || true
  log "deploy of $TAG succeeded"
  exit 0
fi

log "ERROR: $TAG failed health checks"
compose "$TAG" logs --tail=80 api || true

if [[ -n "$PREVIOUS" ]]; then
  log "rolling back to $PREVIOUS"
  compose "$PREVIOUS" up -d --remove-orphans
  if healthy; then
    log "rollback to $PREVIOUS succeeded"
  else
    log "CRITICAL: rollback to $PREVIOUS is also unhealthy; see docs/RUNBOOK.md"
  fi
fi
exit 1
