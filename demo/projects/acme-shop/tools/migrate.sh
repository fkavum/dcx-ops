#!/usr/bin/env bash
. "$(dirname "$0")/lib.sh"
step "Migrations on $(hostname): $*"
for file in 0001_first_tables 0002_vouchers 0003_product_attributes 0004_newsletter; do say "${dim}already there  $file$off"; nap 0.2; done
case " $* " in *" --dry-run "*) dry=1 ;; *) dry= ;; esac
nap
if [ -n "$dry" ]; then
  warn "would apply 0005_reviews"
  say "  CREATE TABLE reviews (id INT PRIMARY KEY AUTO_INCREMENT, product_id INT NOT NULL, …)"
  took "Dry run, nothing was changed"
else
  bar "0005_reviews" 3; ok "0005_reviews"
  took "1 migration applied"
fi
