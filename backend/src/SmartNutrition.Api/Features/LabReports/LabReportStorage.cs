using System.Security.AccessControl;
using System.Security.Principal;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using SmartNutrition.Api.Features.Relationships;

namespace SmartNutrition.Api.Features.LabReports;

public interface ILabDocumentStorage
{
    bool IsConfigured => true;
    // The approved deployment provider owns encryption, restore and retention readiness.
    Task<bool> IsReadyForRealDataAsync(CancellationToken token) => Task.FromResult(false);
    Task<string> StoreAsync(byte[] bytes, CancellationToken token);
    Task<Stream> OpenAsync(string key, CancellationToken token);
    Task DeleteAsync(string key, CancellationToken token);
    Task SweepTemporaryAsync(DateTimeOffset now, CancellationToken token);
}

// Synthetic local Development only. No production provider, encryption or backup claim.
public sealed class LocalLabDocumentStorage : ILabDocumentStorage
{
    private readonly string? _root;
    public bool IsConfigured => _root is not null;
    public LocalLabDocumentStorage(IOptions<LabReportOptions> options, IWebHostEnvironment environment)
    {
        var settings = options.Value;
        var path = StoragePath(settings);
        if (!environment.IsDevelopment() ||
            !settings.SyntheticDevelopmentEnabled && !Directory.Exists(path)) return;
        if (!Path.IsPathFullyQualified(path)) throw new InvalidOperationException("A private synthetic document directory is required.");
        var root = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        var source = new DirectoryInfo(environment.ContentRootPath);
        for (var ancestor = source; ancestor is not null; ancestor = ancestor.Parent)
        {
            var git = Path.Combine(ancestor.FullName, ".git");
            if (!Directory.Exists(git) && !File.Exists(git)) continue;
            source = ancestor;
            break;
        }
        if (Within(root, source.FullName) || Within(source.FullName, root) ||
            environment.WebRootPath is { Length: > 0 } web && (Within(root, web) || Within(web, root)))
            throw new InvalidOperationException("Synthetic document storage must be outside the repository and webroot.");
        // Reject links in every existing ancestor before creating or opening anything.
        CheckAncestors(root);
        var directory = Directory.CreateDirectory(root);
        if (OperatingSystem.IsWindows())
        {
            var sid = WindowsIdentity.GetCurrent().User!;
            var acl = new DirectorySecurity(); acl.SetOwner(sid); acl.SetAccessRuleProtection(true, false);
            acl.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            directory.SetAccessControl(acl);
        }
        else File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        _root = root;
    }
    // Synthetic mode without an explicit path uses a per-user folder, so every developer's
    // checkout works without machine-specific settings and nothing lands in the repository.
    internal static string StoragePath(LabReportOptions settings) =>
        !settings.SyntheticDevelopmentEnabled || !string.IsNullOrWhiteSpace(settings.LocalStoragePath) ? settings.LocalStoragePath
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SmartNutrition", "lab-synthetic-documents");
    private static bool Within(string path, string root) => path.Equals(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    private static void CheckAncestors(string path)
    {
        for (var item = new DirectoryInfo(path); item is not null; item = item.Parent)
            if (item.Exists && (item.Attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidOperationException("Linked document directories are not permitted.");
    }
    internal static bool ValidKey(string key) => key.Length == 64 && key.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private string FilePath(string key, string extension = ".blob")
    {
        if (_root is null) throw new ResourceOperationException(500);
        if (!ValidKey(key)) throw new ResourceOperationException(500);
        CheckAncestors(_root);
        var path = Path.Combine(_root, key + extension);
        if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new ResourceOperationException(500);
        return path;
    }
    public async Task<string> StoreAsync(byte[] bytes, CancellationToken token)
    {
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        try
        {
            await using (var output = new FileStream(FilePath(key, ".part"), FileMode.CreateNew, FileAccess.Write, FileShare.None, 16384, true))
                await output.WriteAsync(bytes, token);
            File.Move(FilePath(key, ".part"), FilePath(key));
            // Uncommitted final objects are marked temporary as well. A DB-aware sweep
            // reconciles orphan blobs after a process failure between storage and DB commit.
            return key;
        }
        catch (Exception) when (!token.IsCancellationRequested) { throw new ResourceOperationException(500); }
    }
    public Task<Stream> OpenAsync(string key, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try { return Task.FromResult<Stream>(new FileStream(FilePath(key), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 65536, true)); }
        catch (Exception) { throw new ResourceOperationException(500); }
    }
    public Task DeleteAsync(string key, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try { File.Delete(FilePath(key)); File.Delete(FilePath(key, ".part")); return Task.CompletedTask; }
        catch (Exception) { throw new ResourceOperationException(500); }
    }
    public Task SweepTemporaryAsync(DateTimeOffset now, CancellationToken token)
    {
        if (_root is null) return Task.CompletedTask;
        CheckAncestors(_root);
        foreach (var path in Directory.EnumerateFiles(_root, "*.part", SearchOption.TopDirectoryOnly))
        {
            token.ThrowIfCancellationRequested(); var key = Path.GetFileNameWithoutExtension(path);
            if (ValidKey(key) && File.GetLastWriteTimeUtc(path) <= now.UtcDateTime.AddHours(-23)) File.Delete(FilePath(key, ".part"));
        }
        return Task.CompletedTask;
    }
    internal IEnumerable<string> OrphansOlderThan(DateTimeOffset now)
    {
        if (_root is null) return [];
        CheckAncestors(_root);
        return Directory.EnumerateFiles(_root, "*.blob", SearchOption.TopDirectoryOnly)
            .Where(p => ValidKey(Path.GetFileNameWithoutExtension(p)) && File.GetLastWriteTimeUtc(p) <= now.UtcDateTime.AddHours(-23))
            .Select(Path.GetFileNameWithoutExtension).Select(x => x!).ToArray();
    }
}
