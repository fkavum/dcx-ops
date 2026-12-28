#!/usr/bin/env bash
echo "Created posts/$(date +%Y-%m-%d)-$(printf '%s' "${1:-untitled}" | tr 'A-Z ' 'a-z-').md"
