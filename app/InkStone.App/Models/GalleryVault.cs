using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Windows.Security.Credentials.UI;

namespace InkStone.App.Models;

public enum GalleryVaultState { Missing, Ready, Unreadable }
public enum GalleryVaultOutcome { Verified, Canceled, Unavailable, IncorrectPassword, Changed, InvalidPassword, StorageError }
public readonly record struct GalleryVaultStatus(GalleryVaultState State, bool HelloEnabled);

public sealed class GalleryVaultResult
{
    public GalleryVaultOutcome Outcome { get; }
    public bool Succeeded => Outcome == GalleryVaultOutcome.Verified;
    internal GalleryVault? Issuer { get; }
    internal Guid Revision { get; }

    internal GalleryVaultResult(GalleryVaultOutcome outcome, GalleryVault? issuer = null, Guid revision = default) =>
        (Outcome, Issuer, Revision) = (outcome, issuer, revision);
}

/// <summary>Local gallery authorization. Password verifiers and Hello consent protect operations on this library.</summary>
public sealed class GalleryVault
{
    public const int MinimumPasswordLength = 1;
    private const int Iterations = 600_000, SaltBytes = 16, HashBytes = 32;
    private readonly string _directory, _configPath;
    private readonly Func<Task<bool>> _helloAvailable;
    private readonly Func<nint, string, Task<GalleryVaultOutcome>> _requestHello;

    internal static string DefaultDataRoot
    {
        get
        {
            string? local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
            if (string.IsNullOrEmpty(local)) local = Environment.GetEnvironmentVariable("APPDATA");
            if (string.IsNullOrEmpty(local)) local = Path.GetTempPath();
            return Path.GetFullPath(Path.Combine(local, "InkStone"));
        }
    }

    public GalleryVault(string? dataRoot = null) : this(dataRoot, WindowsHelloAvailableAsync, RequestWindowsHelloAsync) { }

    internal GalleryVault(string? dataRoot, Func<Task<bool>> helloAvailable,
        Func<nint, string, Task<GalleryVaultOutcome>> requestHello)
    {
        _directory = Path.GetFullPath(Path.Combine(dataRoot ?? DefaultDataRoot, "Library"));
        _configPath = Path.Combine(_directory, "vault.json");
        _helloAvailable = helloAvailable;
        _requestHello = requestHello;
    }

    public GalleryVaultStatus GetStatus()
    {
        try
        {
            var current = ReadConfiguration();
            return current == null ? new(GalleryVaultState.Missing, false) : new(GalleryVaultState.Ready, current.HelloEnabled);
        }
        catch (Exception e) when (IsStorageError(e)) { return new(GalleryVaultState.Unreadable, false); }
    }

    public async Task<bool> IsHelloAvailableAsync()
    {
        try { return await _helloAvailable(); }
        catch (Exception e) when (e is not OutOfMemoryException) { return false; }
    }

    public Task<GalleryVaultResult> VerifyPasswordAsync(string password) => Task.Run(() =>
    {
        try
        {
            var current = ReadConfiguration();
            if (current == null) return Failed(GalleryVaultOutcome.Changed);
            if (string.IsNullOrEmpty(password)) return Failed(GalleryVaultOutcome.IncorrectPassword);
            byte[] derived = Derive(password, current.Salt, current.Iterations);
            try
            {
                if (!CryptographicOperations.FixedTimeEquals(derived, current.Hash))
                    return Failed(GalleryVaultOutcome.IncorrectPassword);
            }
            finally { CryptographicOperations.ZeroMemory(derived); }
            return ConfirmCurrent(current);
        }
        catch (Exception e) when (IsStorageError(e)) { return Failed(GalleryVaultOutcome.StorageError); }
    });

    public async Task<GalleryVaultResult> VerifyHelloAsync(nint hwnd, string reason)
    {
        try
        {
            var current = ReadConfiguration();
            if (current == null) return Failed(GalleryVaultOutcome.Changed);
            if (!current.HelloEnabled) return Failed(GalleryVaultOutcome.Unavailable);
            var outcome = await ConfirmHelloAsync(hwnd, reason);
            return outcome == GalleryVaultOutcome.Verified ? ConfirmCurrent(current) : Failed(outcome);
        }
        catch (Exception e) when (IsStorageError(e)) { return Failed(GalleryVaultOutcome.StorageError); }
    }

    public async Task<GalleryVaultResult> InitializeAsync(string password, bool enableHello, bool hasLockedProjects, nint hwnd)
    {
        if (string.IsNullOrEmpty(password)) return Failed(GalleryVaultOutcome.InvalidPassword);
        try
        {
            if (ReadConfiguration() != null) return Failed(GalleryVaultOutcome.Changed);
            bool requiresHello = enableHello || hasLockedProjects || await Task.Run(IndexContainsLockedProjects);
            if (requiresHello)
            {
                var outcome = await ConfirmHelloAsync(hwnd, "验证身份以设置作品库保险箱");
                if (outcome != GalleryVaultOutcome.Verified) return Failed(outcome);
            }
            return await Task.Run(() =>
            {
                var next = NewPassword(password, enableHello);
                using var writer = AcquireWriteLock();
                if (ReadConfiguration() != null) return Failed(GalleryVaultOutcome.Changed);
                // Another window may have added a protected project while the setup dialog was open.
                if (!requiresHello && IndexContainsLockedProjects()) return Failed(GalleryVaultOutcome.Changed);
                WriteConfiguration(next, replace: false);
                return Authorized(next);
            });
        }
        catch (Exception e) when (IsStorageError(e)) { return Failed(GalleryVaultOutcome.StorageError); }
    }

    public Task<GalleryVaultResult> ChangePasswordAsync(string newPassword, GalleryVaultResult authorization)
    {
        if (string.IsNullOrEmpty(newPassword)) return Task.FromResult(Failed(GalleryVaultOutcome.InvalidPassword));
        return UpdateAsync(authorization, current => NewPassword(newPassword, current.HelloEnabled, current.MacTouchIdEnabled));
    }

    public async Task<GalleryVaultResult> SetHelloEnabledAsync(bool enabled, GalleryVaultResult authorization, nint hwnd)
    {
        try
        {
            var current = ReadConfiguration();
            if (!Matches(current, authorization)) return Failed(GalleryVaultOutcome.Changed);
            if (current!.HelloEnabled == enabled) return Authorized(current);
            if (enabled)
            {
                var outcome = await ConfirmHelloAsync(hwnd, "验证身份以启用 Windows Hello 作品解锁");
                if (outcome != GalleryVaultOutcome.Verified) return Failed(outcome);
            }
            return await UpdateAsync(authorization, previous => previous with { Revision = Guid.NewGuid(), HelloEnabled = enabled });
        }
        catch (Exception e) when (IsStorageError(e)) { return Failed(GalleryVaultOutcome.StorageError); }
    }

    private Task<GalleryVaultResult> UpdateAsync(GalleryVaultResult authorization, Func<Configuration, Configuration> update) =>
        Task.Run(() =>
        {
            try
            {
                if (authorization?.Issuer != this || !authorization.Succeeded) return Failed(GalleryVaultOutcome.Changed);
                using var writer = AcquireWriteLock();
                var current = ReadConfiguration();
                if (!Matches(current, authorization)) return Failed(GalleryVaultOutcome.Changed);
                var next = update(current!);
                WriteConfiguration(next, replace: true);
                return Authorized(next);
            }
            catch (Exception e) when (IsStorageError(e)) { return Failed(GalleryVaultOutcome.StorageError); }
        });

    private GalleryVaultResult ConfirmCurrent(Configuration expected) =>
        ReadConfiguration()?.Revision == expected.Revision ? Authorized(expected) : Failed(GalleryVaultOutcome.Changed);

    private bool Matches(Configuration? current, GalleryVaultResult? auth) =>
        current != null && auth?.Issuer == this && auth.Succeeded && auth.Revision == current.Revision;

    private GalleryVaultResult Authorized(Configuration current) => new(GalleryVaultOutcome.Verified, this, current.Revision);
    private static GalleryVaultResult Failed(GalleryVaultOutcome outcome) => new(outcome);

    private sealed record Configuration(Guid Revision, int Iterations, byte[] Salt, byte[] Hash, bool HelloEnabled, bool MacTouchIdEnabled);

    private static byte[] Derive(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, HashBytes);

    private static Configuration NewPassword(string password, bool helloEnabled, bool macTouchIdEnabled = false)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(SaltBytes);
        return new(Guid.NewGuid(), Iterations, salt, Derive(password, salt, Iterations), helloEnabled, macTouchIdEnabled);
    }

    private static FileStream OpenForRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

    private Configuration? ReadConfiguration()
    {
        try
        {
            using var file = OpenForRead(_configPath);
            if (file.Length > 16 * 1024) throw new InvalidDataException();
            using var doc = JsonDocument.Parse(file);
            var root = doc.RootElement;
            int rounds = root.GetProperty("iterations").GetInt32();
            byte[] salt = root.GetProperty("saltBase64").GetBytesFromBase64();
            byte[] hash = root.GetProperty("hashBase64").GetBytesFromBase64();
            if (rounds is < 100_000 or > 2_000_000 || salt.Length != SaltBytes || hash.Length != HashBytes)
                throw new InvalidDataException();
            if (root.TryGetProperty("version", out var version))
            {
                var revision = root.GetProperty("revision").GetGuid();
                if (version.GetInt32() != 1 || revision == Guid.Empty) throw new InvalidDataException();
                bool macBiometrics = root.TryGetProperty("touchIDEnabled", out var mac) && mac.GetBoolean();
                return new(revision, rounds, salt, hash, root.GetProperty("windowsHelloEnabled").GetBoolean(), macBiometrics);
            }
            // A migrated macOS library can use its original password. Touch ID consent is device-local.
            bool touchId = root.GetProperty("touchIDEnabled").GetBoolean();
            if (root.TryGetProperty("revision", out _) || root.TryGetProperty("windowsHelloEnabled", out _))
                throw new InvalidDataException();
            file.Position = 0;
            return new(new Guid(SHA256.HashData(file).AsSpan(0, 16)), rounds, salt, hash, false, touchId);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private bool IndexContainsLockedProjects()
    {
        try
        {
            using var index = OpenForRead(Path.Combine(_directory, "library.json"));
            using var doc = JsonDocument.Parse(index);
            return doc.RootElement.GetProperty("projects").EnumerateArray().Any(p => p.GetProperty("isLocked").GetBoolean());
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private FileStream AcquireWriteLock()
    {
        Directory.CreateDirectory(_directory);
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            try { return new FileStream(Path.Combine(_directory, "vault.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException e) when ((e.HResult & 0xffff) is 32 or 33 && elapsed.Elapsed < TimeSpan.FromSeconds(5))
            { Thread.Sleep(20); }
        }
    }

    private void WriteConfiguration(Configuration next, bool replace)
    {
        string pending = Path.Combine(_directory, $"vault.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using var writer = new Utf8JsonWriter(output);
                writer.WriteStartObject();
                writer.WriteNumber("version", 1);
                writer.WriteString("revision", next.Revision);
                writer.WriteNumber("iterations", next.Iterations);
                writer.WriteBase64String("saltBase64", next.Salt);
                writer.WriteBase64String("hashBase64", next.Hash);
                writer.WriteBoolean("windowsHelloEnabled", next.HelloEnabled);
                // macOS requires this key to recognize the vault when the library is moved back.
                writer.WriteBoolean("touchIDEnabled", next.MacTouchIdEnabled);
                writer.WriteEndObject();
                writer.Flush();
                output.Flush(flushToDisk: true);
            }
            File.Move(pending, _configPath, overwrite: replace);
        }
        finally { File.Delete(pending); }
    }

    private static bool IsStorageError(Exception e) => e is IOException or UnauthorizedAccessException or JsonException
        or KeyNotFoundException or InvalidOperationException or FormatException or CryptographicException or InvalidDataException;

    private async Task<GalleryVaultOutcome> ConfirmHelloAsync(nint hwnd, string reason)
    {
        if (hwnd == 0 || !await IsHelloAvailableAsync()) return GalleryVaultOutcome.Unavailable;
        try { return await _requestHello(hwnd, reason); }
        catch (OperationCanceledException) { return GalleryVaultOutcome.Canceled; }
        catch (Exception e) when (e is not OutOfMemoryException) { return GalleryVaultOutcome.Unavailable; }
    }

    private static async Task<bool> WindowsHelloAvailableAsync() =>
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) &&
        await UserConsentVerifier.CheckAvailabilityAsync() == UserConsentVerifierAvailability.Available;

    private static async Task<GalleryVaultOutcome> RequestWindowsHelloAsync(nint hwnd, string reason)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) || hwnd != GetForegroundWindow() ||
            GetWindowThreadProcessId(hwnd, out uint pid) == 0 || pid != Environment.ProcessId)
            return GalleryVaultOutcome.Unavailable;
        var result = await UserConsentVerifierInterop.RequestVerificationForWindowAsync(hwnd, reason);
        return result switch
        {
            UserConsentVerificationResult.Verified => GalleryVaultOutcome.Verified,
            UserConsentVerificationResult.Canceled => GalleryVaultOutcome.Canceled,
            _ => GalleryVaultOutcome.Unavailable,
        };
    }

    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);
}
