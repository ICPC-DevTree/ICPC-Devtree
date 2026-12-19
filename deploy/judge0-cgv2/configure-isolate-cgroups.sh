#!/bin/sh
set -eu

cgroup_path=$(sed -n 's/^0:://p' /proc/self/cgroup)
if [ -z "$cgroup_path" ] || [ "$cgroup_path" = / ]; then
  echo "Could not determine this worker's cgroup v2 path." >&2
  exit 1
fi

cg_root="/sys/fs/cgroup$cgroup_path"
if [ ! -f "$cg_root/cgroup.procs" ] || [ ! -w "$cg_root/cgroup.subtree_control" ]; then
  echo "Worker cgroup is not writable: $cg_root" >&2
  exit 1
fi

mkdir -p "$cg_root/manager"
for pid in $(cat "$cg_root/cgroup.procs"); do
  if ! printf '%s\n' "$pid" > "$cg_root/manager/cgroup.procs"; then
	if [ -d "/proc/$pid" ]; then
	  echo "Could not move active worker process $pid into its manager cgroup." >&2
	  exit 1
	fi
  fi
done

if ! printf '+cpu +memory +pids\n' > "$cg_root/cgroup.subtree_control"; then
  echo "Could not enable cpu, memory, and pids controllers for $cg_root." >&2
  exit 1
fi

sed -i "s|^cg_root = .*|cg_root = $cg_root|" /usr/local/etc/isolate
box_id=902
isolate --cg -b "$box_id" --init
if [ ! -r "$cg_root/box-$box_id/memory.max" ]; then
  isolate --cg -b "$box_id" --cleanup || true
  echo "Isolate did not expose cgroup v2 memory limits." >&2
  exit 1
fi
isolate --cg -b "$box_id" --cleanup
echo "Isolate cgroup v2 delegation ready for $cg_root."
