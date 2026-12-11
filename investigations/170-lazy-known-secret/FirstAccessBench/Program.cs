using System.Diagnostics;
using System.Text.Json;

using Amazon.Runtime;
using Amazon.SecretsManager;
using Amazon.SecretsManager.Model;

using Investigation.LazyKnownSecret;

using Kralizek.Extensions.Configuration;
using Kralizek.Extensions.Configuration.Internal;

using Microsoft.Extensions.Configuration;

// One sample per process, so that thread-pool growth from one sample cannot help the next.
//
//   FirstAccessBench setup  --url http://localhost:4566
//   FirstAccessBench sample --url http://localhost:4566 --strategy lock --n 64 --delay-ms 100 [--prewarm] [--min-threads 64]
//
// strategy: eager | lock | locktaskrun | sharedtask
// n:        number of work items queued at once, each reading one key of the secret
// delay-ms: latency added to every HTTP request to the emulator (stand-in for network round trip)

const string SecretName = "bench/keyring";
const string WarmSecretName = "bench/warm";
const string TargetSection = "Auth:KeyRing";
const string Key = TargetSection + ":Primary";

var arguments = Args.Parse(args);
var url = arguments.Get("url", "http://localhost:4566");

if (arguments.Command == "setup")
{
    using var setupClient = CreateClient(url, TimeSpan.Zero);
    foreach (var name in new[] { SecretName, WarmSecretName })
    {
        try
        {
            await setupClient.CreateSecretAsync(new CreateSecretRequest { Name = name, SecretString = """{"Primary":"p","Secondary":"s"}""" });
        }
        catch (ResourceExistsException) { }
    }
    Console.WriteLine("ok");
    return;
}

var strategy = arguments.Get("strategy", "lock");
var n = int.Parse(arguments.Get("n", "1"));
var delay = TimeSpan.FromMilliseconds(double.Parse(arguments.Get("delay-ms", "0")));
var prewarm = arguments.Has("prewarm");
if (arguments.Has("min-threads"))
{
    var min = int.Parse(arguments.Get("min-threads", "0"));
    ThreadPool.GetMinThreads(out _, out var io);
    ThreadPool.SetMinThreads(min, io);
}

var processStart = Stopwatch.GetTimestamp();
using var client = CreateClient(url, delay);

var options = new SecretsManagerKnownSecretOptions();
options.KeyMapping.TargetSection = TargetSection;
options.KeyMapping.PrefixJsonKeysWithSecretName = false;

double? fetchStartMs = null, fetchEndMs = null;
long burstStart = 0;
LazyPrototypeProvider? lazy = null;

var builder = new ConfigurationBuilder();
if (strategy == "eager")
{
    builder.AddSecretsManagerKnownSecret(client, SecretName, o =>
    {
        o.KeyMapping.TargetSection = TargetSection;
        o.KeyMapping.PrefixJsonKeysWithSecretName = false;
    });
}
else
{
    var wait = strategy switch
    {
        "lock" => FirstAccessWait.Lock,
        "locktaskrun" => FirstAccessWait.LockTaskRun,
        "sharedtask" => FirstAccessWait.SharedTask,
        _ => throw new ArgumentException($"unknown strategy {strategy}"),
    };
    var inner = new SecretsManagerKnownSecretConfigurationProvider(client, SecretName, options);
    lazy = new LazyPrototypeProvider(TargetSection, async ct =>
    {
        fetchStartMs = Stopwatch.GetElapsedTime(burstStart).TotalMilliseconds;
        await inner.ForceReloadAsync(ct).ConfigureAwait(false);
        fetchEndMs = Stopwatch.GetElapsedTime(burstStart).TotalMilliseconds;
        return Snapshot(inner);
    }, wait);
    builder.Add(new LazyPrototypeSource(lazy));
}

var buildStart = Stopwatch.GetTimestamp();
var config = builder.Build();
var buildMs = Stopwatch.GetElapsedTime(buildStart).TotalMilliseconds;

if (prewarm)
    await client.GetSecretValueAsync(new GetSecretValueRequest { SecretId = WarmSecretName });

ThreadPool.GetMinThreads(out var minWorkers, out _);
var threadsBefore = ThreadPool.ThreadCount;
var completedBefore = ThreadPool.CompletedWorkItemCount;

burstStart = Stopwatch.GetTimestamp();
var tasks = new Task<double>[n];
for (var i = 0; i < n; i++)
{
    tasks[i] = Task.Run(() =>
    {
        var value = config[Key];
        if (value != "p") throw new InvalidOperationException($"unexpected value '{value}'");
        return Stopwatch.GetElapsedTime(burstStart).TotalMilliseconds;
    });
}
Task.WaitAll(tasks);
var wallMs = Stopwatch.GetElapsedTime(burstStart).TotalMilliseconds;

var latencies = tasks.Select(t => t.Result).Order().ToArray();
var result = new
{
    strategy,
    n,
    delayMs = delay.TotalMilliseconds,
    prewarm,
    processors = Environment.ProcessorCount,
    minWorkers,
    buildMs = Math.Round(buildMs, 2),
    fetchStartMs = fetchStartMs is { } fs ? Math.Round(fs, 2) : (double?)null,
    fetchEndMs = fetchEndMs is { } fe ? Math.Round(fe, 2) : (double?)null,
    p50Ms = Math.Round(Percentile(latencies, 0.50), 2),
    p95Ms = Math.Round(Percentile(latencies, 0.95), 2),
    maxMs = Math.Round(latencies[^1], 2),
    wallMs = Math.Round(wallMs, 2),
    threadsBefore,
    threadsAfter = ThreadPool.ThreadCount,
    workItems = ThreadPool.CompletedWorkItemCount - completedBefore,
    fetchCount = lazy?.FetchCount ?? 1,
    processMs = Math.Round(Stopwatch.GetElapsedTime(processStart).TotalMilliseconds, 2),
};
Console.WriteLine(JsonSerializer.Serialize(result));

static double Percentile(double[] sorted, double p)
    => sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Length) - 1, 0, sorted.Length - 1)];

static IAmazonSecretsManager CreateClient(string url, TimeSpan delay)
{
    var config = new AmazonSecretsManagerConfig { ServiceURL = url, AuthenticationRegion = "us-east-1" };
    if (delay > TimeSpan.Zero) config.HttpClientFactory = new DelayingHttpClientFactory(delay);
    return new AmazonSecretsManagerClient(new BasicAWSCredentials("test", "test"), config);
}

static IDictionary<string, string?> Snapshot(IConfigurationProvider provider)
{
    var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
    Walk(null);
    return values;

    void Walk(string? path)
    {
        foreach (var child in provider.GetChildKeys([], path).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var full = path is null ? child : ConfigurationPath.Combine(path, child);
            if (provider.TryGet(full, out var value) && value is not null) values[full] = value;
            Walk(full);
        }
    }
}

/// <summary>Adds a fixed delay before every request the SDK sends.</summary>
sealed class DelayingHttpClientFactory(TimeSpan delay) : HttpClientFactory
{
    public override HttpClient CreateHttpClient(IClientConfig clientConfig)
        => new(new DelayingHandler(delay) { InnerHandler = new SocketsHttpHandler() });

    private sealed class DelayingHandler(TimeSpan delay) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
    }
}

sealed record Args(string Command, Dictionary<string, string?> Options)
{
    public static Args Parse(string[] args)
    {
        var options = new Dictionary<string, string?>();
        for (var i = 1; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--")) continue;
            var name = args[i][2..];
            var value = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : null;
            options[name] = value;
        }
        return new Args(args.Length > 0 ? args[0] : "sample", options);
    }

    public bool Has(string name) => Options.ContainsKey(name);

    public string Get(string name, string fallback) => Options.TryGetValue(name, out var v) && v is not null ? v : fallback;
}
