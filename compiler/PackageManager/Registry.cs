using System.Net.Http;
using System.Text.Json;

namespace Nebra.PackageManager;

/// <summary>
/// Resolves bare alias specifiers (<c>nebra-http</c>) to git URLs via a remote JSON index
/// of shape <c>{ "name": "url", ... }</c>. The index is cached under
/// <c>$NEBRA_HOME/cache/registry/index.json</c> with a 24-hour TTL.
/// </summary>
public static class Registry
{
    public const string DefaultIndexUrl = "https://raw.githubusercontent.com/nebra-lang/pm-registry/main/index.json";
    private static readonly TimeSpan CacheTtl = TimeSpan.FromHours(24);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    /// <summary>
    /// The old index used in place of one that could not be loaded, and where from. A command does
    /// not try again for every package, which would take long and repeat the warning.
    /// </summary>
    private static (string Url, Dictionary<string, string> Index)? _outdated;

    private static string IndexCachePath => Path.Combine(NebraHome.CacheRoot, "registry", "index.json");

    /// <summary>
    /// Returns the effective registry URL. Honors the <c>NEBRA_REGISTRY</c> environment variable
    /// when set, otherwise falls back to <see cref="DefaultIndexUrl"/>.
    /// </summary>
    public static string EffectiveUrl()
    {
        var env = Environment.GetEnvironmentVariable("NEBRA_REGISTRY");
        return string.IsNullOrWhiteSpace(env) ? DefaultIndexUrl : env;
    }

    /// <summary>
    /// A location from the index with a version range added: after <c>@</c> for a shortcut such as
    /// <c>github:owner/repo/directory</c>, after <c>#</c> for a URL.
    /// </summary>
    public static string WithRange(string location, string? range)
    {
        if (string.IsNullOrEmpty(range)) return location;
        return location.Contains("://", StringComparison.Ordinal) ? $"{location}#{range}" : $"{location}@{range}";
    }

    /// <summary>
    /// The repository the index has for <paramref name="alias"/>, with the range asked for. In
    /// <paramref name="offline"/> mode the cached index is used, however old it is.
    /// </summary>
    public static async Task<PackageSpec> FindAsync(PackageSpec alias, bool forceRefresh, bool offline)
    {
        var location = offline ? ResolveFromCache(alias.AliasName!) : await ResolveAsync(alias.AliasName!, forceRefresh);
        if (location == null)
        {
            throw new PackageManagerException(offline
                ? $"offline mode: '{alias.AliasName}' is not in the cached registry index"
                : $"alias '{alias.AliasName}' not found in registry index ({EffectiveUrl()}). Use an explicit git spec (e.g. github:owner/repo) instead.");
        }

        var repository = PackageSpec.Parse(WithRange(location, alias.AliasRange));
        return repository.Kind == SpecKind.Git
            ? repository
            : throw new PackageManagerException($"alias '{alias.AliasName}' resolved to '{location}' which is not a git URL");
    }

    private static string? ResolveFromCache(string aliasName)
    {
        return TryReadAnyCache(out var index) ? index.GetValueOrDefault(aliasName) : null;
    }

    /// <summary>
    /// Resolves an alias name to a git URL. Returns <c>null</c> if the alias is not in the index.
    /// A name the cached index does not have refreshes it once before giving up, so a package
    /// published since the index was cached is found right away.
    /// </summary>
    public static async Task<string?> ResolveAsync(string aliasName, bool forceRefresh = false)
    {
        var index = await LoadIndexAsync(forceRefresh);
        if (index.TryGetValue(aliasName, out var url)) return url;
        if (forceRefresh) return null;

        var refreshed = await LoadIndexAsync(true);
        return refreshed.TryGetValue(aliasName, out var published) ? published : null;
    }

    /// <summary>
    /// Forces a refresh of the cached index from the network. Used by <c>nebra registry refresh</c>.
    /// </summary>
    public static async Task RefreshAsync()
    {
        await DownloadAndCacheAsync();
    }

    private static async Task<Dictionary<string, string>> LoadIndexAsync(bool forceRefresh)
    {
        if (!forceRefresh && TryReadFreshCache(out var cached))
            return cached;
        if (_outdated is { } known && known.Url == EffectiveUrl()) return known.Index;

        try
        {
            return await DownloadAndCacheAsync();
        }
        catch (Exception ex)
        {
            if (TryReadAnyCache(out var stale))
            {
                Console.Error.WriteLine($"warning: registry refresh failed ({ex.Message}); using stale cache");
                _outdated = (EffectiveUrl(), stale);
                return stale;
            }
            throw new PackageManagerException($"could not load registry index from {EffectiveUrl()}: {ex.Message}");
        }
    }

    private static async Task<Dictionary<string, string>> DownloadAndCacheAsync()
    {
        var url = EffectiveUrl();
        var json = await Http.GetStringAsync(url);
        var parsed = Parse(json);
        await CacheAsync(json);
        return parsed;
    }

    /// <summary>
    /// Replaces the cached index in one step, as another <c>nebra</c> may read it now. That it cannot
    /// be cached is no reason to fail: the index was downloaded.
    /// </summary>
    private static async Task CacheAsync(string json)
    {
        var unfinished = $"{IndexCachePath}.{Guid.NewGuid():N}";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(IndexCachePath)!);
            await File.WriteAllTextAsync(unfinished, json);
            File.Move(unfinished, IndexCachePath, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            await Console.Error.WriteLineAsync($"warning: the registry index could not be cached: {exception.Message}");
            if (File.Exists(unfinished)) File.Delete(unfinished);
        }
    }

    private static bool TryReadFreshCache(out Dictionary<string, string> result)
    {
        result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!File.Exists(IndexCachePath)) return false;
        var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(IndexCachePath);
        if (age > CacheTtl) return false;
        return TryReadAnyCache(out result);
    }

    private static bool TryReadAnyCache(out Dictionary<string, string> result)
    {
        result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!File.Exists(IndexCachePath)) return false;
        try
        {
            result = Parse(File.ReadAllText(IndexCachePath));
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static Dictionary<string, string> Parse(string json)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
            throw new PackageManagerException("registry index must be a JSON object of {name: url}");
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.String) continue;
            var url = prop.Value.GetString();
            if (!string.IsNullOrWhiteSpace(url)) result[prop.Name] = url!;
        }
        return result;
    }
}
