<!-- README.md: node prerequisites for the Browser engine seccomp profile (build-browser-engine, BE-C39). -->
# agent-runner-browser.json

Allow-list seccomp profile (containerd/moby default, `defaultAction: SCMP_ACT_ERRNO`) plus unconditional `clone`, `clone3`, `unshare`, `setns`, which Chromium's
user-namespace sandbox needs (same additions as Playwright's published `seccomp_profile.json`). `io_uring_*`, `userfaultfd`, `bpf`, `perf_event_open`,
`keyctl`/`add_key`/`request_key` and the mount family are absent, so denied. Used only through `infra/k8s/components/browser-engine`; base uses `RuntimeDefault`.

## Node prerequisites
- Install the file on every node that can run the Runner, at `<kubelet root>/seccomp/profiles/agent-runner-browser.json` (referenced as `profiles/agent-runner-browser.json`).
- Unprivileged user namespaces enabled: `user.max_user_namespaces > 0` (sysctl).
- Ubuntu 24.04 nodes: set `kernel.apparmor_restrict_unprivileged_userns=0`, or give Chromium an AppArmor profile that allows `userns`.
- OpenShift: a custom SCC must permit the Localhost seccomp profile and the added capability SYS_CHROOT for the Runner's service account.
- Capability: the pod keeps `drop: [ALL]` but the component adds back `SYS_CHROOT`, which Chromium's namespace sandbox needs (verified: without it the zygote dies at `sys_chroot`).
- Medium term: prefer `hostUsers: false` (Kubernetes user namespaces) with `RuntimeDefault`, which removes the need for this file.
- Never `Unconfined`, never `--no-sandbox`.
