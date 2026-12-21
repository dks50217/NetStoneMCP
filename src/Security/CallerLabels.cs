using System.Security.Cryptography;
using System.Text;

namespace NetStoneMCP.Security;

// Key names are chosen by the operator and logged as-is. Access emails are pseudonymized:
// correlatable within this process, without retaining an identity map.
public sealed class CallerLabels(bool logNames = false)
{
    internal static CallerLabels Masked { get; } = new();
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);

    public string Format(string name)
    {
        if (logNames || !name.StartsWith("access:", StringComparison.Ordinal)) return name;
        var digest = HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(name));
        return $"access:{Convert.ToHexString(digest, 0, 8)}";
    }
}
