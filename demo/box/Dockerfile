# One image for everything the demo pretends to be: the "remote" hosts (sshd, screen) and the services of Acme (node).
FROM alpine:3.20
RUN apk add --no-cache bash coreutils procps util-linux ncurses-terminfo-base openssh-server screen nodejs tzdata docker-cli \
 && mv /usr/bin/docker /usr/libexec/docker-real \
 && adduser -D -s /bin/bash demo && sed -i 's/^demo:!/demo:*/' /etc/shadow \
 && mkdir -p /srv/apps /root/.screen && ln -s /srv/apps "$(getent passwd demo | cut -d: -f6)/projects"
COPY box/docker /usr/bin/docker
COPY box/entrypoint.sh /entrypoint.sh
COPY projects /srv/apps
RUN chmod +x /usr/bin/docker /entrypoint.sh && chown -R demo /srv/apps
