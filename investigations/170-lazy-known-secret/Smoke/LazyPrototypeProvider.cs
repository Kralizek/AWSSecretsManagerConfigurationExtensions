using Microsoft.Extensions.Configuration;

namespace Investigation.LazyKnownSecret;

/// <summary>
/// Throwaway prototype of an on-demand provider scoped to a single, known target section.
/// It is NOT a proposed implementation: it exists so that the smoke tests can check whether the
/// semantics sketched in issue #170 are achievable on top of the public
/// <see cref="ConfigurationProvider"/> contract.
/// </summary>
/// <remarks>
/// Rules:
/// <list type="bullet">
///   <item><c>Load()</c> before first use does nothing; after first use it re-fetches (explicit reload).</item>
///   <item><c>TryGet</c> for a key outside the target section answers "not found" without fetching.</item>
///   <item><c>GetChildKeys</c> for the root or an ancestor of the target section synthesizes the next
///   path segment without fetching; for the target section or a descendant it fetches.</item>
///   <item>The first fetch is serialized; failures are not cached, so the next access retries.</item>
///   <item>Fetched keys outside the target section are rejected, because they could never be
///   reached without fetching (e.g. a custom <c>KeyGenerator</c> that escapes the section).</item>
/// </list>
/// </remarks>
/// <summary>How threads that arrive while the first fetch is in flight wait for it.</summary>
public enum FirstAccessWait
{
    /// <summary>Every caller enters a lock; the holder blocks on the fetch with <c>GetAwaiter().GetResult()</c>.</summary>
    Lock,

    /// <summary>As <see cref="Lock"/>, but the holder runs the fetch with <c>Task.Run</c> and blocks on that task.</summary>
    LockTaskRun,

    /// <summary>The first caller starts the fetch with <c>Task.Run</c>; every caller blocks on the same task.</summary>
    SharedTask,
}

public sealed class LazyPrototypeProvider : ConfigurationProvider
{
    private readonly string _target;
    private readonly string[] _targetSegments;
    private readonly Func<CancellationToken, Task<IDictionary<string, string?>>> _fetch;
    private readonly Lock _gate = new();
    private readonly FirstAccessWait _wait;
    private volatile bool _loaded;
    private Task? _loadTask;
    private int _fetchCount;

    public LazyPrototypeProvider(
        string targetSection,
        Func<CancellationToken, Task<IDictionary<string, string?>>> fetch,
        FirstAccessWait wait = FirstAccessWait.Lock)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetSection);
        _target = targetSection.Trim(':');
        _targetSegments = _target.Split(':');
        _fetch = fetch;
        _wait = wait;
    }

    public int FetchCount => Volatile.Read(ref _fetchCount);

    public bool IsLoaded => _loaded;

    public override void Load()
    {
        // Called by ConfigurationRoot's constructor and by IConfigurationRoot.Reload().
        if (_loaded)
            FetchAndApply();
    }

    public override bool TryGet(string key, out string? value)
    {
        if (!IsTargetOrDescendant(key))
        {
            value = null;
            return false;
        }

        EnsureLoaded();
        return base.TryGet(key, out value);
    }

    public override IEnumerable<string> GetChildKeys(IEnumerable<string> earlierKeys, string? parentPath)
    {
        if (_loaded)
            return base.GetChildKeys(earlierKeys, parentPath);

        if (parentPath is null)
            return Merge(earlierKeys, _targetSegments[0]);

        if (IsTargetOrDescendant(parentPath))
        {
            EnsureLoaded();
            return base.GetChildKeys(earlierKeys, parentPath);
        }

        var parentSegments = parentPath.Split(':');
        if (IsStrictAncestorOfTarget(parentSegments))
            return Merge(earlierKeys, _targetSegments[parentSegments.Length]);

        return Merge(earlierKeys, null);
    }

    private void EnsureLoaded()
    {
        if (_loaded) return;

        if (_wait == FirstAccessWait.SharedTask)
        {
            Task task;
            lock (_gate)
            {
                if (_loaded) return;
                task = _loadTask ??= Task.Run(async () =>
                {
                    Apply(await FetchAsync().ConfigureAwait(false));
                    _loaded = true;
                });
            }

            try
            {
                task.GetAwaiter().GetResult();
            }
            catch
            {
                lock (_gate)
                {
                    if (ReferenceEquals(_loadTask, task)) _loadTask = null;
                }
                throw;
            }
            return;
        }

        lock (_gate)
        {
            if (_loaded) return;
            if (_wait == FirstAccessWait.LockTaskRun)
                Apply(Task.Run(FetchAsync).GetAwaiter().GetResult());
            else
                FetchAndApply();
            _loaded = true;
        }
    }

    private Task<IDictionary<string, string?>> FetchAsync()
    {
        Interlocked.Increment(ref _fetchCount);
        return _fetch(CancellationToken.None);
    }

    private void FetchAndApply()
        => Apply(FetchAsync().ConfigureAwait(false).GetAwaiter().GetResult());

    private void Apply(IDictionary<string, string?> values)
    {

        var outside = values.Keys.Where(k => !IsTargetOrDescendant(k)).ToArray();
        if (outside.Length > 0)
            throw new InvalidOperationException(
                $"On-demand provider produced keys outside target section '{_target}': {string.Join(", ", outside)}");

        Data = new Dictionary<string, string?>(values, StringComparer.OrdinalIgnoreCase);
    }

    private bool IsTargetOrDescendant(string key)
        => key.Equals(_target, StringComparison.OrdinalIgnoreCase)
           || (key.Length > _target.Length
               && key[_target.Length] == ':'
               && key.StartsWith(_target, StringComparison.OrdinalIgnoreCase));

    private bool IsStrictAncestorOfTarget(string[] parentSegments)
    {
        if (parentSegments.Length >= _targetSegments.Length) return false;
        for (var i = 0; i < parentSegments.Length; i++)
        {
            if (!parentSegments[i].Equals(_targetSegments[i], StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    private static IEnumerable<string> Merge(IEnumerable<string> earlierKeys, string? own)
    {
        var all = own is null ? earlierKeys.ToList() : earlierKeys.Append(own).ToList();
        all.Sort(ConfigurationKeyComparer.Instance.Compare);
        return all;
    }
}

public sealed class LazyPrototypeSource(LazyPrototypeProvider provider) : IConfigurationSource
{
    public IConfigurationProvider Build(IConfigurationBuilder builder) => provider;
}