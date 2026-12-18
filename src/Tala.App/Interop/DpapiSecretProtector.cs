using System.Security.Cryptography;
using System.Text;
using Tala.Core.Abstractions;

namespace Tala.App.Interop;

/// <summary>
/// Encrypts keys with Windows DPAPI under the signed-in user account. They can be decrypted only
/// under the same account on the same machine; a copied settings.json does not work elsewhere.
/// The file is shared with tools/Tala.Bench.
/// </summary>
public sealed class DpapiSecretProtector : ISecretProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Tala.Settings.v1");

    public string Scheme => "dpapi";

    public string Protect(string plainText) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plainText), Entropy, DataProtectionScope.CurrentUser));

    public string Unprotect(string protectedText)
    {
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(protectedText), Entropy, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            throw new InvalidOperationException(
                "The key in the settings cannot be decrypted (the file comes from another account or machine). Enter the key again in Settings.", ex);
        }
    }
}
