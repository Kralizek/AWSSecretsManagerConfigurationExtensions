using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using NUnit.Framework;

namespace Investigation.LazyKnownSecret;

/// <summary>
/// Facts about which configuration lookups a stock .NET host performs on its own, i.e. what a
/// provider would see during startup even if the application never reads the secret.
/// </summary>
[TestFixture]
public class B_HostStartupFacts
{
    private const string Target = "Auth:Integrations:KeyRing";

    private static Dictionary<string, string?> Secret => new()
    {
        [$"{Target}:Primary"] = "p",
    };

    [Test]
    public async Task B01_Generic_host_build_start_stop_never_asks_about_the_target_section()
    {
        var spy = new SpyProvider(Secret);
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddSpy(spy);

        using var host = builder.Build();
        await host.StartAsync();
        await host.StopAsync();

        Report(spy);
        Assert.That(spy.LoadCount, Is.EqualTo(1));
        AssertNothingTouches(spy, Target);
    }

    [Test]
    public async Task B02_WebApplication_build_start_stop_never_asks_about_the_target_section()
    {
        var spy = new SpyProvider(Secret);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddSpy(spy);

        await using var app = builder.Build();
        app.MapGet("/", () => "ok");
        await app.StartAsync();
        await app.StopAsync();

        Report(spy);
        Assert.That(spy.LoadCount, Is.EqualTo(1));
        AssertNothingTouches(spy, Target);
    }

    [Test]
    public async Task B03_ValidateOnStart_binds_the_target_section_during_host_start()
    {
        var spy = new SpyProvider(Secret);
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddSpy(spy);
        builder.Services.AddOptions<KeyRing>()
            .Bind(builder.Configuration.GetSection(Target))
            .ValidateOnStart();

        using var host = builder.Build();
        spy.Reset();
        await host.StartAsync();
        await host.StopAsync();

        Assert.That(spy.ChildKeyPaths, Does.Contain(Target),
            "eager validation negates on-demand loading");
    }

    [Test]
    public void B04_Binding_the_target_section_at_registration_time_reads_it_immediately()
    {
        var spy = new SpyProvider(Secret);
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddSpy(spy);
        spy.Reset();

        // A common pattern: read a value while composing services.
        _ = builder.Configuration.GetSection(Target).Get<KeyRing>();

        Assert.That(spy.ChildKeyPaths, Does.Contain(Target));
    }

    private static void AssertNothingTouches(SpyProvider spy, string target)
    {
        var touched = spy.TryGetKeys.Concat(spy.ChildKeyPaths)
            .Where(k => k.StartsWith(target, StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.That(touched, Is.Empty);
    }

    private static void Report(SpyProvider spy)
    {
        var calls = spy.Calls.Where(c => c != "Load()").GroupBy(c => c).OrderBy(g => g.Key, StringComparer.Ordinal);
        foreach (var call in calls)
            TestContext.Out.WriteLine($"{call.Count(),3}x {call.Key}");
    }

    public sealed class KeyRing
    {
        public string? Primary { get; set; }
    }
}