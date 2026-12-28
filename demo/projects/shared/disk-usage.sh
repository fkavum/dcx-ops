#!/usr/bin/env bash
echo "Disk of this $(uname -s) machine, warning at ${1:-80} %"; echo; df -h / | cat
