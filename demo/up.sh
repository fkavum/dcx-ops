#!/usr/bin/env bash
# Brings the demo up from nothing: http://127.0.0.1:20790. It touches nothing but demo/.state, /tmp/dcxdemo and Docker things called dcxdemo-*.
set -euo pipefail

DEMO="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd -P)"
ROOT="$(dirname "$DEMO")"
STATE="$DEMO/.state"
APP=/tmp/dcxdemo          # what the pages show as folder: a link to demo/.state, so that no screenshot has your home folder in it
PORT=20790
API="http://127.0.0.1:$PORT/api"
WEB="$ROOT/dcx-ops-web/Src/Main"

die()  { printf 'error: %s\n' "$*" >&2; exit 1; }
say()  { printf '\033[1;36m==> %s\033[0m\n' "$*"; }
need() { command -v "$1" > /dev/null 2>&1 || die "$1 is not installed ($2)"; }
wait_for() { local what="$1" tries="$2"; shift 2; for _ in $(seq 1 "$tries"); do "$@" > /dev/null 2>&1 && return; sleep 1; done; die "$what did not come up"; }
answers() { curl -fs -o /dev/null --max-time 2 "$API/system/info"; }

[ "$(uname)" = Darwin ] || [ "$(uname)" = Linux ] || die "the demo needs macOS or Linux"
need docker "Docker Desktop, or docker-ce with the compose plugin"
need dotnet ".NET 8 SDK"
need node "Node.js 22 or newer"
need curl "used to talk to the app"
need ssh-keygen "OpenSSH"
docker info > /dev/null 2>&1 || die "Docker is not running"
if answers; then echo "The demo is already running: http://127.0.0.1:$PORT (demo/down.sh stops it)"; exit 0; fi
if [ -e "$APP" ] || [ -L "$APP" ]; then
  [ "$(readlink "$APP" || true)" = "$STATE" ] || die "$APP exists and is not from this demo"
fi

say "Files"
mkdir -p "$STATE"/{bin,config/projects,data,me/.screen,git,logs,ssh,tmp}
chmod 700 "$STATE/ssh" "$STATE/me/.screen"
ln -sfn "$STATE" "$APP"
[ -f "$STATE/config/local.config.json" ] || {
  cp "$DEMO/config/config.json" "$STATE/config/local.config.json"
  cp "$DEMO"/config/acme-*.json "$STATE/config/projects/"
}
mkdir -p "$STATE/projects" && cp -R "$DEMO/projects/." "$STATE/projects/"
mkdir -p "$STATE/projects/acme-shop/logs"

# A docker that only sees the containers of the demo: for the pages, and so that a click cannot stop anything else.
{ printf '#!/usr/bin/env bash\nexport DOCKER_CONFIG=%q DEMO_DOCKER_REAL=%q DEMO_DOCKER_SCOPE=dcxdemo-\n' "${DOCKER_CONFIG:-$HOME/.docker}" "$(command -v docker)"
  [ -z "${DOCKER_HOST:-}" ] || printf 'export DOCKER_HOST=%q\n' "$DOCKER_HOST"
  tail -n +2 "$DEMO/box/docker"; } > "$STATE/bin/docker"
chmod +x "$STATE/bin/docker"

[ -f "$STATE/ssh/acme" ] || ssh-keygen -q -t ed25519 -N '' -C acme-demo -f "$STATE/ssh/acme"
zone="$(readlink /etc/localtime 2> /dev/null | sed -n 's#.*/zoneinfo/##p' || true)"
export DEMO_TZ="${zone:-UTC}" DEMO_PUBLIC_KEY
DEMO_PUBLIC_KEY="$(cat "$STATE/ssh/acme.pub")"
printf 'DEMO_TZ=%s\nACME_LOGS=%s\n' "$DEMO_TZ" "$STATE/projects/acme-shop/logs" > "$STATE/projects/acme-shop/.env"
printf 'DEMO_TZ=%s\n' "$DEMO_TZ" > "$STATE/projects/acme-blog/.env"

# Two repositories for the page of the project: one is there, the other can be cloned with "Set up".
make_repo() { # folder, bare repository
  ( export GIT_CONFIG_GLOBAL=/dev/null GIT_CONFIG_NOSYSTEM=1
    cd "$1"; printf '.env\nlogs/\n' > .gitignore; git init -q -b main; git add -A
    git -c user.name=Acme -c user.email=demo@example.com commit -qm "First version"
    git clone -q --bare . "$2"; git remote add origin "$APP/git/$(basename "$2")" )
}
[ -d "$STATE/git/acme-shop.git" ] || make_repo "$STATE/projects/acme-shop" "$STATE/git/acme-shop.git"
if [ ! -d "$STATE/git/acme-mobile.git" ]; then
  mkdir -p "$STATE/tmp/acme-mobile" && echo "# Acme for iOS and Android" > "$STATE/tmp/acme-mobile/README.md"
  make_repo "$STATE/tmp/acme-mobile" "$STATE/git/acme-mobile.git"; rm -rf "$STATE/tmp/acme-mobile"
fi

say "Containers"
docker build -q -t dcxdemo-box -f "$DEMO/box/Dockerfile" "$DEMO" > /dev/null
docker compose -p dcxdemo-hosts -f "$DEMO/hosts/docker-compose.yml" up -d --quiet-pull
(cd "$STATE/projects/acme-shop" && docker compose -p dcxdemo-shop up -d --quiet-pull)
(cd "$STATE/projects/acme-blog" && docker compose -p dcxdemo-blog up -d)

say "Databases"
load() { # container, password, factor, extra file
  sql() { docker exec -i -e MYSQL_PWD="$2" "$1" mysql -h127.0.0.1 -uroot acme_shop "${@:3}"; }
  wait_for "$1" 120 sql "$1" "$2" -e 'SELECT 1'
  sql "$1" "$2" -Ne "SHOW TABLES LIKE 'orders'" | grep -q . && return
  { echo "SET @factor = $3, @today = '$(date +%Y-%m-%d\ %H:00:00)';"; cat "$DEMO/data/shop.sql"; [ -z "${4:-}" ] || cat "$DEMO/data/$4"; } | sql "$1" "$2" > /dev/null
}
load dcxdemo-mysql acme-demo-local 2
load dcxdemo-dev-mysql acme-demo-dev 3 dev-only.sql
load dcxdemo-prod-mysql acme-demo-prod 10
bucket() { docker exec dcxdemo-s3 sh -c 'mc alias set demo http://127.0.0.1:9000 "$MINIO_ROOT_USER" "$MINIO_ROOT_PASSWORD" && mc mb -p demo/acme-backups'; }
wait_for "the S3 storage" 30 bucket

# The hosts are containers of our own, so their keys are read from them: nothing has to be trusted on sight.
: > "$STATE/ssh/known_hosts"
for host in build:20793 dev:20794 prod:20795; do
  key() { docker exec "dcxdemo-host-${host%:*}" cat /etc/ssh/ssh_host_ed25519_key.pub; }
  wait_for "the host ${host%:*}" 30 key
  key | awk -v name="[127.0.0.1]:${host#*:}" '{ print name, $1, $2 }' >> "$STATE/ssh/known_hosts"
done

say "DCX Ops"
if [ ! -f "$WEB/wwwroot/index.html" ]; then
  need npm "Node.js 22 or newer"
  (cd "$ROOT/dcx-ops-client" && { [ -d node_modules ] || npm ci; } && npm run build)
fi
# Into a folder of its own: another instance may be running from the usual one.
dotnet build "$WEB" -c Release -v quiet --nologo --artifacts-path "$STATE/build"
dll="$(find "$STATE/build/bin" -name DcxOpsWeb.dll -print -quit)"
[ -n "$dll" ] || die "the build made no DcxOpsWeb.dll"

# A home folder of its own, and only the variables it needs: nothing of yours can be read, shown or changed.
tools_path="$(dirname "$(command -v dotnet)"):$(dirname "$(command -v node)")"
env -i HOME="$APP/me" TMPDIR="$APP/tmp" SCREENDIR="$APP/me/.screen" SHELL=/bin/bash BASH_SILENCE_DEPRECATION_WARNING=1 LANG=en_US.UTF-8 TERM=xterm-256color \
  PATH="$APP/bin:/usr/bin:/bin:/usr/sbin:/sbin:/usr/local/bin:/opt/homebrew/bin:$tools_path" \
  DCX_OPS_PORT="$PORT" DCX_OPS_CONFIG="$APP/config/local.config.json" DCX_OPS_DATA="$APP/data" \
  nohup "$(command -v dotnet)" "$dll" > "$STATE/logs/app.log" 2>&1 < /dev/null &
echo $! > "$STATE/app.pid"
wait_for "DCX Ops (see demo/.state/logs/app.log)" 60 answers
curl -fs -o /dev/null -X POST "$API/ssh/config"

if [ ! -f "$STATE/history.done" ]; then
  say "Some history"
  if node "$DEMO/history.mjs" "$API"; then touch "$STATE/history.done"; else echo "note: some of the history is missing, the rest of the demo works" >&2; fi
fi
printf '\nThe demo is up: http://127.0.0.1:%s\nStop it and remove everything: demo/down.sh\n' "$PORT"
