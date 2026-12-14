using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace web_ui.Api;

public sealed class ExtensionKeyStore : IDisposable
{
    private const int MaximumCiphertextLength = 128 * 1024;
    private const int GcmNonceLength = 12;
    private const int GcmTagLength = 16;
    private readonly RSA _rsa;

    public ExtensionKeyStore(string dataDirectory, IDataProtectionProvider protectionProvider)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        ArgumentNullException.ThrowIfNull(protectionProvider);

        Directory.CreateDirectory(dataDirectory);
        var privateKeyPath = Path.Combine(dataDirectory, "extension-private-key.protected");
        var protector = protectionProvider.CreateProtector("GeminiWebApi.ExtensionPrivateKey.v1");
        _rsa = LoadOrCreateRsa(privateKeyPath, protector);
        PublicKeyPem = _rsa.ExportSubjectPublicKeyInfoPem();
    }

    public string PublicKeyPem { get; }

    public DecryptedCookiesPayload Decrypt(CookiesInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (string.IsNullOrWhiteSpace(input.EncryptedKey)
            || input.EncryptedKey.Length > 2048
            || string.IsNullOrWhiteSpace(input.Iv)
            || input.Iv.Length > 64
            || string.IsNullOrWhiteSpace(input.Ciphertext)
            || input.Ciphertext.Length > MaximumCiphertextLength * 2)
        {
            throw new FormatException("Encrypted payload fields are missing or exceed their size limits.");
        }

        var encryptedKey = Convert.FromBase64String(input.EncryptedKey);
        var nonce = Convert.FromBase64String(input.Iv);
        var ciphertextAndTag = Convert.FromBase64String(input.Ciphertext);
        if (nonce.Length != GcmNonceLength
            || ciphertextAndTag.Length <= GcmTagLength
            || ciphertextAndTag.Length > MaximumCiphertextLength)
        {
            throw new FormatException("Encrypted payload has invalid lengths.");
        }

        var aesKey = _rsa.Decrypt(encryptedKey, RSAEncryptionPadding.OaepSHA256);
        try
        {
            if (aesKey.Length != 32)
            {
                throw new CryptographicException("The encrypted AES key has an invalid length.");
            }

            var plaintext = new byte[ciphertextAndTag.Length - GcmTagLength];
            using var aes = new AesGcm(aesKey, GcmTagLength);
            aes.Decrypt(
                nonce,
                ciphertextAndTag.AsSpan(0, plaintext.Length),
                ciphertextAndTag.AsSpan(plaintext.Length, GcmTagLength),
                plaintext);
            return JsonSerializer.Deserialize<DecryptedCookiesPayload>(plaintext)
                ?? throw new JsonException("Decrypted payload is empty.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(aesKey);
        }
    }

    public void Dispose() => _rsa.Dispose();

    private static RSA LoadOrCreateRsa(string privateKeyPath, IDataProtector protector)
    {
        if (File.Exists(privateKeyPath))
        {
            return LoadRsa(privateKeyPath, protector);
        }

        using var generatedRsa = RSA.Create(3072);
        var privateKey = generatedRsa.ExportPkcs8PrivateKey();
        try
        {
            var protectedPrivateKey = protector.Protect(privateKey);
            try
            {
                using var stream = new FileStream(privateKeyPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                using var writer = new StreamWriter(stream);
                writer.Write(Convert.ToBase64String(protectedPrivateKey));
                writer.Flush();
                stream.Flush(true);
            }
            catch (IOException) when (File.Exists(privateKeyPath))
            {
                return LoadRsa(privateKeyPath, protector);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(protectedPrivateKey);
            }

            var rsa = RSA.Create();
            try
            {
                rsa.ImportPkcs8PrivateKey(privateKey, out _);
                return rsa;
            }
            catch (Exception exception) when (exception is CryptographicException or ArgumentException)
            {
                rsa.Dispose();
                throw;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(privateKey);
        }
    }

    private static RSA LoadRsa(string privateKeyPath, IDataProtector protector)
    {
        var protectedPrivateKey = Convert.FromBase64String(File.ReadAllText(privateKeyPath));
        var privateKey = protector.Unprotect(protectedPrivateKey);
        try
        {
            var rsa = RSA.Create();
            try
            {
                rsa.ImportPkcs8PrivateKey(privateKey, out _);
                return rsa;
            }
            catch (Exception exception) when (exception is CryptographicException or ArgumentException)
            {
                rsa.Dispose();
                throw;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(protectedPrivateKey);
            CryptographicOperations.ZeroMemory(privateKey);
        }
    }
}
