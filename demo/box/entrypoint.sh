#!/usr/bin/env bash
# A "remote" host of the demo: sshd for the user demo. DEMO_ROLE: build | dev | prod.
home="$(getent passwd demo | cut -d: -f6)"

mkdir -p "$home/.ssh"
printf '%s\n' "$DEMO_PUBLIC_KEY" > "$home/.ssh/authorized_keys"
chown -R demo "$home/.ssh" && chmod 700 "$home/.ssh" && chmod 600 "$home/.ssh/authorized_keys"

if [ -S /var/run/docker.sock ]; then
  gid="$(stat -c %g /var/run/docker.sock)"
  group="$(getent group "$gid" | cut -d: -f1)"
  [ -n "$group" ] || { group=dockersock; addgroup -g "$gid" "$group"; }
  addgroup demo "$group"
fi
printf 'DEMO_DOCKER_REAL=/usr/libexec/docker-real\nDEMO_DOCKER_SCOPE=dcxdemo-%s-\n' "$DEMO_ROLE" > /etc/dcxdemo-docker

ssh-keygen -A > /dev/null
cat > /etc/ssh/sshd_config <<'CONF'
PermitRootLogin no
PasswordAuthentication no
KbdInteractiveAuthentication no
MaxSessions 50
MaxStartups 100
PrintMotd no
Subsystem sftp internal-sftp
CONF

if [ "$DEMO_ROLE" != build ]; then
  mkdir -p /srv/apps/acme-shop/logs && chown demo /srv/apps/acme-shop/logs
  su demo -c "LOG_DIR=/srv/apps/acme-shop/logs DEMO_ENV=$DEMO_ROLE QUIET=1 exec node /srv/apps/acme-shop/services/acme.mjs web api" &
fi
exec /usr/sbin/sshd -D -e
