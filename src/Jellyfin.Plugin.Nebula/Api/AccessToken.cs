using System.Buffers.Text;
using System.Text.Json;

namespace Jellyfin.Plugin.Nebula.Api;

/// <summary>The short-lived JWT the content API takes.</summary>
internal sealed record AccessToken(string Value, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt, bool IsAnonymous)
{
    /// <summary>Reads expiry and account state. The signature is Nebula's to check, not ours.</summary>
    public static AccessToken Parse(string jwt, DateTimeOffset now)
    {
        try
        {
            using var claims = JsonDocument.Parse(Base64Url.DecodeFromChars(jwt.Split('.')[1]));
            var root = claims.RootElement;
            return new AccessToken(
                jwt,
                now,
                root.TryGetProperty("exp", out var exp) ? DateTimeOffset.FromUnixTimeSeconds((long)exp.GetDouble()) : now.AddMinutes(5),
                root.TryGetProperty("is_anonymous", out var anonymous) && anonymous.ValueKind == JsonValueKind.True);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or IndexOutOfRangeException or InvalidOperationException)
        {
            throw new NebulaException("Nebula returned an access token in an unknown format.");
        }
    }
}
