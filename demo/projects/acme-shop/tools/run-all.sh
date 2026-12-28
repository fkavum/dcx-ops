#!/usr/bin/env bash
# Really starts the containers of the demo.
set -euo pipefail
cd "$(dirname "$0")/.."
. tools/lib.sh
step "Starting Acme Shop"
docker compose -p dcxdemo-shop up -d "$@"
step "Containers"
docker ps --format 'table {{.Names}}\t{{.Status}}'
