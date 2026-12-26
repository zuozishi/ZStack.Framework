using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace ZStack.QingTui.AspNetCore;

internal static class MessageSignature
{
    internal static string Query(HttpRequest request, string name)
    {
        var values = request.Query[name];
        if (values.Count != 1 || string.IsNullOrWhiteSpace(values[0]))
        {
            throw new FormatException();
        }
        return values[0]!;
    }

    internal static bool Verify(HttpRequest request, string ciphertext, QingTuiMessageCallbackOptions options,
        TimeProvider clock)
    {
        var nonce = Query(request, "nonce");
        var timestamp = Query(request, "timestamp");
        var signature = Query(request, "signature");
        var timestampValue = long.Parse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture);
        var sentAt = timestamp.Length switch
        {
            10 => DateTimeOffset.FromUnixTimeSeconds(timestampValue),
            13 => DateTimeOffset.FromUnixTimeMilliseconds(timestampValue),
            _ => throw new FormatException()
        };
        if ((clock.GetUtcNow() - sentAt).Duration() > options.TimestampTolerance ||
            string.IsNullOrWhiteSpace(ciphertext))
        {
            return false;
        }

        var parts = new[] { options.VerificationToken, timestamp, nonce, ciphertext };
        Array.Sort(parts, StringComparer.Ordinal);
        var expected = SHA1.HashData(Encoding.UTF8.GetBytes(string.Concat(parts)));
        var supplied = signature.Length == 40
            ? Convert.FromHexString(signature)
            : Convert.FromBase64String(signature);
        return CryptographicOperations.FixedTimeEquals(expected, supplied);
    }
}
