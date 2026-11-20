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
- Capability: the pod keeps `drop: [ALL]` but the component adds back `SYS_CHROOT`. The reason is the seccomp profile, not the capability itself: the profile's capability-gated rule (`includes.caps: [CAP_SYS_CHROOT]`) is what allows Chromium's namespace sandbox to call `chroot()`, and containerd and moby drop that rule when the container lacks the capability (verified: without it the zygote dies at `sys_chroot`). Inside the new user namespace Chromium has a full capability set regardless. The capability is never effective for the non-root Runner under `no_new_privileges`, so adding it grants the Runner no chroot power; it only keeps that rule in force.
- Medium term: prefer `hostUsers: false` (Kubernetes user namespaces) with `RuntimeDefault`, which removes the need for this file.
- Never `Unconfined`, never `--no-sandbox`.
