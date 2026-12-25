using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.Nebula.Api;

// Nebula's API is undocumented, so everything that isn't essential is nullable.

public sealed record NebulaPage<T>(
    [property: JsonPropertyName("results")] IReadOnlyList<T>? Results,
    [property: JsonPropertyName("next")] string? Next);

public sealed record NebulaImage([property: JsonPropertyName("src")] string? Src)
{
    /// <summary>Gets the image scaled by Nebula's image server.</summary>
    public string? WithWidth(int width)
        => string.IsNullOrEmpty(Src) ? null : $"{Src}{(Src.Contains('?', StringComparison.Ordinal) ? '&' : '?')}width={width}";
}

public sealed record NebulaVideo(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("title")] string? Title,
    [property: JsonPropertyName("description")] string? Description,
    [property: JsonPropertyName("channel_title")] string? ChannelTitle,
    [property: JsonPropertyName("published_at")] DateTimeOffset? PublishedAt,
    [property: JsonPropertyName("duration")] double? Duration,
    [property: JsonPropertyName("images")] IReadOnlyDictionary<string, NebulaImage?>? Images);

public sealed record NebulaVideoChannel(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("title")] string? Title,
    [property: JsonPropertyName("description")] string? Description,
    [property: JsonPropertyName("images")] IReadOnlyDictionary<string, NebulaImage?>? Images);

public sealed record NebulaCategory(
    [property: JsonPropertyName("slug")] string Slug,
    [property: JsonPropertyName("title")] string? Title);

public sealed record NebulaProgress(
    [property: JsonPropertyName("value")] double? Value,
    [property: JsonPropertyName("completed")] bool? Completed);

public sealed record NebulaEngagement(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("progress")] NebulaProgress? Progress);
