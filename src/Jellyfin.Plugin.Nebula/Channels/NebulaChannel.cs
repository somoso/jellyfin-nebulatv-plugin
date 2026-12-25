using System.Globalization;
using Jellyfin.Plugin.Nebula.Accounts;
using Jellyfin.Plugin.Nebula.Api;
using Jellyfin.Plugin.Nebula.Playback;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Channels;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Nebula.Channels;

/// <summary>
/// The channel of one linked user, or a hidden placeholder while its slot is free.
/// </summary>
/// <remarks>Internal so that Jellyfin's own type scan doesn't pick it up: it is registered per slot.</remarks>
internal sealed class NebulaChannel(
    int slot,
    ChannelSlots slots,
    CatalogService catalog,
    StreamService streams,
    ILogger<NebulaChannel> logger) : IChannel, IHasCacheKey, IRequiresMediaInfoCallback
{
    private NebulaAccount? Account => slots.GetAccount(slot);

    public string Name => Account is { } account
        ? $"Nebula ({account.UserName})"
        : string.Create(CultureInfo.InvariantCulture, $"Nebula (unused {slot + 1})");

    public string Description => "Your Nebula library and everything on Nebula.";

    /// <summary>
    /// Gets the version of the data, which is part of Jellyfin's cache key. Changing it periodically
    /// refreshes listings sooner than Jellyfin's fixed three hours.
    /// </summary>
    public string DataVersion
    {
        get
        {
            var period = TimeSpan.FromMinutes(Math.Clamp(Plugin.Settings.RefreshMinutes, 1, 180)).Ticks;
            return string.Create(
                CultureInfo.InvariantCulture,
                $"1-{Account?.LinkedAt.Ticks}-{Plugin.Settings.MaxItemsPerFolder}-{DateTime.UtcNow.Ticks / period}");
        }
    }

    public string HomePageUrl => "https://nebula.tv";

    public ChannelParentalRating ParentalRating => ChannelParentalRating.GeneralAudience;

    public InternalChannelFeatures GetChannelFeatures() => new()
    {
        ContentTypes = [ChannelMediaContentType.Clip],
        MediaTypes = [ChannelMediaType.Video]
    };

    public bool IsEnabledFor(string userId)
        => Account is { } account && Guid.TryParse(userId, out var id) && id == account.UserId;

    /// <summary>Caches listings per user, so that a cached one is never served to someone else.</summary>
    public string? GetCacheKey(string? userId) => userId;

    public async Task<ChannelItemResult> GetChannelItems(InternalChannelItemQuery query, CancellationToken cancellationToken)
    {
        if (Account is not { } account)
        {
            return new ChannelItemResult();
        }

        if (query.UserId != account.UserId)
        {
            // Jellyfin hides the channel from others but doesn't check requests made with its id.
            throw new UnauthorizedAccessException("This Nebula channel belongs to another user.");
        }

        var path = string.IsNullOrEmpty(query.FolderId) ? ItemPath.Root(account.UserId) : ItemPath.TryParse(query.FolderId);
        if (path is not { } folder || folder.UserId != account.UserId)
        {
            throw new ArgumentException("Unknown Nebula folder.");
        }

        try
        {
            return await catalog.GetFolderAsync(folder, cancellationToken).ConfigureAwait(false);
        }
        catch (NebulaException ex)
        {
            // Jellyfin swallows this one, so it wouldn't be visible anywhere else.
            logger.LogError("Could not load {Folder} from Nebula: {Reason}", folder.Last, ex.Message);
            throw;
        }
    }

    public async Task<IEnumerable<MediaSourceInfo>> GetChannelItemMediaInfo(string id, CancellationToken cancellationToken)
    {
        if (Account is not { } account || ItemPath.TryParse(id) is not { VideoId: { } videoId } path || path.UserId != account.UserId)
        {
            return [];
        }

        return [await streams.CreateMediaSourceAsync(account.UserId, videoId, cancellationToken).ConfigureAwait(false)];
    }

    public IEnumerable<ImageType> GetSupportedChannelImages() => [ImageType.Primary];

    public Task<DynamicImageResponse> GetChannelImage(ImageType type, CancellationToken cancellationToken)
        => Task.FromResult(new DynamicImageResponse
        {
            HasImage = true,
            Format = ImageFormat.Png,
            Stream = typeof(NebulaChannel).Assembly.GetManifestResourceStream("Jellyfin.Plugin.Nebula.Web.channel.png")
        });
}
