# What the demo scripts share. They change nothing: they print what a real one would, and wait a little.
export LC_ALL=C
bold=$'\e[1m'; green=$'\e[32m'; yellow=$'\e[33m'; red=$'\e[31m'; blue=$'\e[36m'; dim=$'\e[90m'; off=$'\e[0m'
step() { printf '\n%s==> %s%s\n' "$bold$blue" "$*" "$off"; }
say()  { printf '    %s\n' "$*"; }
ok()   { printf '    %s✔%s %s\n' "$green" "$off" "$*"; }
warn() { printf '    %s! %s%s\n' "$yellow" "$*" "$off"; }
fail() { printf '\n%serror: %s%s\n' "$red" "$1" "$off" >&2; exit "${2:-1}"; }
nap()  { sleep "${1:-0.4}"; }
# bar <label> <seconds>: a progress bar in one line
bar() {
  local label="$1" steps=$(( $2 * 5 )) i done
  local full='########################################' empty='........................................'
  for (( i = 1; i <= steps; i++ )); do
    done=$(( i * 40 / steps ))
    printf '\r    %-22s [%s%s] %3d%%' "$label" "${full:0:done}" "${empty:0:40-done}" $(( i * 100 / steps ))
    sleep 0.2
  done
  printf '\n'
}
took() { printf '\n%s%s in %dm %02ds%s\n' "$bold$green" "$1" $(( SECONDS / 60 )) $(( SECONDS % 60 )) "$off"; }
