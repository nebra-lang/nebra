using System.Security.Cryptography;
using System.Text;

namespace Nebra.PackageManager;

/// <summary>
/// A lock that several <c>nebra</c> at once take before they change what they share. It is held by
/// having a file in <see cref="NebraHome.LockRoot"/> open, which the operating system ends with the
/// process, however that ends. The file itself stays and locks nothing.
/// </summary>
internal sealed class HomeLock : IDisposable
{
    private const int WouldBlockOnLinux = 11;
    private const int WouldBlockOnMac = 35;
    private const int SharingViolationOnWindows = unchecked((int)0x80070020);

    private static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan QuietTime = TimeSpan.FromSeconds(2);

    private readonly FileStream? _file;

    private HomeLock(FileStream? file) => _file = file;

    /// <summary>Taken to read or change the cached clone and the packages of the repository of <paramref name="spec"/>.</summary>
    public static Task<HomeLock> ForRepositoryAsync(PackageSpec spec)
    {
        var name = NameFor("repository", NebraHome.BareClonePath(spec.Host!, spec.Owner!, spec.Repo!));
        return AcquireAsync(name, isShared: false, $"is fetching {spec.RepositoryAddress}");
    }

    /// <summary>Taken to change the packages of the project in <paramref name="directory"/>.</summary>
    public static Task<HomeLock> ForProjectAsync(string directory)
    {
        var name = NameFor("project", Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)));
        return AcquireAsync(name, isShared: false, "is changing the packages of this project");
    }

    /// <summary>Taken to use the store and the cached clones, which any number of processes may do at once.</summary>
    public static Task<HomeLock> ForUsingCacheAsync() => AcquireAsync("cache", isShared: true, "is deleting the cache");

    /// <summary>Taken to delete the store and the cached clones, which waits until nobody uses them.</summary>
    public static Task<HomeLock> ForDeletingCacheAsync() => AcquireAsync("cache", isShared: false, "is using the cache");

    public void Dispose() => _file?.Dispose();

    private static string NameFor(string kind, string path)
    {
        return $"{kind}-{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..32]}";
    }

    /// <summary>
    /// Waits until the lock <paramref name="name"/> is free and takes it. In a home nobody can write
    /// to there is nothing to protect, so the command goes on without a lock.
    /// </summary>
    private static async Task<HomeLock> AcquireAsync(string name, bool isShared, string activity)
    {
        var path = Path.Combine(NebraHome.LockRoot, name + ".lock");
        var reportAt = DateTime.UtcNow + QuietTime;
        while (true)
        {
            try
            {
                Directory.CreateDirectory(NebraHome.LockRoot);
                return new HomeLock(isShared
                    ? new FileStream(path, FileMode.OpenOrCreate, FileAccess.Read, FileShare.Read)
                    : new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
            }
            catch (IOException exception) when (exception.HResult is WouldBlockOnLinux or WouldBlockOnMac or SharingViolationOnWindows)
            {
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return new HomeLock(null);
            }

            if (DateTime.UtcNow >= reportAt)
            {
                await Console.Error.WriteLineAsync($"Another nebra {activity}, waiting for it to finish...");
                reportAt = DateTime.MaxValue;
            }

            await Task.Delay(RetryInterval);
        }
    }
}
