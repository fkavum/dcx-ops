#!/usr/bin/env bash
. "$(dirname "$0")/lib.sh"
step "Rebuilding the search index on $(hostname)"
bar "reading products" 5; ok "80 products, 14 languages"
bar "writing products_v43" 12
read -rp "    Switch the alias 'products' to products_v43 now? [y/N] " answer
case "$answer" in y|Y|yes) ok "products -> products_v43"; took "The index is live" ;; *) warn "left as it was"; exit 2 ;; esac
