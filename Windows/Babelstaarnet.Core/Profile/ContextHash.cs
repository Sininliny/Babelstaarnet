using System.Security.Cryptography;
using System.Text;

namespace Babelstaarnet.Core.Profile;

/// A short, one-way fingerprint of a sentence, so "the same sentence again"
/// can be recognised across devices without the sentence ever being stored.
public static class ContextHash
{
    public static string Of(string sentence)
    {
        var compact = string.Join(' ', sentence.Normalize().ToLowerInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes(compact), hash);
        return Convert.ToHexString(hash[..8]).ToLowerInvariant();
    }
}
