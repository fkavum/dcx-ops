#!/usr/bin/env bash
# Stops the demo and removes what it made: Docker things called dcxdemo-*, demo/.state and the link /tmp/dcxdemo. Nothing else.
set -uo pipefail
STATE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd -P)/.state"

if [ -f "$STATE/app.pid" ]; then
  pid="$(cat "$STATE/app.pid")"
  # Only when this process is still the app of the demo.
  if ps -o command= -p "$pid" 2> /dev/null | grep -qF "$STATE/build"; then
    echo "Stopping DCX Ops"
    kill "$pid"
    for _ in $(seq 1 30); do kill -0 "$pid" 2> /dev/null || break; sleep 0.5; done
  fi
fi

ours() { grep '^dcxdemo-' || true; }
docker ps -a --format '{{.Names}}' | ours | while read -r name; do docker rm -f "$name" < /dev/null; done
docker volume ls --format '{{.Name}}' | ours | while read -r name; do docker volume rm "$name" < /dev/null; done
docker network ls --format '{{.Name}}' | ours | while read -r name; do docker network rm "$name" < /dev/null; done
docker image ls --format '{{.Repository}}' | ours | sort -u | while read -r name; do docker image rm "$name" < /dev/null > /dev/null && echo "$name"; done

[ "$(readlink /tmp/dcxdemo 2> /dev/null)" = "$STATE" ] && rm /tmp/dcxdemo
rm -rf -- "$STATE"
echo "The demo is gone."
