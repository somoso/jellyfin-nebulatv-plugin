using System.Globalization;
using System.Security.Claims;
using Jellyfin.Plugin.Nebula.Accounts;
using Jellyfin.Plugin.Nebula.Channels;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Nebula.Playback;

/// <summary>Tells Jellyfin how to play the channels' videos. Jellyfin finds this class by itself.</summary>
/// <remarks>
/// Channels can do this too, through IRequiresMediaInfoCallback, but Jellyfin remembers their answer for
/// everyone. This is asked every time, so it can check who is asking.
/// </remarks>
public sealed class NebulaMediaSourceProvider(
    AccountStore accounts,
    StreamService streams,
    IHttpContextAccessor httpContext,
    ILogger<NebulaMediaSourceProvider> logger) : IMediaSourceProvider
{
    public async Task<IEnumerable<MediaSourceInfo>> GetMediaSources(BaseItem item, CancellationToken cancellationToken)
    {
        if (ItemPath.TryParse(item.ExternalId, accounts) is not { VideoId: { } videoId } path)
        {
            return [];
        }

        // Nobody is known for Jellyfin's own work, for server API keys, and for requests that Jellyfin
        // accepts without a login, such as those players make for subtitles.
        if (httpContext.HttpContext?.User is { } caller && GetUserId(caller) is { } callerId && callerId != path.UserId)
        {
            logger.LogWarning("Refused user {Caller} a video from the Nebula channel of user {Owner}", callerId, path.UserId);
            return [];
        }

        var source = await streams.CreateMediaSourceAsync(path.UserId, videoId, cancellationToken).ConfigureAwait(false);
        source.Id = item.Id.ToString("N", CultureInfo.InvariantCulture);
        source.RunTimeTicks = item.RunTimeTicks;
        return [source];
    }

    public Task<ILiveStream> OpenMediaSource(string openToken, List<ILiveStream> currentLiveStreams, CancellationToken cancellationToken)
        => throw new NotSupportedException();

    /// <summary>Gets the user a request was made by, or null for server API keys, which belong to nobody.</summary>
    internal static Guid? GetUserId(ClaimsPrincipal caller)
        => Guid.TryParse(caller.FindFirstValue("Jellyfin-UserId"), out var id) && id != Guid.Empty ? id : null;
}
