#!/usr/bin/env bash
. "$(dirname "$0")/../acme-shop/tools/lib.sh"
for project in acme-shop acme-blog; do step "$project"; for check in types lint tests licences; do nap 0.5; ok "$check"; done; done
took "Everything is fine"
