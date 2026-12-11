using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using NUnit.Framework;

namespace Investigation.LazyKnownSecret;

/// <summary>
/// Facts about how Microsoft.Extensions.Configuration (11.0) calls into providers.
/// These do not involve AWS or the library; they constrain any on-demand design.
/// </summary>
[TestFixture]
public class A_ConfigurationSystemFacts
{
    private static Dictionary<string, string?> Secret => new()
    {
        ["Auth:Integrations:KeyRing:Primary"] = "p",
        ["Auth:Integrations:KeyRing:Secondary"] = "s",
    };

    [Test]
    public void A01_Build_calls_Load_on_every_provider_exactly_once()
    {
        var spy = new SpyProvider(Secret);

        new ConfigurationBuilder().AddSpy(spy).Build();

        Assert.That(spy.LoadCount, Is.EqualTo(1));
    }

    [Test]
    public void A02_ConfigurationManager_calls_Load_as_soon_as_a_source_is_added()
    {
        var spy = new SpyProvider(Secret);
        var manager = new ConfigurationManager();

        manager.AddSpy(spy);

        Assert.That(spy.LoadCount, Is.EqualTo(1));
    }

    [Test]
    public void A03_ConfigurationManager_reloads_existing_providers_when_a_later_source_is_added()
    {
        var spy = new SpyProvider(Secret);
        var manager = new ConfigurationManager();
        manager.AddSpy(spy);
        spy.Reset();

        manager.AddInMemoryCollection(new Dictionary<string, string?> { ["X"] = "1" });

        // Records whether adding an unrelated source re-runs Load() on providers already added.
        TestContext.Out.WriteLine($"Load() calls on existing provider after adding a later source: {spy.LoadCount}");
        Assert.That(spy.LoadCount, Is.EqualTo(0));
    }

    [Test]
    public void A04_Indexer_queries_providers_last_to_first_and_stops_at_the_first_hit()
    {
        var spy = new SpyProvider(Secret);
        var config = new ConfigurationBuilder()
            .AddSpy(spy)
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Auth:Integrations:KeyRing:Primary"] = "override" })
            .Build();
        spy.Reset();

        var value = config["Auth:Integrations:KeyRing:Primary"];

        Assert.That(value, Is.EqualTo("override"));
        Assert.That(spy.Calls, Is.Empty, "a later provider answered, so the earlier one is never asked");
    }

    [Test]
    public void A05_Indexer_for_an_unrelated_key_still_reaches_every_provider_that_lacks_it()
    {
        var spy = new SpyProvider(Secret);
        var config = new ConfigurationBuilder()
            .AddSpy(spy)
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Other"] = "1" })
            .Build();
        spy.Reset();

        _ = config["Logging:LogLevel:Default"];

        Assert.That(spy.TryGetKeys, Is.EqualTo(new[] { "Logging:LogLevel:Default" }),
            "the provider must decide from the key alone whether a fetch is needed");
    }

    [Test]
    public void A06_Key_casing_is_passed_through_unchanged()
    {
        var spy = new SpyProvider(Secret);
        var config = new ConfigurationBuilder().AddSpy(spy).Build();
        spy.Reset();

        var value = config["AUTH:integrations:KEYRING:primary"];

        Assert.That(value, Is.EqualTo("p"));
        Assert.That(spy.TryGetKeys, Is.EqualTo(new[] { "AUTH:integrations:KEYRING:primary" }),
            "a prefix check for the target section must be case-insensitive");
    }

    [Test]
    public void A07_GetSection_alone_makes_no_provider_calls()
    {
        var spy = new SpyProvider(Secret);
        var config = new ConfigurationBuilder().AddSpy(spy).Build();
        spy.Reset();

        _ = config.GetSection("Auth:Integrations:KeyRing");

        Assert.That(spy.Calls, Is.Empty);
    }

    [Test]
    public void A08_GetChildren_on_an_unrelated_section_calls_GetChildKeys_on_every_provider()
    {
        var spy = new SpyProvider(Secret);
        var config = new ConfigurationBuilder()
            .AddSpy(spy)
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Other:A"] = "1" })
            .Build();
        spy.Reset();

        _ = config.GetSection("Other").GetChildren().ToList();

        Assert.That(spy.ChildKeyPaths, Is.EqualTo(new[] { "Other" }),
            "the provider must answer for unrelated paths without fetching");
    }

    [Test]
    public void A09_Root_GetChildren_passes_a_null_parent_path()
    {
        var spy = new SpyProvider(Secret);
        var config = new ConfigurationBuilder().AddSpy(spy).Build();
        spy.Reset();

        var children = config.GetChildren().Select(c => c.Key).ToList();

        Assert.That(spy.ChildKeyPaths, Is.EqualTo(new[] { "<root>" }));
        Assert.That(children, Is.EqualTo(new[] { "Auth" }));
    }

    [Test]
    public void A10_Exists_on_a_section_reads_its_value_then_its_children()
    {
        var spy = new SpyProvider(Secret);
        var config = new ConfigurationBuilder().AddSpy(spy).Build();
        spy.Reset();

        var exists = config.GetSection("Auth:Integrations").Exists();

        Assert.That(exists, Is.True);
        TestContext.Out.WriteLine(string.Join(Environment.NewLine, spy.Calls));
        Assert.That(spy.TryGetKeys, Does.Contain("Auth:Integrations"));
        Assert.That(spy.ChildKeyPaths, Does.Contain("Auth:Integrations"));
    }

    [Test]
    public void A11_Binding_a_section_enumerates_that_section_and_reads_only_its_descendants()
    {
        var spy = new SpyProvider(Secret);
        var config = new ConfigurationBuilder()
            .AddSpy(spy)
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Smtp:Host"] = "h", ["Smtp:Port"] = "25" })
            .Build();
        spy.Reset();

        var smtp = config.GetSection("Smtp").Get<SmtpOptions>();

        Assert.That(smtp!.Host, Is.EqualTo("h"));
        TestContext.Out.WriteLine(string.Join(Environment.NewLine, spy.Calls));
        Assert.That(spy.TryGetKeys.Concat(spy.ChildKeyPaths), Has.All.StartWith("Smtp"),
            "binding an unrelated section never asks about the secret's namespace");
    }

    [Test]
    public void A12_AsEnumerable_walks_the_whole_tree()
    {
        var spy = new SpyProvider(Secret);
        var config = new ConfigurationBuilder().AddSpy(spy).Build();
        spy.Reset();

        _ = config.AsEnumerable().ToList();

        Assert.That(spy.ChildKeyPaths, Does.Contain("Auth:Integrations:KeyRing"));
        Assert.That(spy.TryGetKeys, Does.Contain("Auth:Integrations:KeyRing:Primary"));
    }

    [Test]
    public void A13_GetDebugView_walks_the_whole_tree()
    {
        var spy = new SpyProvider(Secret);
        var config = new ConfigurationBuilder().AddSpy(spy).Build();
        spy.Reset();

        _ = config.GetDebugView();

        Assert.That(spy.TryGetKeys, Does.Contain("Auth:Integrations:KeyRing:Primary"));
    }

    [Test]
    public void A14_Explicit_Reload_calls_Load_on_every_provider()
    {
        var spy = new SpyProvider(Secret);
        var config = new ConfigurationBuilder().AddSpy(spy).Build();
        spy.Reset();

        config.Reload();

        Assert.That(spy.LoadCount, Is.EqualTo(1));
    }

    [Test]
    public void A15_Indexer_setter_calls_Set_on_every_provider()
    {
        var spy = new SpyProvider(Secret);
        var config = new ConfigurationBuilder().AddSpy(spy).AddInMemoryCollection().Build();
        spy.Reset();

        config["Auth:Integrations:KeyRing:Primary"] = "x";

        Assert.That(spy.Calls, Is.EqualTo(new[] { "Set(Auth:Integrations:KeyRing:Primary)" }));
    }

    [Test]
    public void A16_Options_binding_is_deferred_until_Value_is_first_read()
    {
        var spy = new SpyProvider(Secret);
        var config = new ConfigurationBuilder().AddSpy(spy).Build();
        var services = new ServiceCollection();
        services.Configure<KeyRingOptions>(config.GetSection("Auth:Integrations:KeyRing"));
        using var sp = services.BuildServiceProvider();
        spy.Reset();

        var options = sp.GetRequiredService<IOptions<KeyRingOptions>>();
        Assert.That(spy.Calls, Is.Empty, "resolving IOptions<T> does not bind");

        _ = options.Value;
        Assert.That(spy.ChildKeyPaths, Does.Contain("Auth:Integrations:KeyRing"));
    }

    [Test]
    public void A17_Exceptions_thrown_by_TryGet_propagate_out_of_the_indexer()
    {
        var config = new ConfigurationBuilder().Add(new LazyPrototypeSource(
            new LazyPrototypeProvider("Auth", _ => throw new TimeoutException("simulated")))).Build();

        Assert.Throws<TimeoutException>(() => _ = config["Auth:Anything"]);
    }

    public sealed class SmtpOptions
    {
        public string? Host { get; set; }
        public int Port { get; set; }
    }

    public sealed class KeyRingOptions
    {
        public string? Primary { get; set; }
        public string? Secondary { get; set; }
    }
}