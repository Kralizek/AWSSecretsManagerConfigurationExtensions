using Amazon.SecretsManager;
using Amazon.SecretsManager.Model;

using Kralizek.Extensions.Configuration;
using Kralizek.Extensions.Configuration.Internal;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using Moq;

using NUnit.Framework;

namespace Investigation.LazyKnownSecret;

/// <summary>
/// Facts about the current KnownSecret provider that bear on on-demand loading, plus an
/// end-to-end smoke test that drives the real provider through the prototype wrapper.
/// </summary>
[TestFixture]
public class D_LibraryFacts
{
    private const string Arn = "arn:aws:secretsmanager:eu-west-1:123456789012:secret:prod/app/keyring-AbCdEf";
    private const string Json = """{"Primary":"p","Secondary":"s"}""";

    private static Mock<IAmazonSecretsManager> Client(string name, string secretString)
    {
        var mock = new Mock<IAmazonSecretsManager>();
        mock.Setup(c => c.GetSecretValueAsync(It.IsAny<GetSecretValueRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GetSecretValueResponse { ARN = Arn, Name = name, SecretString = secretString });
        return mock;
    }

    private static List<string> LoadKeys(IAmazonSecretsManager client, string secretId, SecretsManagerKnownSecretOptions options)
    {
        var provider = new SecretsManagerKnownSecretConfigurationProvider(client, secretId, options);
        return new ConfigurationRoot([provider]).AsEnumerable()
            .Where(p => p.Value is not null).Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
    }

    private static int GetSecretValueCalls(Mock<IAmazonSecretsManager> mock)
        => mock.Invocations.Count(i => i.Method.Name == nameof(IAmazonSecretsManager.GetSecretValueAsync));

    [Test]
    public void D01_Without_TargetSection_the_key_namespace_comes_from_the_response_not_the_secret_id()
    {
        var client = Client(name: "prod/app/keyring", Json);

        var keys = LoadKeys(client.Object, Arn, new SecretsManagerKnownSecretOptions());

        // The configured id is an ARN; the namespace is only known after GetSecretValue returns Name.
        Assert.That(keys, Is.EqualTo(new[] { "prod:app:keyring:Primary", "prod:app:keyring:Secondary" }));
    }

    [TestCase(true, "json")]
    [TestCase(false, "json")]
    [TestCase(true, "scalar")]
    [TestCase(false, "scalar")]
    public void D02_With_TargetSection_and_the_default_KeyGenerator_every_key_is_under_the_section(bool prefix, string kind)
    {
        var client = Client(name: "prod/app/keyring", kind == "json" ? Json : "plain-text");
        var options = new SecretsManagerKnownSecretOptions();
        options.KeyMapping.TargetSection = "Auth:Integrations:KeyRing";
        options.KeyMapping.PrefixJsonKeysWithSecretName = prefix;

        var keys = LoadKeys(client.Object, Arn, options);

        TestContext.Out.WriteLine(string.Join(", ", keys));
        Assert.That(keys, Is.Not.Empty);
        Assert.That(keys, Has.All.StartWith("Auth:Integrations:KeyRing:"));
    }

    [Test]
    public void D03_A_custom_KeyGenerator_can_place_keys_outside_TargetSection()
    {
        var client = Client(name: "prod/app/keyring", Json);
        var options = new SecretsManagerKnownSecretOptions { KeyGenerator = ctx => "Elsewhere:" + ctx.DefaultKey };
        options.KeyMapping.TargetSection = "Auth:Integrations:KeyRing";

        var keys = LoadKeys(client.Object, Arn, options);

        Assert.That(keys, Has.All.StartWith("Elsewhere:"));
    }

    [Test]
    public async Task D04_Polling_starts_inside_Load_so_it_is_tied_to_the_initial_fetch()
    {
        var client = Client(name: "s", Json);
        var options = new SecretsManagerKnownSecretOptions { ReloadInterval = TimeSpan.FromMilliseconds(20) };
        using var provider = new SecretsManagerKnownSecretConfigurationProvider(client.Object, "s", options);

        provider.Load();
        await Task.Delay(300);

        Assert.That(GetSecretValueCalls(client), Is.GreaterThan(1));
    }

    [Test]
    public async Task D05_End_to_end_real_provider_behind_prototype_web_host_makes_no_call_until_first_use()
    {
        var client = Client(name: "prod/app/keyring", Json);
        var options = new SecretsManagerKnownSecretOptions();
        options.KeyMapping.TargetSection = "Auth:Integrations:KeyRing";
        options.KeyMapping.PrefixJsonKeysWithSecretName = false;

        var lazy = new LazyPrototypeProvider("Auth:Integrations:KeyRing", _ =>
        {
            var inner = new SecretsManagerKnownSecretConfigurationProvider(client.Object, Arn, options);
            IDictionary<string, string?> values = new ConfigurationRoot([inner]).AsEnumerable()
                .Where(p => p.Value is not null)
                .ToDictionary(p => p.Key, p => p.Value);
            return Task.FromResult(values);
        });

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        ((IConfigurationBuilder)builder.Configuration).Add(new LazyPrototypeSource(lazy));
        await using var app = builder.Build();
        await app.StartAsync();

        Assert.That(GetSecretValueCalls(client), Is.Zero);

        var config = app.Services.GetRequiredService<IConfiguration>();
        Assert.That(config["Auth:Integrations:KeyRing:Primary"], Is.EqualTo("p"));
        Assert.That(config["Auth:Integrations:KeyRing:Secondary"], Is.EqualTo("s"));
        Assert.That(GetSecretValueCalls(client), Is.EqualTo(1));

        await app.StopAsync();
    }
}