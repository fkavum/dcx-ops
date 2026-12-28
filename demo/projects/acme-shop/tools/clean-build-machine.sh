#!/usr/bin/env bash
. "$(dirname "$0")/lib.sh"
step "Cleaning $(hostname) $*"
for part in "DerivedData 14.2" "Gradle caches 6.8" "old archives 9.1" "simulators 11.7"; do nap 0.7; ok "${part% *}: ${part##* } GB"; done
took "41.8 GB"
