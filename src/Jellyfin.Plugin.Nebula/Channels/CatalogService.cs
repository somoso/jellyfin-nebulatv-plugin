using Jellyfin.Plugin.Nebula.Api;
using Jellyfin.Plugin.Nebula.Sync;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Model.Channels;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Nebula.Channels;

/// <summary>Turns Nebula's library and explore pages into channel folders.</summary>
public sealed class CatalogService(NebulaClient client, ProgressSyncService progressSync, ILogger<CatalogService> logger)
{
    private const string Newest = "-published_at";

    private const string Following = "following";
    private const string FollowedChannels = "channels";
    private const string WatchLater = "watch-later";
    private const string History = "history";
    private const string Explore = "explore";
    private const string Latest = "latest";
    private const string Categories = "categories";
    private const string ExclusivityPrefix = "x=";
    private const string CategoryPrefix = "cat=";
    private const string ChannelPrefix = "ch=";

    private static int Limit => Math.Clamp(Plugin.Settings.MaxItemsPerFolder, 1, 5000);

    /// <summary>Lists a folder.</summary>
    /// <remarks>
    /// Failures have to surface as exceptions. Jellyfin deletes the items missing from a result, so an
    /// empty list would wipe the folder.
    /// </remarks>
    internal async Task<ChannelItemResult> GetFolderAsync(ItemPath path, CancellationToken cancellationToken)
    {
        var items = path.Segments switch
        {
            [] =>
            [
                Folder(path, Following, "Latest Videos", "New videos from the channels you follow."),
                Folder(path, FollowedChannels, "Followed Channels", "The channels you follow."),
                Folder(path, WatchLater, "Watch Later", "Your Watch Later list."),
                Folder(path, History, "Watch History", "Videos you have started or finished."),
                Folder(path, Explore, "Explore", "Everything on Nebula.")
            ],
            [Following] => await GetVideosAsync(path, "video_episodes/", cancellationToken, ("following", "true"), ("ordering", Newest)).ConfigureAwait(false),
            [FollowedChannels] => await GetChannelsAsync(path, cancellationToken, ("following", "true"), ("ordering", "title")).ConfigureAwait(false),
            [WatchLater] => await GetVideosAsync(path, "user_playlists/watch-later/video_episodes/", cancellationToken, ("ordering", "-added_to_playlist")).ConfigureAwait(false),
            [History] => await GetVideosAsync(path, "video_episodes/", cancellationToken, ("progress", "any_progress"), ("ordering", "-progress")).ConfigureAwait(false),
            [Explore] =>
            [
                Folder(path, Latest, "Latest on Nebula", "The newest videos from all channels."),
                Folder(path, ExclusivityPrefix + "original", "Nebula Originals", "Videos made for Nebula."),
                Folder(path, ExclusivityPrefix + "plus", "Nebula Plus", "Extended and bonus videos."),
                Folder(path, ExclusivityPrefix + "first", "Nebula First", "Videos that are on Nebula before anywhere else."),
                Folder(path, Categories, "Categories", "Browse by topic."),
                Folder(path, FollowedChannels, "All Channels", "Every channel on Nebula.")
            ],
            [Explore, Latest] => await GetVideosAsync(path, "video_episodes/", cancellationToken, ("ordering", Newest)).ConfigureAwait(false),
            [Explore, FollowedChannels] => await GetChannelsAsync(path, cancellationToken, ("ordering", "title")).ConfigureAwait(false),
            [Explore, Categories] => await GetCategoriesAsync(path, cancellationToken).ConfigureAwait(false),
            [Explore, Categories, var category, FollowedChannels] => await GetChannelsAsync(
                path, cancellationToken, ("category", Value(category, CategoryPrefix)), ("ordering", "title")).ConfigureAwait(false),
            [Explore, Categories, var category] =>
            [
                Folder(path, FollowedChannels, "Channels", "The channels in this category."),
                .. await GetVideosAsync(
                    path, "video_episodes/", cancellationToken, ("category", Value(category, CategoryPrefix)), ("ordering", Newest)).ConfigureAwait(false)
            ],
            [Explore, var exclusivity] => await GetVideosAsync(
                path, "video_episodes/", cancellationToken, ("exclusivity", Value(exclusivity, ExclusivityPrefix)), ("ordering", Newest)).ConfigureAwait(false),
            [.., var channel] => await GetVideosAsync(
                path, $"video_channels/{Uri.EscapeDataString(Value(channel, ChannelPrefix))}/video_episodes/", cancellationToken, ("ordering", Newest)).ConfigureAwait(false)
        };

        return new ChannelItemResult { Items = items, TotalRecordCount = items.Count };
    }

    private static string Value(string segment, string prefix)
        => segment.StartsWith(prefix, StringComparison.Ordinal)
            ? segment[prefix.Length..]
            : throw new ArgumentException($"Unknown Nebula folder {segment}");

    private static ChannelItemInfo Folder(ItemPath parent, string segment, string name, string? overview, string? image = null)
        => new()
        {
            Id = parent.Append(segment).ToString(),
            Name = name,
            Overview = overview,
            ImageUrl = image,
            Type = ChannelItemType.Folder,
            FolderType = ChannelFolderType.Container
        };

    private static ChannelItemInfo Video(ItemPath parent, NebulaVideo video)
    {
        var published = video.PublishedAt?.UtcDateTime;
        return new ChannelItemInfo
        {
            Id = parent.AppendVideo(video.Id).ToString(),
            Name = string.IsNullOrWhiteSpace(video.Title) ? "Untitled" : video.Title,
            Overview = video.Description,
            Type = ChannelItemType.Media,
            MediaType = ChannelMediaType.Video,
            // Clips become plain videos, which Jellyfin doesn't try to match with film and TV databases.
            ContentType = ChannelMediaContentType.Clip,
            RunTimeTicks = video.Duration is > 0 ? TimeSpan.FromSeconds(video.Duration.Value).Ticks : null,
            PremiereDate = published,
            DateCreated = published,
            ProductionYear = published?.Year,
            Studios = string.IsNullOrEmpty(video.ChannelTitle) ? [] : [video.ChannelTitle],
            ImageUrl = video.Images?.GetValueOrDefault("thumbnail")?.WithWidth(960),
            ProviderIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [Plugin.ProviderKey] = video.Id }
        };
    }

    private async Task<List<ChannelItemInfo>> GetVideosAsync(
        ItemPath path, string endpoint, CancellationToken cancellationToken, params (string Key, string Value)[] query)
    {
        // A list that changes while it's being paged can repeat an entry.
        var videos = (await client.GetListAsync<NebulaVideo>(path.UserId, endpoint, query, Limit, cancellationToken).ConfigureAwait(false))
            .DistinctBy(v => v.Id)
            .ToList();

        if (Plugin.Settings.PullProgress && videos.Count > 0)
        {
            try
            {
                var progress = await client.GetProgressAsync(path.UserId, videos.Select(v => v.Id), cancellationToken).ConfigureAwait(false);
                await progressSync.ImportAsync(
                    path.UserId,
                    progress,
                    [.. videos.Where(v => progress.ContainsKey(v.Id)).Select(v => path.AppendVideo(v.Id).ToString())]).ConfigureAwait(false);
            }
            catch (NebulaException ex)
            {
                // Worth showing the folder without it.
                logger.LogWarning("Could not load Nebula watch progress: {Reason}", ex.Message);
            }
        }

        return videos.ConvertAll(v => Video(path, v));
    }

    private async Task<List<ChannelItemInfo>> GetChannelsAsync(
        ItemPath path, CancellationToken cancellationToken, params (string Key, string Value)[] query)
    {
        var channels = await client.GetListAsync<NebulaVideoChannel>(path.UserId, "video_channels/", query, Limit, cancellationToken).ConfigureAwait(false);
        return channels.DistinctBy(c => c.Id).Select(c => Folder(
            path,
            ChannelPrefix + c.Id,
            c.Title ?? "Untitled",
            c.Description,
            c.Images?.GetValueOrDefault("avatar")?.WithWidth(512))).ToList();
    }

    private async Task<List<ChannelItemInfo>> GetCategoriesAsync(ItemPath path, CancellationToken cancellationToken)
    {
        var categories = await client.GetListAsync<NebulaCategory>(
            path.UserId, "categories/", [("type", "video_channel")], Limit, cancellationToken).ConfigureAwait(false);
        return categories.DistinctBy(c => c.Slug).Select(c => Folder(path, CategoryPrefix + c.Slug, c.Title ?? c.Slug, null)).ToList();
    }
}
