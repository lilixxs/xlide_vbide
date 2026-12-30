using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Xlide.Vbe.Core.SettingsSync;

/// <summary>
/// Failure categories for end-to-end backup encryption and decryption.
/// </summary>
public enum SettingsSyncCryptoError
{
    PassphraseTooShort,
    PassphraseRequired,
    InvalidPassphrase,
    CorruptedEnvelope,
    UnsupportedVersion
}

/// <summary>
/// Exception thrown when encrypting or decrypting a cloud settings backup fails.
/// </summary>
public sealed class SettingsSyncCryptoException(SettingsSyncCryptoError errorCode, string message) : Exception(message)
{
    public SettingsSyncCryptoError ErrorCode { get; } = errorCode;
}

/// <summary>
/// Authenticated AES-256-GCM encryption with PBKDF2-SHA256 (600,000 iterations) key derivation.
/// </summary>
public static class SettingsSyncCrypto
{
    public const int MinPassphraseLength = 6;
    public const int MaxPassphraseLength = 1024;
    public const int Iterations = 600_000;
    private const int SaltBytes = 16;
    private const int NonceBytes = 12;
    private const int KeyBytes = 32;
    private const int TagBytes = 16;
    private static readonly byte[] AssociatedData = Encoding.UTF8.GetBytes("xlide-settings-encrypted:v1");

    public static bool IsEncryptedEnvelope(string rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("format", out var format)
                && format.ValueKind == JsonValueKind.String
                && string.Equals(format.GetString(), EncryptedSyncEnvelope.ExpectedFormat, StringComparison.Ordinal);
        }

        catch (JsonException)
        {
            return false;
        }
    }

    public static void ValidatePassphrase(string? passphrase)
    {
        var trimmed = passphrase?.Trim() ?? string.Empty;

        if (trimmed.Length < MinPassphraseLength)
        {
            throw new SettingsSyncCryptoException(
                SettingsSyncCryptoError.PassphraseTooShort,
                "Passphrase must be at least 6 characters."
            );
        }

        if (passphrase!.Length > MaxPassphraseLength)
        {
            throw new SettingsSyncCryptoException(
                SettingsSyncCryptoError.PassphraseTooShort,
                "Passphrase exceeds the maximum length."
            );
        }
    }

    public static string Encrypt(string plaintextJson, string passphrase)
    {
        ArgumentNullException.ThrowIfNull(plaintextJson);
        ValidatePassphrase(passphrase);

        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        var plaintext = Encoding.UTF8.GetBytes(plaintextJson);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[TagBytes];

        var key = DeriveKey(passphrase, salt, Iterations);

        try
        {
            using var aes = new AesGcm(key, TagBytes);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, AssociatedData);
        }

        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        var envelope = new EncryptedSyncEnvelope
        {
            Format = EncryptedSyncEnvelope.ExpectedFormat,
            Version = EncryptedSyncEnvelope.CurrentVersion,
            Kdf = "pbkdf2-sha256",
            Iterations = Iterations,
            Salt = Convert.ToBase64String(salt),
            Iv = Convert.ToBase64String(nonce),
            Ciphertext = Convert.ToBase64String(ciphertext),
            Tag = Convert.ToBase64String(tag)
        };

        return JsonSerializer.Serialize(envelope, SettingsSyncJsonContext.Default.EncryptedSyncEnvelope);
    }

    public static string Decrypt(string envelopeJson, string? passphrase)
    {
        if (string.IsNullOrWhiteSpace(passphrase))
        {
            throw new SettingsSyncCryptoException(
                SettingsSyncCryptoError.PassphraseRequired,
                "An encryption passphrase is required to decrypt this backup."
            );
        }

        EncryptedSyncEnvelope? envelope;

        try
        {
            envelope = JsonSerializer.Deserialize(envelopeJson, SettingsSyncJsonContext.Default.EncryptedSyncEnvelope);
        }

        catch (JsonException)
        {
            throw new SettingsSyncCryptoException(
                SettingsSyncCryptoError.CorruptedEnvelope,
                "Encrypted backup JSON is malformed."
            );
        }

        if (
            envelope is null
                || !string.Equals(envelope.Format, EncryptedSyncEnvelope.ExpectedFormat, StringComparison.Ordinal)
        )
        {
            throw new SettingsSyncCryptoException(
                SettingsSyncCryptoError.CorruptedEnvelope,
                "Backup is not a valid encrypted envelope."
            );
        }

        if (envelope.Version != EncryptedSyncEnvelope.CurrentVersion)
        {
            throw new SettingsSyncCryptoException(
                SettingsSyncCryptoError.UnsupportedVersion,
                "Unsupported encrypted backup version."
            );
        }

        if (
            !string.Equals(envelope.Kdf, "pbkdf2-sha256", StringComparison.Ordinal)
            || envelope.Iterations < 100_000
            || envelope.Iterations > 2_000_000
        )
        {
            throw new SettingsSyncCryptoException(
                SettingsSyncCryptoError.CorruptedEnvelope,
                "Encrypted backup uses unsupported key derivation parameters."
            );
        }

        byte[] salt;
        byte[] nonce;
        byte[] ciphertext;
        byte[] tag;

        try
        {
            salt = Convert.FromBase64String(envelope.Salt);
            nonce = Convert.FromBase64String(envelope.Iv);
            ciphertext = Convert.FromBase64String(envelope.Ciphertext);
            tag = Convert.FromBase64String(envelope.Tag);
        }

        catch (FormatException)
        {
            throw new SettingsSyncCryptoException(
                SettingsSyncCryptoError.CorruptedEnvelope,
                "Encrypted backup payload is not valid Base64."
            );
        }

        if (salt.Length != SaltBytes || nonce.Length != NonceBytes || tag.Length != TagBytes)
        {
            throw new SettingsSyncCryptoException(
                SettingsSyncCryptoError.CorruptedEnvelope,
                "Encrypted backup parameters have invalid lengths."
            );
        }

        var plaintext = new byte[ciphertext.Length];
        var key = DeriveKey(passphrase, salt, envelope.Iterations);

        try
        {
            using var aes = new AesGcm(key, TagBytes);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, AssociatedData);
        }

        catch (AuthenticationTagMismatchException)
        {
            throw new SettingsSyncCryptoException(
                SettingsSyncCryptoError.InvalidPassphrase,
                "Incorrect passphrase or tampered backup."
            );
        }

        catch (CryptographicException)
        {
            throw new SettingsSyncCryptoException(
                SettingsSyncCryptoError.InvalidPassphrase,
                "Incorrect passphrase or tampered backup."
            );
        }

        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        return Encoding.UTF8.GetString(plaintext);
    }

    private static byte[] DeriveKey(string passphrase, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(passphrase),
            salt,
            iterations,
            HashAlgorithmName.SHA256,
            KeyBytes
        );
}
