using System.Security.Cryptography;
using System.Text;

namespace Glint.Platform;

/// <summary>Encrypts API keys with Windows DPAPI for the current user before they touch disk.</summary>
public static class SecretProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Glint.ApiKey.v1");

    public static string Protect(string secret)
    {
        if (string.IsNullOrEmpty(secret))
        {
            return "";
        }
        var data = ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), Entropy, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(data);
    }

    public static string Unprotect(string protectedSecret)
    {
        if (string.IsNullOrEmpty(protectedSecret))
        {
            return "";
        }
        try
        {
            var data = ProtectedData.Unprotect(Convert.FromBase64String(protectedSecret), Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(data);
        }
        catch (Exception error) when (error is CryptographicException or FormatException)
        {
            // Settings copied from another user or machine: the key has to be entered again.
            return "";
        }
    }
}
