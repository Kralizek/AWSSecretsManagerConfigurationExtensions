# Investigation: on-demand loading of a known secret (#170)

Status: exploratory. Nothing here changes the library or its public API.

Scope: `AddSecretsManagerKnownSecret` with an explicit `KeyMapping.TargetSection`, as suggested in the issue.

## How to run

```bash
cd investigations/170-lazy-known-secret/Smoke
dotnet test --logger "console;verbosity=detailed"
```

The project is deliberately not part of `SecretsManager.slnx`, so the root `dotnet build`/`dotnet test` and CI are unaffected.
It has its own `Directory.Packages.props` so it can use the ASP.NET Core shared framework without adding packages to the library's central list.

Contents:

| File | Purpose |
|------|---------|
| `Smoke/SpyProvider.cs` | Provider that records every `Load`/`TryGet`/`GetChildKeys`/`Set` call. Used to observe the configuration system. |
| `Smoke/LazyPrototypeProvider.cs` | Throwaway prototype of the proposed semantics. Not a design proposal. |
| `Smoke/A_ConfigurationSystemFacts.cs` | How `Microsoft.Extensions.Configuration` 11.0 calls providers. |
| `Smoke/B_HostStartupFacts.cs` | What a stock generic host and `WebApplication` read during build/start/stop. |
| `Smoke/C_PrototypeSmokeTests.cs` | The issue's expected outcomes, checked against the prototype. |
| `Smoke/D_LibraryFacts.cs` | Properties of the current KnownSecret provider that matter here, plus one end-to-end test through the real provider. |
| `Smoke/E_EmulatorCoverage.cs` | Probes every Secrets Manager call and option path the library uses against local emulators. Ignored unless `SM_EMULATORS` is set. |
| `FirstAccessBench/` | Benchmark of the synchronous first fetch under concurrent readers. `run.sh` runs the matrix, `summarize.py` produces `results.md` from `results.jsonl`. |

All 44 tests in A–D pass on .NET SDK 11.0.101 / runtime 11.0.1 (Microsoft.Extensions.* 11.0.0). With both emulators configured, all 80 tests pass (E runs 18 probes per emulator).

### Emulator

```bash
# LocalStack: the `latest` image exits without LOCALSTACK_AUTH_TOKEN; the `4` tag (4.14.0, community) does not need one.
docker run -d --name localstack -p 4566:4566 -e SERVICES=secretsmanager localstack/localstack:4
# moto (no account needed)
pip install "moto[server]==5.2.7" && moto_server -p 5000 &

cd Smoke && SM_EMULATORS="localstack=http://localhost:4566;moto=http://localhost:5000" dotnet test
cd ../FirstAccessBench && URL=http://localhost:4566 ./run.sh && python3 summarize.py > results.md
```

## Facts

Each fact is backed by the test named in brackets.

### Configuration system

1. `ConfigurationBuilder.Build()` calls `Load()` once on every provider. [A01]
2. `ConfigurationManager` (what `WebApplicationBuilder.Configuration` and `HostApplicationBuilder.Configuration` are) calls `Load()` as soon as a source is added. Adding a later source does not call `Load()` again on providers already added. [A02, A03]
3. The indexer asks providers from last to first and stops at the first hit. A key supplied by a later provider never reaches an earlier one. [A04]
4. A lookup for a key no later provider has reaches every provider, whatever the key. The provider gets only the key string, and it arrives with the caller's casing. A prefix check therefore has to be case-insensitive and path-aware. [A05, A06]
5. `GetSection(path)` makes no provider calls. Provider calls happen only when the section is read or enumerated. [A07]
6. `GetChildren()` on any path calls `GetChildKeys(earlierKeys, path)` on every provider, related or not. Root enumeration passes `null`. [A08, A09]
7. `Exists()` reads the section's value, then enumerates its children. [A10]
8. Binding a section (`Get<T>`/`Bind`) only reads that section and its descendants. [A11]
9. `AsEnumerable()` and `GetDebugView()` walk the whole tree, including every descendant of the target section. [A12, A13]
10. `IConfigurationRoot.Reload()` calls `Load()` on every provider. [A14]
11. The indexer setter calls `Set` on every provider. [A15]
12. `services.Configure<T>(section)` binds when `IOptions<T>.Value` is first read, not when `IOptions<T>` is resolved. [A16]
13. An exception thrown from `TryGet` reaches the caller of the indexer unchanged. [A17]

### Host startup

14. With the provider added last (highest precedence, the usual place for secrets), a generic host build/start/stop sends only these to it: `Logging:*`, `Metrics`, `servicesStartConcurrently`, `servicesStopConcurrently`, `shutdownTimeoutSeconds` and `startupTimeoutSeconds`. `WebApplication` also sends `Kestrel:*`, `AllowedHosts`, `urls`, `http_ports`, `https_ports`, `preferHostingUrls`, `DisableCsrfProtection` and `ForwardedHeaders_Enabled`. Neither host enumerates the root. [B01, B02; run with detailed verbosity to see the list]
15. `ValidateOnStart()` on options bound to the target section reads that section during `StartAsync`. [B03]
16. Reading the section while services are being composed (e.g. `builder.Configuration.GetSection(...).Get<T>()`) reads it immediately. [B04]

### Current KnownSecret provider

17. The provider fetches in `Load()` (sync-over-async in `SecretsManagerConfigurationProviderBase.Load`). It also starts polling there when `ReloadInterval` is set. [D04; `SecretsManagerConfigurationProviderBase.cs`]
18. Without `TargetSection`, keys are rooted at `GetSecretValueResponse.Name`, not at the configured secret id. If the id is an ARN, the provider cannot know the key namespace until after the fetch. [D01]
19. With `TargetSection` and the default `KeyGenerator`, every key lands under `TargetSection:`. This holds for JSON and scalar secrets, with `PrefixJsonKeysWithSecretName` true or false. [D02]
20. A custom `KeyGenerator` can put keys outside `TargetSection`. [D03]

## Prototype results

The prototype's rules: `Load()` does nothing until first use and re-fetches after it. `TryGet` outside the target section returns "not found". `GetChildKeys` for the root or an ancestor of the target synthesizes the next path segment. Anything at or under the target triggers one serialized fetch. Failures are not cached. Keys outside the target section are rejected.

| Expectation from the issue | Result | Test |
|---|---|---|
| Build does not call Secrets Manager | holds | C01, C15, C14 |
| Unrelated lookups and enumerations do not fetch | holds, including ancestor values and the string-prefix trap `KeyRingX` | C02 |
| Root and ancestor enumeration expose the path without fetching | holds | C03 |
| First relevant access fetches once, then uses the snapshot | holds | C04, C05 |
| Whole-tree enumeration matches eager loading | holds (fetches) | C06 |
| Precedence preserved in both directions | holds; keys shadowed by a later provider are never fetched | C07, C08 |
| Concurrent first access fetches once | holds (32 readers, 1 fetch) | C09 |
| Fetch failure surfaces, next access retries | holds; unrelated reads keep working | C10 |
| Explicit reload | before first use: no fetch; after: re-fetches | C11 |
| Stock web host lifecycle does not fetch | holds, with the real provider and a mocked client: 0 `GetSecretValue` calls through `StartAsync`, 1 after two reads | C14, D05 |

## Findings against the design questions

**Load / TryGet / GetChildKeys.** All three can be answered from the target path alone until a read reaches the target subtree (facts 4–6, C02–C03). The only divergence from eager loading the tests found is C13. Before the first fetch, the target's ancestors appear to exist even if the secret turns out to be empty, so the root lists `Auth` where eager loading lists nothing. `Exists()` on the target section itself still fetches and then matches eager loading. Whether this is acceptable is a judgment call. It needs documenting either way.

**Is an explicit target section necessary?** Yes, as far as these tests show. Without it the namespace depends on the response (fact 18), so the provider cannot tell a relevant key from an unrelated one without fetching. With it, the default mapping guarantees the namespace (fact 19). A custom `KeyGenerator` breaks that guarantee (fact 20). Keys outside the section have to be rejected after the fetch (the prototype throws, C12), or the combination has to be refused at configuration time.

**Precedence.** It is preserved because the configuration root, not the provider, decides precedence (fact 3). On-demand loading makes this cheaper: keys overridden by a later source never cause a fetch (C07).

**Concurrency, failures, retries.** A double-checked lock gives a single fetch under concurrent first access (C09). Not caching failures lets the next access retry (C10). Open points:
- The failure surfaces at an arbitrary read site, possibly inside a request or options binding (fact 13), not at startup. That is a behavioural change from today's fail-fast `Load()` and needs to be explicit in docs.
- Should repeated failures be throttled? The prototype retries on every access.
- `optional`-style behaviour (missing secret → empty section) is not explored here.

**Explicit reload and polling.** `IConfigurationRoot.Reload()` calls `Load()` on every provider (fact 10). Keeping `Load()` a no-op before first use avoids an unwanted fetch (C11). Polling is currently started in `Load()` (fact 17). With on-demand loading it would have to start after the first successful fetch, or the deferral is undone after one interval. The prototype does not implement polling. Whether `OnReload()` should fire on the first fetch is undecided. No test needed it: anything bound to the section reads through the provider and triggers the fetch anyway.

**Synchronous first access.** The fetch runs inside `TryGet`/`GetChildKeys`, which are synchronous. The library already does sync-over-async in `Load()`, but that runs once at startup on a dedicated path. On demand, it runs on whatever thread first reads the key. Under concurrent first reads this stalls the thread pool; see [First-access cost under concurrent load](#first-access-cost-under-concurrent-load). It is the main runtime risk of the feature.

**When it helps.** It helps when nothing reads the target section during startup. Stock hosts do not read it (fact 14, C14–C15). An application defeats the benefit if it uses `ValidateOnStart` on the section (fact 15), reads it while composing services (fact 16), enumerates the whole configuration (`AsEnumerable`, `GetDebugView`, fact 9), or picks a target section that a host component reads (e.g. under `Logging` or `Kestrel`, fact 14).

**Other modes.** Not explored. KnownSecrets would need a target section per secret. Discovery has no namespace before `ListSecrets`, so fact 18 applies more strongly.

## Emulator coverage

LocalStack 4.14.0 (community) and moto 5.2.7 both pass all 18 probes in `E_EmulatorCoverage.cs`, each run through the library's public `AddSecretsManager*` methods:

- `GetSecretValue`: by name, full ARN and partial ARN; `VersionStage = AWSPREVIOUS` through `ConfigureSecretValueRequest`; scalar and binary-only secrets; a missing secret (`MissingSecretValueException`); a secret scheduled for deletion (`InvalidRequestException`).
- `BatchGetSecretValue` with `SecretIdList`: mixed names and ARNs, more than 20 ids (chunked), a missing id reported in `Errors` (surfaced as `AggregateException` containing `MissingSecretValueException`).
- `ListSecrets`: `Name` filters, `NextToken` paging (`MaxResults = 10` over 45 secrets gives 5 pages), secrets scheduled for deletion excluded.
- Discovery mode with and without batch fetch; KnownSecrets with and without batch fetch.

What the emulators do not cover: IAM enforcement (`AccessDeniedException`), throttling, KMS decryption failures, TLS, and realistic latency. A warm `GetSecretValue` takes about 2 ms on LocalStack and 3 ms on moto, so the benchmark injects latency instead of relying on the emulator.

## First-access cost under concurrent load

Setup (`FirstAccessBench/`):
- The real `SecretsManagerKnownSecretConfigurationProvider` runs behind the prototype, fetching through `ForceReloadAsync`, with an AWS SDK client pointed at LocalStack.
- N thread-pool work items, queued at the same moment, each read one key of the secret, a stand-in for N requests arriving at a freshly started server. The measured time runs from the burst start until every reader has its value.
- Each sample runs in a fresh process, so thread-pool growth from one sample cannot help the next. Release build, 4 cores, so the default minimum is 4 worker threads, on .NET 11.0.1.
- A `DelegatingHandler` adds 0 or 100 ms to every HTTP request, as a stand-in for the network round trip.
- Each cell is the median of 3 samples. Full table: `FirstAccessBench/results.md`; raw data: `results.jsonl`.

Strategies for readers that arrive while the first fetch is in flight (`FirstAccessWait` in the prototype):
- `lock`: all readers enter a lock, and the holder blocks on the fetch.
- `locktaskrun`: as `lock`, but the holder runs the fetch through `Task.Run`.
- `sharedtask`: the first reader starts the fetch with `Task.Run`, and every reader blocks on that one task.

Time until every reader has its value, with 100 ms injected per request:

| N | eager | `lock` | `locktaskrun` | `sharedtask` | `lock`, min worker threads N+8 |
|---:|---:|---:|---:|---:|---:|
| 1 | 253 ms in `Build()`, then 0.9 ms | 272 ms | 274 ms | 286 ms | |
| 4 | 1.3 ms | 267 ms | 284 ms | 269 ms | |
| 8 | 1.4 ms | 3.6 s | 4.0 s | 280 ms | |
| 16 | 1.3 ms | 11.1 s | 11.1 s | 441 ms | 269 ms |
| 32 | 1.6 ms | 25.6 s | 25.1 s | 2.4 s | |
| 64 | 1.6 ms | 53.6 s | 54.6 s | 9.8 s | 248 ms |
| 128 | 1.4 ms | not run | not run | 25.9 s | |
| 256 | 1.2 ms | not run | not run | 57.9 s | 255 ms |

With 0 ms injected, the results for N ≥ 8 are within a few percent of these; see `results.md`.

Observations:
- **One reader:** the first read costs what eager loading costs in `Build()`. On-demand loading moves the fetch to first use; it does not make it cheaper. With the SDK prewarmed by an unrelated call, the first fetch takes 123 ms instead of 272 ms. About 150 ms of a cold fetch is therefore SDK and JIT warm-up, which a real Lambda cold start would also pay.
- **More readers than worker threads:** with `lock` and `locktaskrun`, every worker thread ends up blocked in `TryGet`. The fetch's continuation cannot run until the pool adds a thread, and it adds roughly one per second. The pool size after each burst is N+1, and the stall grows by about 0.9 s per extra reader. Moving the fetch onto `Task.Run` does not help, because the other readers still hold their threads on the lock.
- **Shared task:** blocking on one shared `Task` degrades much more slowly, presumably because the runtime injects threads faster for threads blocked on a `Task` than for threads blocked on a lock. That is an inference consistent with the numbers, not a verified mechanism. It still reaches about 10 s at N = 64 and 58 s at N = 256.
- **Raised minimum:** with the thread pool's minimum above N, the stall disappears at every N tested. This is an application-wide setting (`ThreadPool.SetMinThreads` or `System.Threading.ThreadPool.MinThreads`) that the library should not change.

Implications:
- In an execution environment that handles one invocation at a time, such as a classic Lambda function, the relevant row is N = 1. On-demand loading costs the same as eager loading there, and saves the call entirely when the secret is not needed, which is the case the issue describes.
- A server that takes a burst of concurrent requests right after starting can stall for seconds to minutes if those requests are the first to read the secret. An implementation should use the shared-task wait. Its documentation should name this risk and the min-threads workaround.

## Not covered

- Real AWS calls and measurements inside Lambda. Latency is injected; TLS setup and credential resolution against real endpoints are not part of the cold-fetch numbers.
- A real Kestrel server under load. The benchmark queues work items directly on the thread pool, which is where Kestrel dispatches requests, but it does not exercise the HTTP stack.
- Machines with more cores. The stall begins once readers outnumber worker threads, and the default minimum equals the processor count.
- `ChainedConfigurationProvider` scenarios other than what the stock hosts do internally.
- `Set` on the provider before the first fetch. The prototype's fetch replaces `Data`, so an earlier `Set` would be lost.
- netstandard2.0 behaviour. The facts were gathered on .NET 11 only.

## Possible next steps

1. Decide whether the C13 divergence and the move from start-up failures to first-read failures are acceptable.
2. Measure on Lambda (cold start with and without on-demand loading) if the feature goes ahead. Concurrent first access has been measured; see above.
3. If both are acceptable, write a short design note covering the option name, the validation rules (`TargetSection` required, `KeyGenerator` restriction), the polling start point and the failure policy, before writing the implementation.
