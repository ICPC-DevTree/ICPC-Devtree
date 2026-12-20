FROM judge0/compilers:1.4.0 AS isolate-build
USER root
ARG TARGETARCH
RUN test "$TARGETARCH" = "amd64" || { echo "The bundled isolate build currently supports amd64 only (got $TARGETARCH)." >&2; exit 1; } \
	&& sed -i 's|http://deb.debian.org/debian|http://archive.debian.org/debian|g; s|http://security.debian.org/debian-security|http://archive.debian.org/debian-security|g' /etc/apt/sources.list \
	&& apt-get -o Acquire::Check-Valid-Until=false update \
	&& apt-get install -y --no-install-recommends git libcap-dev libsystemd-dev pkg-config \
	&& rm -rf /var/lib/apt/lists/*
# v2.2.1 is pinned to its commit: a moved or re-created tag (or a tampered mirror) fails the build instead of shipping unreviewed code as setuid root.
ARG ISOLATE_COMMIT=9c84554464d2aa9161a424e70af67f4210a12c45
RUN git clone --depth 1 --branch v2.2.1 https://github.com/ioi/isolate.git /tmp/isolate \
	&& test "$(git -C /tmp/isolate rev-parse HEAD)" = "$ISOLATE_COMMIT" \
	&& make -C /tmp/isolate -j2 isolate isolate-cg-keeper CFLAGS_EXTRA=-DSYS_quotactl_fd=443 \
	&& install -D -m 4755 /tmp/isolate/isolate /usr/local/bin/isolate \
	&& install -D -m 0755 /tmp/isolate/isolate-cg-keeper /usr/local/sbin/isolate-cg-keeper

FROM judge0/judge0:1.13.1
USER root
COPY --from=isolate-build /usr/local/bin/isolate /usr/local/bin/isolate
COPY --from=isolate-build /usr/local/sbin/isolate-cg-keeper /usr/local/sbin/isolate-cg-keeper
COPY configure-isolate-cgroups.sh /usr/local/sbin/configure-isolate-cgroups
COPY docker-entrypoint.sh /api/docker-entrypoint.sh
RUN printf '%s\n' \
	'# Isolate cgroup v2 configuration for the local Judge0 runtime' \
	'box_root = /var/local/lib/isolate' \
	'lock_root = /run/isolate/locks' \
	'cg_root = auto:/run/isolate/cgroup' \
	'first_uid = 60000' \
	'first_gid = 60000' \
	'num_boxes = 1000' > /usr/local/etc/isolate \
	&& sed -i 's/@cgroups = .*/@cgroups = "--cg"/; /submission.enable_per_process_and_thread_time_limit ?/d' /api/app/jobs/isolate_job.rb \
	&& sed -i 's/\r$//' /api/docker-entrypoint.sh /usr/local/sbin/configure-isolate-cgroups \
	&& chmod 0755 /api/docker-entrypoint.sh /usr/local/sbin/configure-isolate-cgroups
USER judge0
