#!/usr/bin/env bash
. "$(dirname "$0")/lib.sh"
count=5 prefix=ACME percent=10
for arg in "$@"; do case "$arg" in --count=*) count="${arg#*=}" ;; --prefix=*) prefix="${arg#*=}" ;; --percent=*) percent="${arg#*=}" ;; esac; done
step "$count voucher(s), $percent%"
for (( i = 0; i < count; i++ )); do say "$prefix-$(printf '%04X-%04X' $(( RANDOM )) $(( RANDOM )))"; nap 0.1; done
took "Done"
