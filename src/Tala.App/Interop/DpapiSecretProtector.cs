using System.Security.Cryptography;
using System.Text;
using Tala.Core.Abstractions;

namespace Tala.App.Interop;

/// <summary>
/// Šifruje klíče přes Windows DPAPI pod účtem přihlášeného uživatele. Dešifrovat je jde jen
/// pod stejným účtem na stejném stroji, zkopírovaný settings.json jinde nefunguje.
/// Soubor je sdílený s tools/Tala.Bench.
/// </summary>
public sealed class DpapiSecretProtector : ISecretProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Tala.Settings.v1");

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
                "Klíč v nastavení nejde dešifrovat (soubor je z jiného účtu nebo stroje). Zadej klíč znovu v Nastavení.", ex);
        }
    }
}
