using System.Security.Cryptography;
using System.Text;

namespace NetStoneMCP.Security;

// Keep audit events correlatable for this process without retaining an identity map.
public sealed class CallerLabels(bool logNames = false)
{
    internal static CallerLabels Masked { get; } = new();
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);

    public string Format(string name)
    {
        if (logNames) return name;
        var source = name.StartsWith("access:", StringComparison.Ordinal) ? "access" : "key";
        var digest = HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(name));
        return $"{source}:{Convert.ToHexString(digest, 0, 8)}";
    }
}
