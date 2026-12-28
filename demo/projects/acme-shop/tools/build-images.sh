#!/usr/bin/env bash
. "$(dirname "$0")/lib.sh"
only=web,api,worker platform=linux/arm64 cache=1
for arg in "$@"; do case "$arg" in --only=*) only="${arg#*=}" ;; --platform=*) platform="${arg#*=}" ;; --no-cache) cache= ;; esac; done
IFS=, read -ra services <<< "$only"
for service in "${services[@]}"; do
  step "acme-$service ($platform)"
  n=1
  for line in "FROM node:22-alpine" "WORKDIR /app" "COPY package*.json ./" "RUN npm ci --omit=dev" "COPY . ." "RUN npm run build"; do
    if [ -n "$cache" ] && (( n < 5 )); then printf ' => %sCACHED%s [%d/6] %s\n' "$dim" "$off" "$n" "$line"; nap 0.15
    else printf ' => [%d/6] %-32s %s%d.%ds%s\n' "$n" "$line" "$dim" $(( RANDOM % 9 )) $(( RANDOM % 9 )) "$off"; nap 0.9; fi
    n=$(( n + 1 ))
  done
  ok "registry.example.com/acme/$service:4.12.0  $(( 80 + RANDOM % 60 )) MB"
done
took "${#services[@]} image(s) built"
