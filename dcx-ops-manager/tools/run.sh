#!/usr/bin/env bash
# Builds what changed, starts DCX Ops and opens the browser. Ctrl-C stops it.
set -euo pipefail

usage() {
  cat <<'USAGE'
usage: run.sh [options]

  --dev        development mode: Vite with hot reload on 20720 next to the backend, self test buttons
  --rebuild    build the client even when nothing changed
  --no-open    do not open the browser

environment:
  DCX_OPS_PORT    another backend port (default 20700)
  DCX_OPS_CONFIG  another config file (default config/local.config.json)
  DCX_OPS_DATA    another data folder (default .data)
  DCX_OPS_SSH     another ssh folder, for a config without "ssh.dir" (default ~/.dcx-ops/ssh)
  DCX_OPS_CLIENT_PORT  another Vite port for --dev (default 20720)
USAGE
}

DEV=0; REBUILD=0; OPEN=1
for arg in "$@"; do
  case "$arg" in
    --dev)     DEV=1 ;;
    --rebuild) REBUILD=1 ;;
    --no-open) OPEN=0 ;;
    -h|--help) usage; exit 0 ;;
    *) echo "unknown option: $arg (try --help)" >&2; exit 2 ;;
  esac
done

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
CLIENT="$ROOT/dcx-ops-client"
WEB="$ROOT/dcx-ops-web/Src/Main"
API_URL="http://localhost:${DCX_OPS_PORT:-20700}"
URL="$API_URL"
[ "$DEV" = 1 ] && URL="http://localhost:${DCX_OPS_CLIENT_PORT:-20720}"

die()  { printf 'error: %s\n' "$*" >&2; exit 1; }
need() { command -v "$1" >/dev/null 2>&1 || die "$1 is not installed ($2)"; }
answers() { curl -fs -o /dev/null --max-time 2 "$1"; }
open_browser() {
  [ "$OPEN" = 1 ] || return 0
  if command -v open >/dev/null 2>&1; then open "$1"
  elif command -v xdg-open >/dev/null 2>&1; then xdg-open "$1" >/dev/null 2>&1 || true
  fi
}

need dotnet ".NET 8 SDK"
need curl "used to see when the app is up"

if answers "$API_URL/api/system/info"; then
  echo "DCX Ops is already running: $API_URL"
  open_browser "$API_URL"
  exit 0
fi

client_changed() {
  [ -f "$WEB/wwwroot/index.html" ] || return 0
  [ -n "$(find "$CLIENT/src" "$CLIENT/public" "$CLIENT"/*.json "$CLIENT"/*.ts "$CLIENT/index.html" -newer "$WEB/wwwroot/index.html" -print -quit)" ]
}

if [ "$DEV" = 1 ] || [ "$REBUILD" = 1 ] || client_changed; then
  need npm "Node.js 22 or newer"
  if [ ! -d "$CLIENT/node_modules" ] || [ "$CLIENT/package-lock.json" -nt "$CLIENT/node_modules/.package-lock.json" ]; then
    (cd "$CLIENT" && npm ci)
  fi
  [ "$DEV" = 1 ] || (cd "$CLIENT" && npm run build)
fi

CONFIGURATION=Release
if [ "$DEV" = 1 ]; then
  CONFIGURATION=Debug
  export ASPNETCORE_ENVIRONMENT=Development
fi
dotnet build "$WEB" -c "$CONFIGURATION" -v quiet --nologo

PIDS=()
stop() {
  trap - EXIT INT TERM
  # The backend ends its jobs first, so give it the time.
  [ "${#PIDS[@]}" = 0 ] || kill "${PIDS[@]}" 2>/dev/null || true
  wait || true
}
trap stop EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

dotnet "$WEB/bin/$CONFIGURATION/net8.0/DcxOpsWeb.dll" &
BACKEND=$!
PIDS+=("$BACKEND")
if [ "$DEV" = 1 ]; then
  (cd "$CLIENT" && exec node node_modules/vite/bin/vite.js) &
  PIDS+=("$!")
fi

for _ in $(seq 1 60); do
  kill -0 "$BACKEND" 2>/dev/null || break
  if answers "$API_URL/api/system/info" && answers "$URL"; then
    echo "DCX Ops: $URL"
    open_browser "$URL"
    break
  fi
  sleep 0.5
done
wait "$BACKEND"
