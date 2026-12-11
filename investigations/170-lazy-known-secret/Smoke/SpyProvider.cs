using System.Collections.Concurrent;

using Microsoft.Extensions.Configuration;

namespace Investigation.LazyKnownSecret;

/// <summary>
/// A configuration provider that records every call the configuration system makes to it.
/// Used to establish, empirically, which provider members Microsoft.Extensions.Configuration
/// invokes for a given consumer operation.
/// </summary>
public sealed class SpyProvider : ConfigurationProvider
{
    private readonly IDictionary<string, string?> _seed;

    public SpyProvider(IDictionary<string, string?>? seed = null)
    {
        _seed = seed ?? new Dictionary<string, string?>();
    }

    public ConcurrentQueue<string> Calls { get; } = new();

    public IEnumerable<string> TryGetKeys => Calls.Where(c => c.StartsWith("TryGet(")).Select(c => c[7..^1]);

    public IEnumerable<string> ChildKeyPaths => Calls.Where(c => c.StartsWith("GetChildKeys(")).Select(c => c[13..^1]);

    public int LoadCount => Calls.Count(c => c == "Load()");

    public void Reset() => Calls.Clear();

    public override void Load()
    {
        Calls.Enqueue("Load()");
        Data = new Dictionary<string, string?>(_seed, StringComparer.OrdinalIgnoreCase);
    }

    public override bool TryGet(string key, out string? value)
    {
        Calls.Enqueue($"TryGet({key})");
        return base.TryGet(key, out value);
    }

    public override void Set(string key, string? value)
    {
        Calls.Enqueue($"Set({key})");
        base.Set(key, value);
    }

    public override IEnumerable<string> GetChildKeys(IEnumerable<string> earlierKeys, string? parentPath)
    {
        Calls.Enqueue($"GetChildKeys({parentPath ?? "<root>"})");
        return base.GetChildKeys(earlierKeys, parentPath);
    }
}

public sealed class SpySource(SpyProvider provider) : IConfigurationSource
{
    public IConfigurationProvider Build(IConfigurationBuilder builder) => provider;
}

public static class SpyExtensions
{
    public static IConfigurationBuilder AddSpy(this IConfigurationBuilder builder, SpyProvider provider)
        => builder.Add(new SpySource(provider));
}