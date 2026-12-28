#!/usr/bin/env bash
# One of them fails, so that the demo has a job that did.
. "$(dirname "$0")/lib.sh"
echo "Running 9 tests using 3 workers"; echo
n=0
for name in "home › shows the new products" "search › finds a lamp" "search › no results" "cart › add, change, remove" "cart › voucher WELCOME10" "checkout › as a guest" "checkout › with a saved card" "account › order history" "account › change the address"; do
  n=$(( n + 1 )); nap 0.8
  if [ "$n" = 7 ]; then printf '  %s✘  %d %s (15.0s)%s\n' "$red" "$n" "$name" "$off"
  else printf '  %s✓%s  %d %s %s(%d.%ds)%s\n' "$green" "$off" "$n" "$name" "$dim" $(( 1 + RANDOM % 4 )) $(( RANDOM % 9 )) "$off"; fi
done
cat <<OUT

  1) checkout › with a saved card

    ${red}Error: Timed out 15000ms waiting for expect(locator).toBeVisible()$off

    Locator: getByRole('button', { name: 'Pay now' })
      at tests/checkout.spec.ts:58:49

  ${red}1 failed$off
  ${green}8 passed$off (24.8s)
OUT
exit 1
