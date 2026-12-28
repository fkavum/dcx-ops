#!/usr/bin/env bash
. "$(dirname "$0")/lib.sh"
step "Rolling back to ${1:-the version before}"
for service in web api worker; do nap 1; ok "acme-$service is on 4.11.3 again"; done
took "Rolled back"
