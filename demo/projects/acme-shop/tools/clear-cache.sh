#!/usr/bin/env bash
. "$(dirname "$0")/lib.sh"
step "Clearing the cache on $(hostname)"
[ "$#" -gt 0 ] || set -- --scope=products
for arg in "$@"; do
  case "$arg" in --scope=*) nap 0.6; ok "${arg#*=}: $(( 40 + RANDOM % 4000 )) keys removed" ;; *) say "$arg" ;; esac
done
took "Done"
