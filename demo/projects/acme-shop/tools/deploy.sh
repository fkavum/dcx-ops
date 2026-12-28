#!/usr/bin/env bash
. "$(dirname "$0")/lib.sh"
tag=4.12.0 only=web,api,worker
for arg in "$@"; do case "$arg" in --tag=*) tag="${arg#*=}" ;; --only=*) only="${arg#*=}" ;; esac; done
IFS=, read -ra services <<< "$only"
printf '%sDeploying %s to %s%s\n' "$bold" "$tag" "$(hostname)" "$off"
for service in "${services[@]}"; do
  step "acme-$service"
  bar "pull $service:$tag" 4
  say "starting the new container"; nap 1.2
  say "waiting for /health"; nap 1.5; ok "healthy after 2 checks"
  say "stopping the old one"; nap 0.8; ok "acme-$service is on $tag"
done
took "Deployed"
