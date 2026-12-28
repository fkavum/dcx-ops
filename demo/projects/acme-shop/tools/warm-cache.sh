#!/usr/bin/env bash
. "$(dirname "$0")/lib.sh"
step "Warming the cache on $(hostname) $*"
for part in "categories 5" "products 80" "search facets 32" "home page 1"; do bar "${part% *}" 4; ok "${part##* } entries"; done
took "The cache is warm"
