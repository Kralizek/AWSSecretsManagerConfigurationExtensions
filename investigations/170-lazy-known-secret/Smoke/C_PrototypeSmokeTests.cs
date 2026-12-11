using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

using NUnit.Framework;

namespace Investigation.LazyKnownSecret;

/// <summary>
/// Smoke tests for the semantics proposed in issue #170, run against a throwaway prototype
/// (<see cref="LazyPrototypeProvider"/>) rather than the library.
/// </summary>
[TestFixture]
public class C_PrototypeSmokeTests
{
    private const string Target = "Auth:Integrations:KeyRing";

    private static IDictionary<string, string?> Secret() => new Dictionary<string, string?>
    {
        [$"{Target}:Primary"] = "p",
        [$"{Target}:Secondary"] = "s",
        [$"{Target}:Keys:0"] = "k0",
        [$"{Target}:Keys:1"] = "k1",
    };

    private static LazyPrototypeProvider NewLazy(Func<IDictionary<string, string?>>? fetch = null)
        => new(Target, _ => Task.FromResult((fetch ?? Secret)()));

    private static IConfigurationRoot Build(IConfigurationProvider secretProvider, IDictionary<string, string?>? before = null, IDictionary<string, string?>? after = null)
    {
        var builder = new ConfigurationBuilder();
        builder.AddInMemoryCollection(before ?? new Dictionary<string, string?> { ["App:Name"] = "demo", ["Auth:Mode"] = "jwt" });
        builder.Add(new ProviderSource(secretProvider));
        builder.AddInMemoryCollection(after ?? new Dictionary<string, string?>());
        return builder.Build();
    }

    private static IConfigurationRoot BuildEager(IDictionary<string, string?>? before = null, IDictionary<string, string?>? after = null)
    {
        var eager = new ConfigurationBuilder().AddInMemoryCollection(Secret()).Build().Providers.Single();
        return Build(eager, before, after);
    }

    [Test]
    public void C01_Build_does_not_fetch()
    {
        var lazy = NewLazy();
        Build(lazy);
        Assert.That(lazy.FetchCount, Is.Zero);
    }

    [Test]
    public void C02_Unrelated_lookups_do_not_fetch()
    {
        var lazy = NewLazy();
        var config = Build(lazy);

        _ = config["App:Name"];
        _ = config["Missing:Key"];
        _ = config["Auth:Mode"];                     // sibling of an ancestor
        _ = config["Auth:Integrations"];             // ancestor value
        _ = config["Auth:Integrations:KeyRingX"];    // shares a string prefix, not a path prefix
        _ = config.GetSection("App").GetChildren().ToList();
        _ = config.GetSection("Missing").Get<Dictionary<string, string>>();

        Assert.That(lazy.FetchCount, Is.Zero);
    }

    [Test]
    public void C03_Ancestor_and_root_enumeration_do_not_fetch_and_expose_the_path()
    {
        var lazy = NewLazy();
        var config = Build(lazy);

        var root = config.GetChildren().Select(c => c.Key).ToList();
        var auth = config.GetSection("Auth").GetChildren().Select(c => c.Key).ToList();
        var integrations = config.GetSection("Auth:Integrations").GetChildren().Select(c => c.Key).ToList();

        Assert.That(lazy.FetchCount, Is.Zero);
        Assert.That(root, Is.EquivalentTo(new[] { "App", "Auth" }));
        Assert.That(auth, Is.EquivalentTo(new[] { "Integrations", "Mode" }));
        Assert.That(integrations, Is.EquivalentTo(new[] { "KeyRing" }));
    }

    [Test]
    public void C04_First_relevant_lookup_fetches_once_then_uses_the_snapshot()
    {
        var lazy = NewLazy();
        var config = Build(lazy);

        Assert.That(config[$"{Target}:Primary"], Is.EqualTo("p"));
        Assert.That(config[$"{Target}:secondary"], Is.EqualTo("s"));
        Assert.That(config[$"{Target}:Missing"], Is.Null);
        Assert.That(lazy.FetchCount, Is.EqualTo(1));
    }

    [Test]
    public void C05_Binding_the_target_section_fetches_once()
    {
        var lazy = NewLazy();
        var config = Build(lazy);

        var keyRing = config.GetSection(Target).Get<KeyRing>();

        Assert.That(keyRing!.Primary, Is.EqualTo("p"));
        Assert.That(keyRing.Keys, Is.EqualTo(new[] { "k0", "k1" }));
        Assert.That(lazy.FetchCount, Is.EqualTo(1));
    }

    [Test]
    public void C06_Whole_tree_enumeration_fetches_and_matches_eager_loading()
    {
        var lazy = NewLazy();
        var lazyConfig = Build(lazy);
        var eagerConfig = BuildEager();

        var lazyView = lazyConfig.AsEnumerable().OrderBy(p => p.Key, StringComparer.Ordinal).ToList();
        var eagerView = eagerConfig.AsEnumerable().OrderBy(p => p.Key, StringComparer.Ordinal).ToList();

        Assert.That(lazyView, Is.EqualTo(eagerView));
        Assert.That(lazy.FetchCount, Is.EqualTo(1));
    }

    [Test]
    public void C07_A_later_provider_still_overrides_and_shadowed_keys_are_not_fetched()
    {
        var lazy = NewLazy();
        var config = Build(lazy, after: new Dictionary<string, string?> { [$"{Target}:Primary"] = "override" });

        Assert.That(config[$"{Target}:Primary"], Is.EqualTo("override"));
        Assert.That(lazy.FetchCount, Is.Zero, "the later provider answered first");

        Assert.That(config[$"{Target}:Secondary"], Is.EqualTo("s"));
        Assert.That(lazy.FetchCount, Is.EqualTo(1));
    }

    [Test]
    public void C08_The_secret_still_overrides_earlier_providers()
    {
        var lazy = NewLazy();
        var config = Build(lazy, before: new Dictionary<string, string?> { [$"{Target}:Primary"] = "from-appsettings" });

        Assert.That(config[$"{Target}:Primary"], Is.EqualTo("p"));
    }

    [Test]
    public void C09_Concurrent_first_access_fetches_once()
    {
        var gate = new ManualResetEventSlim();
        var lazy = new LazyPrototypeProvider(Target, async _ =>
        {
            gate.Wait();
            await Task.Delay(50);
            return Secret();
        });
        var config = Build(lazy);

        var readers = Enumerable.Range(0, 32)
            .Select(i => Task.Run(() => config[$"{Target}:{(i % 2 == 0 ? "Primary" : "Secondary")}"]))
            .ToArray();
        Thread.Sleep(50);
        gate.Set();
        Task.WaitAll(readers);

        Assert.That(lazy.FetchCount, Is.EqualTo(1));
        Assert.That(readers.Select(r => r.Result), Has.All.Not.Null);
    }

    [Test]
    public void C10_Failed_first_fetch_surfaces_at_the_access_site_and_the_next_access_retries()
    {
        var attempts = 0;
        var lazy = new LazyPrototypeProvider(Target, _ =>
            ++attempts == 1
                ? throw new TimeoutException("simulated network failure")
                : Task.FromResult(Secret()));
        var config = Build(lazy);

        Assert.Throws<TimeoutException>(() => _ = config[$"{Target}:Primary"]);
        Assert.That(config["App:Name"], Is.EqualTo("demo"), "unrelated reads keep working");
        Assert.That(config[$"{Target}:Primary"], Is.EqualTo("p"));
        Assert.That(lazy.FetchCount, Is.EqualTo(2));
    }

    [Test]
    public void C11_Explicit_Reload_before_first_use_does_not_fetch_after_first_use_does()
    {
        var lazy = NewLazy();
        var config = Build(lazy);

        config.Reload();
        Assert.That(lazy.FetchCount, Is.Zero);

        _ = config[$"{Target}:Primary"];
        config.Reload();
        Assert.That(lazy.FetchCount, Is.EqualTo(2));
    }

    [Test]
    public void C12_Keys_outside_the_target_section_are_rejected()
    {
        var lazy = NewLazy(() => new Dictionary<string, string?> { ["Elsewhere:Key"] = "x" });
        var config = Build(lazy);

        Assert.Throws<InvalidOperationException>(() => _ = config[$"{Target}:Primary"]);
    }

    [Test]
    public void C13_Divergence_Exists_on_the_target_section_of_an_empty_secret()
    {
        // Eager: an empty secret contributes nothing, so its ancestors do not exist.
        // Prototype: before the first fetch, ancestors are synthesized from TargetSection.
        var lazy = NewLazy(() => new Dictionary<string, string?>());
        var config = Build(lazy, before: new Dictionary<string, string?>());
        var eager = new ConfigurationBuilder().AddInMemoryCollection().Build();

        var lazyRootKeys = config.GetChildren().Select(c => c.Key).ToList();
        var eagerRootKeys = eager.GetChildren().Select(c => c.Key).ToList();

        TestContext.Out.WriteLine($"lazy root keys before fetch: [{string.Join(", ", lazyRootKeys)}]; eager: [{string.Join(", ", eagerRootKeys)}]");
        Assert.That(lazyRootKeys, Is.EqualTo(new[] { "Auth" }));
        Assert.That(eagerRootKeys, Is.Empty);

        // Exists() on the target section reaches the provider and therefore fetches: answer then matches eager.
        Assert.That(config.GetSection(Target).Exists(), Is.False);
        Assert.That(lazy.FetchCount, Is.EqualTo(1));
    }

    [Test]
    public async Task C14_Stock_web_host_lifecycle_does_not_fetch()
    {
        var lazy = NewLazy();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        ((IConfigurationBuilder)builder.Configuration).Add(new LazyPrototypeSource(lazy));

        await using var app = builder.Build();
        await app.StartAsync();
        await app.StopAsync();

        Assert.That(lazy.FetchCount, Is.Zero);
    }

    [Test]
    public async Task C15_Generic_host_lifecycle_does_not_fetch()
    {
        var lazy = NewLazy();
        var builder = Host.CreateApplicationBuilder();
        ((IConfigurationBuilder)builder.Configuration).Add(new LazyPrototypeSource(lazy));

        using var host = builder.Build();
        await host.StartAsync();
        await host.StopAsync();

        Assert.That(lazy.FetchCount, Is.Zero);
    }

    public sealed class KeyRing
    {
        public string? Primary { get; set; }
        public string? Secondary { get; set; }
        public string[] Keys { get; set; } = [];
    }

    private sealed class ProviderSource(IConfigurationProvider provider) : IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) => provider;
    }
}