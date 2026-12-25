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

        // There is no request for Jellyfin's own work.
        if (httpContext.HttpContext is { } context && !IsAllowed(context.User, path.UserId))
        {
            logger.LogWarning("Refused {Caller} a video from the Nebula channel of user {Owner}", GetUserId(context.User)?.ToString() ?? "a request without a login", path.UserId);
            return [];
        }

        var source = await streams.CreateMediaSourceAsync(path.UserId, videoId, cancellationToken).ConfigureAwait(false);
        source.Id = item.Id.ToString("N", CultureInfo.InvariantCulture);
        source.RunTimeTicks = item.RunTimeTicks;
        return [source];
    }

    public Task<ILiveStream> OpenMediaSource(string openToken, List<ILiveStream> currentLiveStreams, CancellationToken cancellationToken)
        => throw new NotSupportedException();

    /// <summary>Gets the user a request was made by, or null if it was made with a server API key or without a login.</summary>
    internal static Guid? GetUserId(ClaimsPrincipal caller)
        => Guid.TryParse(caller.FindFirstValue("Jellyfin-UserId"), out var id) && id != Guid.Empty ? id : null;

    /// <summary>
    /// Allows the owner, and server API keys, which have access to everything. Jellyfin accepts requests
    /// for streams and subtitles without a login, but the addresses it gives to players contain one.
    /// </summary>
    private static bool IsAllowed(ClaimsPrincipal caller, Guid owner)
        => caller.Identity?.IsAuthenticated == true
            && (GetUserId(caller) == owner
                || (bool.TryParse(caller.FindFirstValue("Jellyfin-IsApiKey"), out var isApiKey) && isApiKey));
}
