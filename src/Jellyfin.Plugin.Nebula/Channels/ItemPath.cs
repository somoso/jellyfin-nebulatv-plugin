namespace Jellyfin.Plugin.Nebula.Channels;

/// <summary>
/// Builds and reads the ids given to Jellyfin: the user, then every folder on the way to the item.
/// </summary>
/// <remarks>
/// Jellyfin derives an item's identity from this id and an item can only be in one folder, so a video
/// listed in two folders needs two ids. The user is part of it because Jellyfin caches playback
/// information by this id alone, across channels.
/// </remarks>
internal readonly record struct ItemPath(Guid UserId, string[] Segments)
{
    private const string VideoPrefix = "v=";

    public string Last => Segments.Length == 0 ? string.Empty : Segments[^1];

    /// <summary>Gets the Nebula video id, or null for a folder.</summary>
    public string? VideoId => Last.StartsWith(VideoPrefix, StringComparison.Ordinal) ? Last[VideoPrefix.Length..] : null;

    public static ItemPath Root(Guid userId) => new(userId, []);

    public static ItemPath? TryParse(string? id)
    {
        var parts = id?.Split('/');
        return parts?.Length > 1 && Guid.TryParseExact(parts[0], "N", out var userId)
            ? new ItemPath(userId, parts[1..])
            : null;
    }

    public ItemPath Append(string segment) => new(UserId, [.. Segments, segment]);

    public ItemPath AppendVideo(string videoId) => Append(VideoPrefix + videoId);

    public override string ToString() => string.Join('/', Segments.Prepend(UserId.ToString("N")));
}
