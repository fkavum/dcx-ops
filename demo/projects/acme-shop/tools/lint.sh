#!/usr/bin/env bash
. "$(dirname "$0")/lib.sh"
step "Lint $*"
for part in web api worker mobile; do nap 0.6; ok "$part"; done
warn "2 warnings in web/src/legacy/slider.ts"
took "Lint finished"
