# Benchmarks on this PC

Measured on an AMD Ryzen 5 8500G, Windows x64, .NET 10.0.15 Release, one thread, tiered compilation disabled. Each case ran 32 warm-up ticks and 240 timed ticks. Percentiles use nearest rank. All numbers below are from one run per workload. They describe this machine and these inputs. They are unsuitable as a worst-case latency guarantee.

```sh
dotnet run --project benchmarks/Inp.Bench -c Release
dotnet run --project benchmarks/Inp.Bench -c Release -- --network
```

## Recognition and delivery

All seats repeat press, hold, release, idle in sync. Each route has eight actions, four checks including double press, twelve ticks of retention and eight event slots. Timing covers `World.Advance` plus `Fanout.Expand` for shared groups. The harness verifies counts, order, seats, targets, generations, rule slots and tick after each measurement. It then saves a checkpoint, advances eight ticks, restores and repeats the eight ticks, requiring an identical digest.

| Players × units | Independent histories | Mean ms | p50 ms | p95 ms | p99 ms | Signals in 240 ticks |
|---|---:|---:|---:|---:|---:|---:|
| 16 local × 1 | 16 | 0.0045 | 0.0041 | 0.0078 | 0.0146 | 3,840 |
| 1,024 × 1 | 1,024 | 0.2643 | 0.2677 | 0.3567 | 0.4636 | 245,760 |
| 1 × 100 | 100 | 0.0262 | 0.0244 | 0.0394 | 0.0636 | 24,000 |
| 1,024 × 100 independent | 102,400 | 30.2224 | 30.3728 | 40.2324 | 45.4560 | 24,576,000 |
| 1,024 × 100 shared | 1,024 | 0.5555 | 0.5249 | 0.9443 | 1.1094 | 24,576,000 |

| Case | World bytes | One checkpoint including tag | Additional group and expansion buffers |
|---|---:|---:|---:|
| 16 local | 60,288 | 28,688 | 0 |
| 1,024 players | 3,858,432 | 1,830,992 | 0 |
| 100 independent units | 311,064 | 146,408 | 0 |
| 102,400 independent units | 318,529,536 | 149,839,952 | 0 |
| 102,400 units in 1,024 groups | 3,858,432 | 1,830,992 | 17,219,584 |

All five timed loops measured **zero managed bytes allocated** on the benchmark thread. Native storage is allocated at setup. The grouped case additionally reserves 16,384 bytes for audiences, 819,200 for recipients and 16,384,000 for up to two simultaneous signals per member. The table excludes input scratch, definitions, timings and the rest of the game.

At 60 Hz the entire tick has 16.67 ms. The 102,400-independent case alone exceeded that budget. Choose shared routing when every member is eligible for the same input decisions. A hundred independent units for one player is well within this test's budget. For heterogeneous armies, measure the actual number of distinct input histories, effects and rollback checkpoints before setting a game limit.

## Packet processing and rollback

A separate run sent a complete list for each of 1,024 seats every tick in descending seat order. Every list contained down, up, down, up. That is 4,096 ordered transitions and 4,096 signals per tick. Each route had eight actions, two checks and eight history entries across two ticks. This is a deliberately dense input stream. Its times include processing on both ends of the codec in one process.

| Stage | Mean ms | p50 ms | p95 ms | p99 ms |
|---|---:|---:|---:|---:|
| Encode, receive, store and retire history | 0.1724 | 0.1597 | 0.2661 | 0.3205 |
| Save start-of-tick checkpoint | 0.2205 | 0.2158 | 0.2489 | 0.3173 |
| Read ordered events and advance | 0.4331 | 0.4145 | 0.6097 | 0.7280 |
| Complete timed tick | **0.8260** | **0.7990** | **1.0838** | **1.2039** |

The world used 3,719,168 bytes. The eight-checkpoint ring used 13,468,288 bytes, the tape 983,096 bytes and input scratch 131,072 bytes. The warm loop allocated zero managed bytes. After measurement, a correction deleted one seat's four changes eight ticks back, then a second correction put them back. The harness verified the reduced signal count, replayed both times and recovered digest `727EA77F2042917D`.

The format used 143,360 bytes per match tick before transport overhead. At 60 Hz that is 8,601,600 bytes/s of aggregate inbound payload for the server under this stress pattern. Sending every seat's full stream to every client would multiply outbound cost. Batch and filter at the transport boundary according to the game's replication model. This measurement excludes sockets, network delay, packet loss, retransmission, game state replication, animation, physics and rendering.

See [simulation benchmark](../benchmarks/Inp.Bench/Program.cs) and [network benchmark](../benchmarks/Inp.Bench/NetworkBench.cs) for the exact workloads.
