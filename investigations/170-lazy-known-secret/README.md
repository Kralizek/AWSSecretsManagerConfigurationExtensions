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

All 44 tests pass on .NET SDK 11.0.101 / runtime 11.0.1 (Microsoft.Extensions.* 11.0.0).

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

**Synchronous first access.** The fetch runs inside `TryGet`/`GetChildKeys`, which are synchronous. The library already does sync-over-async in `Load()`, but that runs once at startup on a dedicated path. On demand, it runs on whatever thread first reads the key. C09 blocks 32 thread-pool threads on the first fetch. It took about 1 s against a 50 ms simulated fetch, which suggests the thread pool had to grow before the fetch's continuation could run. This was observed once and not measured further. It is the main runtime risk to evaluate before committing to an API.

**When it helps.** It helps when nothing reads the target section during startup. Stock hosts do not read it (fact 14, C14–C15). An application defeats the benefit if it uses `ValidateOnStart` on the section (fact 15), reads it while composing services (fact 16), enumerates the whole configuration (`AsEnumerable`, `GetDebugView`, fact 9), or picks a target section that a host component reads (e.g. under `Logging` or `Kestrel`, fact 14).

**Other modes.** Not explored. KnownSecrets would need a target section per secret. Discovery has no namespace before `ListSecrets`, so fact 18 applies more strongly.

## Not covered

- Real AWS or LocalStack calls, latency numbers and Lambda cold-start measurements.
- `ChainedConfigurationProvider` scenarios other than what the stock hosts do internally.
- `Set` on the provider before the first fetch. The prototype's fetch replaces `Data`, so an earlier `Set` would be lost.
- netstandard2.0 behaviour. The facts were gathered on .NET 11 only.

## Possible next steps

1. Decide whether the C13 divergence and the move from start-up failures to first-read failures are acceptable.
2. Measure the synchronous first-access cost under concurrent load, and on Lambda if possible.
3. If both are acceptable, write a short design note covering the option name, the validation rules (`TargetSection` required, `KeyGenerator` restriction), the polling start point and the failure policy, before writing the implementation.
