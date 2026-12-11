using Amazon.Runtime;
using Amazon.SecretsManager;
using Amazon.SecretsManager.Model;

using Kralizek.Extensions.Configuration;

using Microsoft.Extensions.Configuration;

using NUnit.Framework;

namespace Investigation.LazyKnownSecret;

/// <summary>
/// Checks which parts of the Secrets Manager API the library uses are served correctly by local
/// emulators. Each probe goes through the library's public extension methods.
/// </summary>
/// <remarks>
/// Set <c>SM_EMULATORS</c> to a list of <c>name=url</c> pairs separated by <c>;</c>, for example
/// <c>localstack=http://localhost:4566;moto=http://localhost:5000</c>. Without it the fixture is ignored.
/// </remarks>
[TestFixtureSource(nameof(Emulators))]
[Category("Emulator")]
public class E_EmulatorCoverage
{
    private readonly string _name;
    private readonly string _url;
    private readonly string _prefix = $"inv170-{Guid.NewGuid():N}"[..20];
    private IAmazonSecretsManager _client = null!;
    private string _jsonArn = null!;

    private const int ManyCount = 45;

    public E_EmulatorCoverage(string name, string url)
    {
        _name = name;
        _url = url;
    }

    public static IEnumerable<TestFixtureData> Emulators()
    {
        var raw = Environment.GetEnvironmentVariable("SM_EMULATORS");
        if (string.IsNullOrWhiteSpace(raw))
        {
            yield return new TestFixtureData("none", "") { RunState = NUnit.Framework.Interfaces.RunState.Ignored }
                .Ignore("SM_EMULATORS not set");
            yield break;
        }

        foreach (var pair in raw.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            yield return new TestFixtureData(parts[0], parts[1]).SetArgDisplayNames(parts[0]);
        }
    }

    public static IAmazonSecretsManager CreateClient(string url, HttpClientFactory? httpClientFactory = null)
    {
        var config = new AmazonSecretsManagerConfig { ServiceURL = url, AuthenticationRegion = "us-east-1" };
        if (httpClientFactory is not null) config.HttpClientFactory = httpClientFactory;
        return new AmazonSecretsManagerClient(new BasicAWSCredentials("test", "test"), config);
    }

    [OneTimeSetUp]
    public async Task CreateSecrets()
    {
        _client = CreateClient(_url);

        var json = await _client.CreateSecretAsync(new CreateSecretRequest
        {
            Name = $"{_prefix}/app/keyring",
            SecretString = """{"Primary":"p1","Nested":{"Key":"n1"}}""",
        });
        _jsonArn = json.ARN;
        await _client.PutSecretValueAsync(new PutSecretValueRequest
        {
            SecretId = _jsonArn,
            SecretString = """{"Primary":"p2","Nested":{"Key":"n2"}}""",
        });

        await _client.CreateSecretAsync(new CreateSecretRequest { Name = $"{_prefix}/plain", SecretString = "plain-value" });
        await _client.CreateSecretAsync(new CreateSecretRequest
        {
            Name = $"{_prefix}/binary",
            SecretBinary = new MemoryStream([1, 2, 3]),
        });

        for (var i = 0; i < ManyCount; i++)
        {
            await _client.CreateSecretAsync(new CreateSecretRequest
            {
                Name = $"{_prefix}/many/s{i:D3}",
                SecretString = $$"""{"Index":"{{i}}"}""",
            });
        }

        await _client.CreateSecretAsync(new CreateSecretRequest { Name = $"{_prefix}/deleted", SecretString = "gone" });
        await _client.DeleteSecretAsync(new DeleteSecretRequest { SecretId = $"{_prefix}/deleted", RecoveryWindowInDays = 7 });
    }

    [OneTimeTearDown]
    public void DisposeClient() => _client?.Dispose();

    private IConfigurationRoot Build(Action<IConfigurationBuilder> add)
    {
        var builder = new ConfigurationBuilder();
        add(builder);
        return builder.Build();
    }

    private Dictionary<string, string?> Values(IConfiguration config)
        => config.AsEnumerable().Where(p => p.Value is not null).ToDictionary(p => p.Key, p => p.Value);

    // ---- KnownSecret: GetSecretValue ----

    [Test]
    public void E01_KnownSecret_by_name_reads_the_current_JSON_value()
    {
        var config = Build(b => b.AddSecretsManagerKnownSecret(_client, $"{_prefix}/app/keyring"));

        Assert.That(config[$"{_prefix}:app:keyring:Primary"], Is.EqualTo("p2"));
        Assert.That(config[$"{_prefix}:app:keyring:Nested:Key"], Is.EqualTo("n2"));
    }

    [Test]
    public void E02_KnownSecret_by_full_ARN_roots_keys_at_the_returned_Name()
    {
        var config = Build(b => b.AddSecretsManagerKnownSecret(_client, _jsonArn));

        Assert.That(config[$"{_prefix}:app:keyring:Primary"], Is.EqualTo("p2"));
    }

    [Test]
    public void E03_KnownSecret_by_partial_ARN()
    {
        // AWS accepts an ARN without the 6-character random suffix.
        var partial = _jsonArn[..^7];
        TestContext.Out.WriteLine($"full: {_jsonArn}  partial: {partial}");

        var config = Build(b => b.AddSecretsManagerKnownSecret(_client, partial));

        Assert.That(config[$"{_prefix}:app:keyring:Primary"], Is.EqualTo("p2"));
    }

    [Test]
    public void E04_KnownSecret_missing_secret_raises_MissingSecretValueException()
    {
        Assert.Throws<MissingSecretValueException>(() =>
            Build(b => b.AddSecretsManagerKnownSecret(_client, $"{_prefix}/does-not-exist")));
    }

    [Test]
    public void E05_KnownSecret_VersionStage_AWSPREVIOUS_via_ConfigureSecretValueRequest()
    {
        var config = Build(b => b.AddSecretsManagerKnownSecret(_client, $"{_prefix}/app/keyring",
            o => o.ConfigureSecretValueRequest = (r, _) => r.VersionStage = "AWSPREVIOUS"));

        Assert.That(config[$"{_prefix}:app:keyring:Primary"], Is.EqualTo("p1"));
    }

    [Test]
    public void E06_KnownSecret_scalar_value()
    {
        var config = Build(b => b.AddSecretsManagerKnownSecret(_client, $"{_prefix}/plain"));

        Assert.That(config[$"{_prefix}:plain"], Is.EqualTo("plain-value"));
    }

    [Test]
    public void E07_KnownSecret_binary_only_secret_contributes_no_keys()
    {
        var config = Build(b => b.AddSecretsManagerKnownSecret(_client, $"{_prefix}/binary"));

        Assert.That(Values(config), Is.Empty);
    }

    [Test]
    public void E08_KnownSecret_secret_scheduled_for_deletion_fails()
    {
        // AWS returns InvalidRequestException for a secret marked for deletion.
        var ex = Assert.Catch(() => Build(b => b.AddSecretsManagerKnownSecret(_client, $"{_prefix}/deleted")));
        TestContext.Out.WriteLine($"{ex!.GetType().Name}: {ex.Message}");
        Assert.That(ex, Is.InstanceOf<InvalidRequestException>());
    }

    [Test]
    public void E09_KnownSecret_with_TargetSection_lands_under_the_section()
    {
        var config = Build(b => b.AddSecretsManagerKnownSecret(_client, _jsonArn, o =>
        {
            o.KeyMapping.TargetSection = "Auth:KeyRing";
            o.KeyMapping.PrefixJsonKeysWithSecretName = false;
        }));

        Assert.That(Values(config).Keys, Is.EquivalentTo(new[] { "Auth:KeyRing:Primary", "Auth:KeyRing:Nested:Key" }));
    }

    // ---- KnownSecrets: BatchGetSecretValue(SecretIdList) ----

    [Test]
    public void E10_KnownSecrets_batch_with_names_and_ARNs()
    {
        var config = Build(b => b.AddSecretsManagerKnownSecrets(_client, [_jsonArn, $"{_prefix}/plain"]));

        Assert.That(config[$"{_prefix}:app:keyring:Primary"], Is.EqualTo("p2"));
        Assert.That(config[$"{_prefix}:plain"], Is.EqualTo("plain-value"));
    }

    [Test]
    public void E11_KnownSecrets_batch_over_20_ids_is_chunked()
    {
        var ids = Enumerable.Range(0, ManyCount).Select(i => $"{_prefix}/many/s{i:D3}").ToList();

        var config = Build(b => b.AddSecretsManagerKnownSecrets(_client, ids));

        Assert.That(Values(config), Has.Count.EqualTo(ManyCount));
    }

    [Test]
    public void E12_KnownSecrets_batch_missing_id_is_reported_through_Errors()
    {
        var ex = Assert.Catch(() => Build(b => b.AddSecretsManagerKnownSecrets(_client, [$"{_prefix}/plain", $"{_prefix}/does-not-exist"])));
        TestContext.Out.WriteLine(ex!.ToString().Split('\n')[0]);
        Assert.That(ex, Is.InstanceOf<AggregateException>());
        Assert.That(((AggregateException)ex).InnerExceptions, Has.Some.InstanceOf<MissingSecretValueException>());
    }

    [Test]
    public void E13_KnownSecrets_without_batch_uses_GetSecretValue()
    {
        var config = Build(b => b.AddSecretsManagerKnownSecrets(_client, [_jsonArn, $"{_prefix}/plain"], o => o.UseBatchFetch = false));

        Assert.That(config[$"{_prefix}:plain"], Is.EqualTo("plain-value"));
    }

    // ---- Discovery: ListSecrets + BatchGetSecretValue ----

    [Test]
    public async Task E14_ListSecrets_paginates_with_NextToken()
    {
        var pages = 0;
        var names = new List<string>();
        string? token = null;
        do
        {
            var page = await _client.ListSecretsAsync(new ListSecretsRequest
            {
                MaxResults = 10,
                NextToken = token,
                Filters = [new Filter { Key = FilterNameStringType.Name, Values = [$"{_prefix}/many/"] }],
            });
            names.AddRange(page.SecretList.Select(s => s.Name));
            token = page.NextToken;
            pages++;
        } while (token is not null && pages < 50);

        TestContext.Out.WriteLine($"pages: {pages}, secrets: {names.Count}");
        Assert.That(names.Distinct().Count(), Is.EqualTo(ManyCount));
        Assert.That(pages, Is.GreaterThan(1));
    }

    [Test]
    public void E15_Discovery_with_name_filter_and_batch_fetch()
    {
        var config = Build(b => b.AddSecretsManagerDiscovery(_client, o =>
            o.ListSecretsFilters.Add(new Filter { Key = FilterNameStringType.Name, Values = [$"{_prefix}/many/"] })));

        Assert.That(Values(config), Has.Count.EqualTo(ManyCount));
    }

    [Test]
    public void E16_Discovery_without_batch_fetch()
    {
        var config = Build(b => b.AddSecretsManagerDiscovery(_client, o =>
        {
            o.UseBatchFetch = false;
            o.ListSecretsFilters.Add(new Filter { Key = FilterNameStringType.Name, Values = [$"{_prefix}/many/"] });
        }));

        Assert.That(Values(config), Has.Count.EqualTo(ManyCount));
    }

    [Test]
    public void E17_Discovery_excludes_secrets_scheduled_for_deletion()
    {
        var config = Build(b => b.AddSecretsManagerDiscovery(_client, o =>
            o.ListSecretsFilters.Add(new Filter { Key = FilterNameStringType.Name, Values = [$"{_prefix}/deleted"] })));

        Assert.That(Values(config), Is.Empty);
    }

    // ---- Things that matter for latency measurements ----

    [Test]
    public async Task E18_Round_trip_latency_of_GetSecretValue()
    {
        await _client.GetSecretValueAsync(new GetSecretValueRequest { SecretId = _jsonArn });
        var samples = new List<double>();
        for (var i = 0; i < 50; i++)
        {
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            await _client.GetSecretValueAsync(new GetSecretValueRequest { SecretId = _jsonArn });
            samples.Add(System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        samples.Sort();
        TestContext.Out.WriteLine($"{_name} warm GetSecretValue ms: p50={samples[25]:F2} p95={samples[47]:F2} max={samples[^1]:F2}");
    }
}
