using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Hisingen.Persistence.Storage;

namespace Hisingen.Persistence.Security;

public enum CredentialGrant
{
    Read = 0,
    Write = 1,
    Password = 2,
    ApiKey = 3,
    Identity = 4
}

/// <summary>
/// A credential slot. Provider and account are part of the key so two providers with the same
/// account identifier cannot share a grant, and read/write grants stay independent.
/// </summary>
public readonly record struct CredentialScope
{
    public CredentialScope(string provider, string accountId, CredentialGrant grant)
    {
        Provider = Normalize(provider, nameof(provider)).ToLowerInvariant();
        AccountId = Normalize(accountId, nameof(accountId));
        Grant = grant;
    }

    public string Provider { get; }
    public string AccountId { get; }
    public CredentialGrant Grant { get; }

    public string Key => $"{Provider}:{AccountId}:{Grant}";

    private static string Normalize(string value, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, name);
        var normalized = value.Trim().Normalize(NormalizationForm.FormC);
        if (normalized is "." or ".."
            || normalized.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) >= 0)
        {
            throw new ArgumentException("A credential scope component contains a path separator.", name);
        }

        return normalized;
    }
}

public interface IProtectedCredentialStore
{
    void Write(CredentialScope scope, string secret);
    string? Read(CredentialScope scope);
    bool Delete(CredentialScope scope);
    int DeleteAccount(string provider, string accountId);

    /// <summary>
    /// Writes <paramref name="secret"/> only when the slot still holds <paramref name="expected"/>.
    /// A rotated token from a stale provider must not resurrect a deleted grant or overwrite a
    /// newer rotation. Returns false without writing when the slot changed.
    /// </summary>
    bool TryWriteIfUnchanged(CredentialScope scope, string? expected, string secret)
    {
        if (!string.Equals(Read(scope), expected, StringComparison.Ordinal))
        {
            return false;
        }

        Write(scope, secret);
        return true;
    }
}

/// <summary>
/// DPAPI-protected files in the per-user local application data directory. The blobs use the
/// user scope, so decrypting them needs this Windows user. Nothing in this store is ever
/// included in a preferences or history export.
/// </summary>
public sealed class DpapiCredentialStore(
    string directory, byte[]? entropy = null, Action<Exception>? report = null) : IProtectedCredentialStore
{
    private static readonly byte[] DefaultEntropy = "Hisingen.Windows.Credentials.v1"u8.ToArray();
    // A replacement fails while any handle is reading the old file, so instances take turns.
    private static readonly object FileGate = new();
    private readonly byte[] entropy = entropy ?? DefaultEntropy;

    public DpapiCredentialStore() : this(AppDataDirectory.Combine("Credentials"))
    {
    }

    public void Write(CredentialScope scope, string secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        var blob = Protect(Encoding.UTF8.GetBytes(secret));
        var path = PathFor(scope);
        lock (FileGate)
        {
            Directory.CreateDirectory(directory);
            // Written beside the target and moved over it, so a crash or a failed write leaves
            // the previous credential whole. The name keeps the account prefix, so
            // DeleteAccount also removes a temporary file left by a crash.
            var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                {
                    stream.Write(blob);
                    stream.Flush(flushToDisk: true);
                }

                File.Move(temporary, path, overwrite: true);
                try
                {
                    File.Delete(LegacyPathFor(scope));
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // The versioned file is authoritative. The legacy copy remains readable only
                    // if the versioned file is later absent.
                }
            }
            finally
            {
                File.Delete(temporary);
            }
        }
    }

    public string? Read(CredentialScope scope)
    {
        var path = PathFor(scope);
        byte[]? blob;
        lock (FileGate)
        {
            blob = File.Exists(path)
                ? File.ReadAllBytes(path)
                : LegacyPathFor(scope) is { } legacy && File.Exists(legacy)
                    ? File.ReadAllBytes(legacy)
                    : null;
            if (blob is null)
            {
                return null;
            }
        }
        try
        {
            return Encoding.UTF8.GetString(Unprotect(blob));
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            // Unreadable here, perhaps only for now. Report it absent so the caller can sign in
            // again, and leave the file: a new grant replaces it and sign-out removes it.
            try
            {
                report?.Invoke(exception);
            }
            catch (Exception)
            {
            }

            return null;
        }
    }

    public bool TryWriteIfUnchanged(CredentialScope scope, string? expected, string secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        lock (FileGate)
        {
            if (!string.Equals(Read(scope), expected, StringComparison.Ordinal))
            {
                return false;
            }

            Write(scope, secret);
            return true;
        }
    }

    public bool Delete(CredentialScope scope)
    {
        lock (FileGate)
        {
            var removed = DeleteIfPresent(PathFor(scope));
            removed |= DeleteIfPresent(LegacyPathFor(scope));
            return removed;
        }

        static bool DeleteIfPresent(string path)
        {
            if (File.Exists(path))
            {
                File.Delete(path);
                return true;
            }

            return false;
        }
    }

    public int DeleteAccount(string provider, string accountId)
    {
        var scope = new CredentialScope(provider, accountId, CredentialGrant.Read);
        if (!Directory.Exists(directory))
        {
            return 0;
        }

        var currentPrefix = CurrentAccountPrefix(scope);
        var legacyPrefix = $"{Encode(scope.Provider)}_{Encode(scope.AccountId)}_";
        var removed = 0;
        lock (FileGate)
        {
            foreach (var path in Directory.EnumerateFiles(directory))
            {
                var file = Path.GetFileName(path);
                if (file.StartsWith(currentPrefix, StringComparison.Ordinal)
                    || file.StartsWith(legacyPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(path);
                    removed++;
                }
            }
        }

        return removed;
    }

    private string PathFor(CredentialScope scope) =>
        Path.Combine(directory, $"{CurrentAccountPrefix(scope)}{(int)scope.Grant}.bin");

    private static string CurrentAccountPrefix(CredentialScope scope) =>
        $"v2_{Hash(scope.Provider)}_{Hash(scope.AccountId)}_";

    private string LegacyPathFor(CredentialScope scope) =>
        Path.Combine(directory, $"{Encode(scope.Provider)}_{Encode(scope.AccountId)}_{(int)scope.Grant}.bin");

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    // Legacy v1 migration only. New files hash each component independently so Windows
    // case-folding and separator choices cannot collide.
    private static string Encode(string value) =>
        Uri.EscapeDataString(value).Replace("_", "%5F", StringComparison.Ordinal);

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public uint Size;
        public IntPtr Data;
    }

    // The user scope is the default; CRYPTPROTECT_LOCAL_MACHINE (0x4) is deliberately not set.
    private const uint CryptProtectUiForbidden = 0x1;

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CryptProtectData(
        ref DataBlob input, string? description, ref DataBlob optionalEntropy,
        IntPtr reserved, IntPtr prompt, uint flags, out DataBlob output);

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CryptUnprotectData(
        ref DataBlob input, out IntPtr description, ref DataBlob optionalEntropy,
        IntPtr reserved, IntPtr prompt, uint flags, out DataBlob output);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr handle);

    private byte[] Protect(byte[] plaintext)
    {
        var input = Allocate(plaintext);
        var appEntropy = Allocate(entropy);
        try
        {
            if (!CryptProtectData(ref input, "Hisingen credential", ref appEntropy,
                    IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out var output))
            {
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            }

            try
            {
                return Copy(output);
            }
            finally
            {
                LocalFree(output.Data);
            }
        }
        finally
        {
            for (var index = 0; index < input.Size; index++)
            {
                Marshal.WriteByte(input.Data, index, 0);
            }

            Marshal.FreeHGlobal(input.Data);
            Marshal.FreeHGlobal(appEntropy.Data);
        }
    }

    private byte[] Unprotect(byte[] ciphertext)
    {
        var input = Allocate(ciphertext);
        var appEntropy = Allocate(entropy);
        try
        {
            if (!CryptUnprotectData(ref input, out var description, ref appEntropy,
                    IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out var output))
            {
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            }

            try
            {
                return Copy(output);
            }
            finally
            {
                if (output.Data != IntPtr.Zero)
                {
                    for (var index = 0; index < output.Size; index++)
                    {
                        Marshal.WriteByte(output.Data, index, 0);
                    }
                    LocalFree(output.Data);
                }
                if (description != IntPtr.Zero)
                {
                    LocalFree(description);
                }
            }
        }
        finally
        {
            for (var index = 0; index < input.Size; index++)
            {
                Marshal.WriteByte(input.Data, index, 0);
            }

            Marshal.FreeHGlobal(input.Data);
            Marshal.FreeHGlobal(appEntropy.Data);
        }
    }

    private static DataBlob Allocate(byte[] bytes)
    {
        var pointer = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, pointer, bytes.Length);
        return new DataBlob { Size = (uint)bytes.Length, Data = pointer };
    }

    private static byte[] Copy(DataBlob blob)
    {
        var bytes = new byte[blob.Size];
        Marshal.Copy(blob.Data, bytes, 0, bytes.Length);
        return bytes;
    }
}

/// <summary>Process-local store used by tests and by callers that must never touch real secrets.</summary>
public sealed class InMemoryCredentialStore : IProtectedCredentialStore
{
    private readonly object gate = new();
    private readonly Dictionary<CredentialScope, string> secrets = [];

    public void Write(CredentialScope scope, string secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        lock (gate)
        {
            secrets[scope] = secret;
        }
    }

    public string? Read(CredentialScope scope)
    {
        lock (gate)
        {
            return secrets.GetValueOrDefault(scope);
        }
    }

    public bool TryWriteIfUnchanged(CredentialScope scope, string? expected, string secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        lock (gate)
        {
            if (!string.Equals(secrets.GetValueOrDefault(scope), expected, StringComparison.Ordinal))
            {
                return false;
            }

            secrets[scope] = secret;
            return true;
        }
    }

    public bool Delete(CredentialScope scope)
    {
        lock (gate)
        {
            return secrets.Remove(scope);
        }
    }

    public int DeleteAccount(string provider, string accountId)
    {
        var identity = new CredentialScope(provider, accountId, CredentialGrant.Read);
        lock (gate)
        {
            var matching = secrets.Keys
                .Where(candidate => candidate.Provider == identity.Provider
                    && candidate.AccountId == identity.AccountId)
                .ToArray();
            foreach (var scope in matching)
            {
                secrets.Remove(scope);
            }

            return matching.Length;
        }
    }
}
