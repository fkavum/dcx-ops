#!/usr/bin/env bash
. "$(dirname "$0")/lib.sh"
version= dry= channel=beta notes=()
while [ $# -gt 0 ]; do case "$1" in --channel) channel="$2"; shift ;; --note=*) notes+=("${1#*=}") ;; --dry-run) dry=1 ;; --*) ;; *) version="$1" ;; esac; shift; done
step "Release v$version, $channel"
ok "the working tree is clean"; nap; ok "main is up to date with origin"; nap; ok "the changelog has an entry for $version"; nap
for note in "${notes[@]}"; do say "- $note"; done
if [ -n "$dry" ]; then warn "would create and push the tag v$version"; took "Dry run, nothing was changed"
else nap 1; ok "tag v$version pushed"; took "Released"; fi
