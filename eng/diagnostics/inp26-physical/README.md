# INP #26 physical Linux study

This is a manual, explicitly started, read-only-source comparison of stock d5c489f080b7f17c5cfe6a2a6afd038ef38ac3de and draft 0d6f3349a86020a3dce171a5c9cbf8ec01495837. It changes no product, test, package, branch, Studio pin or workflow. Native Unity correctness is a separate gate; this is not a Unity test. **Start only when all existing physical-host reservations and other workloads have finished.** Virtual machines cannot qualify dedicated physical performance.

## Packet: six regular files in one directory

| Filename | Source | Git blob | SHA256 |
|---|---|---|---|
| run.py | operator included in this packet; 37,149 bytes | 5495248b6ea8aa7ae2d1eed119c0fede79895784 | d5cc498802d15c82777e1c1f9382cf0c8d180867602ce60cf957fbb1777c6b08 |
| verify.py | unchanged public helper at 83ee2fe3f4a8fb6abd7954c7d69849947d968dc9, eng/diagnostics/inp26-active-group/verify.py | f6808d53df81221f2fdef65659292c40e73aceaf | f94564bd9c0b7a181fa8211201987929411206ae38079b4582f6195d332905b5 |
| manifest.json | same public helper | fd52283ffcd0c7dd650bc131b7c2502a7caac11 | 548ce6c5ba20ca607112ee7350d6216ad6dcf190511601f3c3888a818d8d82c7 |
| Program.cs | matched timing probe R2 included in this packet, NOT the untimed helper Program.cs | f7e942162f8cbcc06b9cbbf2edcd19c80682bbf2 | 0915463fbeed8167f08aedeec701bdceaab2c7263721cba71b95c18be0757bba |
| GroupLossBench.csproj | unchanged public helper project | 302d2996ab991165042caede6a2ab384380196d2 | d12bc0f96644e5207c1da49ae3a965775cf98ffdf02c00cd08827633f1f09689 |
| README.md | this portable guide | seal provided with packet | seal provided with packet |

The public helper's first-push workflow/verify.py main is **untimed only**. Do not run it, dispatch any workflow, or change its contents. This operator imports the exact pinned helper source without executing its main, reusing the source/build/SDK/compiler/session/receipt functions. Both ordinary recognition and network benchmarks are compiled from the actual unchanged repo project, Program.cs and NetworkBench.cs; the common benchmark driver references the exact prebuilt stock product. Neither ordinary source nor its csproj is modified. Only the already-authored R2 group-cost driver collects the two grouped comparison cohorts. No new package dependencies.

## One explicit command

Linux x64 physical machine with cgroup v2, ordinary non-root user, Python 3.9+, Git, systemd-detect-virt, and a dedicated unmodified official .NET SDK 10.0.405 installation with only .NET / ASP.NET 10.0.16 runtimes. The operator checks the same actual SDK/runtime/compiler/reference/analyzer identities as the successful hosted comparison. No automatic SDK installation, version substitution, global settings changes or shared cache use. At least 5,450,000 KiB available RAM/cgroup headroom during every guarded command and 8 GiB free space on the output filesystem; disposable stage cap 2 GiB. Use a short absolute new output directory under an owned directory (Linux SDK/IPC path guard), not a source checkout and not the SDK directory.

Optional parser-only check, which needs no SDK or source and does not launch a managed or Git process:

```sh
python3 -I -B run.py --self-test
```

Then, **only if the physical reservation is free**, run this once in the packet directory, using the actual dedicated SDK and a nonexistent output path:

```sh
python3 -I -B run.py --sdk "$HOME/.dotnet405" --output "$HOME/i26-proof" --physical-idle
```

The command fetches only the two exact public commit objects from https://github.com/IAFahim/inp.git into a new dedicated bare Git repository under the output directory. It does not use local clones, alternate or partial object stores, credentials, existing Git settings or remote writes. The bare repository has no remote or promisor configuration. Any missing pin or unexpected environment is HOLD, not an invitation to substitute moving main. If the PR/main move, these results are for the frozen pair only; the reviewer must decide relevance before merge.

The command owns one exclusive sibling lock, builds both products and the two common driver images first (no compiler in measured pairs), checks source and SDK/host/compiler custody, waits two seconds and requires at least 90% idle on each affinity CPU before each process, rejects VM/container/hypervisor, other Unity/.NET/benchmark processes, changed CPU affinity/governor and steal. It does not alter governors, pin CPUs, change JIT/GC flags, or claim to exclude every possible OS interruption. An explicit physical quiet-host attestation and exclusive reservation are required. Same release, single-thread ordinary benchmark, tiering explicitly disabled and workstation GC, no profiling, no other build. Runtime host traces bind entry and actual TPA paths before/after each process; identity tracing is enabled equally in both arms, and the original internal timed intervals are unchanged. The inherited existing process watchdog remains active in both arms; it is not part of the workload or a claim of noise-free execution.

Exactly five ordered pairs AB BA AB BA AB, ten arm receipts, thirty fresh benchmark console processes:
- unchanged official recognition benchmark: five workloads
- unchanged official network benchmark: four stage reports
- R2 group benchmark: five semantic checks, then Plain1024 and Active1024, 32 warm / 240 timed ticks each. Reuse/Separate/Reset are never timed; stock Reuse must lose the known 32 releases and fixed must recover them. All full workload signals, logical fingerprints, same-arm replay fingerprints and storage sizes match pre-established expectations. Actual warm allocations must be zero in all timed paths.

Raw group rows: 490 lines per process, all 480 TICK samples, exact sequential indices, phases, counts and exit/terminal. Existing benchmarks use their own mean/p50/p95/p99 output. The operator checks exact size/count/digest/replay/caller-thread managed allocation gates and prints each pair's timing comparisons; it does not choose a performance threshold or report whole-frame/native allocation/transport performance. Plain phase3–5 partitions are phase controls, not actual group age. Active uses a real continuing loser and new slot activation. The original official dense adverse result must not be dropped.

A content, process, host, graph, command, source, resource or quiet gate failure retains all receipts and the lock, exits nonzero and stops; do not remove the lock, retry, change source or lower a gate without review. Valid slower results complete the predeclared study and are retained. A prior hosted functionally matched result is not timing credit.

## Return evidence

On exit 0, the only complete terminal is the final line `INP26_PHYSICAL_CONTENT_MATCHED_COST_NOT_ADJUDICATED` plus valid `receipts/study.json`, ten ordered arm JSONs, build/owner/SDK receipts and all exact raw command evidence under work/raw. The terminal binds the actual executed run.py SHA256 (compare the exact packet pin above), all command terminal receipts, both product/driver build receipts and each arm JSON. Report all five pair results, including slow and adverse rows; no cherry-picking or reroll. A HOLD or missing terminal is not qualified timing. Keep output and source archives intact for the reviewer. Provide the retained result directory through the approved evidence channel; do not post raw host paths or environment data publicly. The study JSON alone is a convenient sanitized summary, not a substitute for retained raw custody. The maintainer decides whether actual measured tradeoffs qualify. Native tester and final merge remain separate.

## Verification scope of this packet

Actual prior untimed run 53134761464 / job 164539014189, verified ZIP SHA544d04f2..., ran the exact source arms and same full semantic group workloads. New run.py passed Python AST and 4 positive / 13 negative pure parser controls including both stock/fixed, bad control, wrong hash/path/clock/tick/order/layout, nonzero warm allocation, additional row. Exact documented ordinary x64 world/checkpoint sizes independently recalculated from current World/Contracts structure sizes; no managed command, new SDK install, physical run, native run or public action has been performed on this packet. The ordinary project-reference graph and generated compiler path are strict prospective checks, not observed new build evidence. 
