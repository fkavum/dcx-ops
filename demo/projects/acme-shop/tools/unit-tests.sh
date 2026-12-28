#!/usr/bin/env bash
. "$(dirname "$0")/lib.sh"
echo "${dim}vitest run $*$off"
tests=0
for file in cart/total cart/voucher checkout/address checkout/payment orders/status orders/refund search/query search/facets users/session users/password worker/receipts worker/images; do
  n=$(( 4 + RANDOM % 22 )); tests=$(( tests + n ))
  printf ' %s✓%s src/%s.test.ts %s(%d tests) %dms%s\n' "$green" "$off" "$file" "$dim" "$n" $(( 12 + RANDOM % 300 )) "$off"
  nap 0.5
done
printf '\n Test Files  %s12 passed%s (12)\n      Tests  %s%d passed%s (%d)\n' "$bold$green" "$off" "$bold$green" "$tests" "$off" "$tests"
