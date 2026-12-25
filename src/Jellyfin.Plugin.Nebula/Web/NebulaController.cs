using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Jellyfin.Plugin.Nebula.Accounts;
using Jellyfin.Plugin.Nebula.Api;
using Jellyfin.Plugin.Nebula.Playback;
using Jellyfin.Plugin.Nebula.Sync;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Nebula.Web;

/// <summary>Lets users manage their own Nebula link and feeds playlists to FFmpeg.</summary>
[ApiController]
[Route("Nebula")]
public class NebulaController(
    AccountStore accounts,
    ChannelSlots slots,
    NebulaClient client,
    StreamService streams,
    ProgressSyncService progressSync,
    LinkLimiter limiter,
    IUserManager userManager,
    ILogger<NebulaController> logger) : ControllerBase
{
    /// <summary>Gets the page to link an account on. It works for users without access to the dashboard.</summary>
    [HttpGet("Link")]
    [AllowAnonymous]
    [ApiExplorerSettings(IgnoreApi = true)]
    public ActionResult GetLinkPage()
    {
        Response.Headers.ContentSecurityPolicy = "frame-ancestors 'none'";
        return File(
            typeof(NebulaController).Assembly.GetManifestResourceStream("Jellyfin.Plugin.Nebula.Web.link.html")!,
            "text/html; charset=utf-8");
    }

    /// <summary>Gets the state of the calling user's link.</summary>
    [HttpGet("Account")]
    [Authorize]
    public ActionResult<AccountStatus> GetAccount()
        => GetUserId() is { } userId ? Ok(GetStatus(userId)) : Forbid();

    /// <summary>Links the calling user to a Nebula account.</summary>
    [HttpPost("Account")]
    [Authorize]
    public async Task<ActionResult<AccountStatus>> LinkAccount([FromBody, Required] LinkRequest request, CancellationToken cancellationToken)
    {
        if (GetUserId() is not { } userId || userManager.GetUserById(userId) is not { } user)
        {
            return Forbid();
        }

        var apiKey = CleanApiKey(request.ApiKey);
        if (apiKey.Length == 0)
        {
            return BadRequest(new ErrorMessage("Paste your Nebula key."));
        }

        if (limiter.TryBegin(userId) is { } refusal)
        {
            return StatusCode(StatusCodes.Status429TooManyRequests, new ErrorMessage(refusal));
        }

        try
        {
            await client.VerifyApiKeyAsync(apiKey, cancellationToken).ConfigureAwait(false);

            Reset(userId);
            accounts.Set(new NebulaAccount(userId, accounts.Get(userId)?.UserName ?? user.Username, apiKey, DateTime.UtcNow));
            slots.Assign(userId);
            logger.LogInformation("Linked a Nebula account for user {User}", userId);
            return Ok(GetStatus(userId));
        }
        catch (NebulaAuthException)
        {
            // Not 401, which would tell clients that their Jellyfin session is over.
            return BadRequest(new ErrorMessage("Nebula did not accept that key. Check that you are signed in at nebula.tv and copied the whole value."));
        }
        catch (NebulaException ex)
        {
            logger.LogError("Could not link a Nebula account: {Reason}", ex.Message);
            return StatusCode(StatusCodes.Status502BadGateway, new ErrorMessage(ex.Message));
        }
        finally
        {
            limiter.End(userId);
        }
    }

    /// <summary>Removes the calling user's link and the stored key.</summary>
    [HttpDelete("Account")]
    [Authorize]
    public ActionResult<AccountStatus> UnlinkAccount()
    {
        if (GetUserId() is not { } userId)
        {
            return Forbid();
        }

        accounts.Remove(userId);
        slots.Release(userId);
        Reset(userId);
        return Ok(GetStatus(userId));
    }

    /// <summary>Gets a playlist for FFmpeg. The unguessable ticket is the authorization.</summary>
    [HttpGet("Stream/{ticket}/master.m3u8")]
    [AllowAnonymous]
    [ApiExplorerSettings(IgnoreApi = true)]
    public Task<ActionResult> GetPlaylist([FromRoute] string ticket, CancellationToken cancellationToken)
        => ServeAsync(() => streams.GetPlaylistAsync(ticket, cancellationToken), "application/vnd.apple.mpegurl");

    /// <summary>Gets a subtitle track.</summary>
    [HttpGet("Stream/{ticket}/{index:int}.vtt")]
    [AllowAnonymous]
    [ApiExplorerSettings(IgnoreApi = true)]
    public Task<ActionResult> GetSubtitle([FromRoute] string ticket, [FromRoute] int index, CancellationToken cancellationToken)
        => ServeAsync(() => streams.GetSubtitleAsync(ticket, index, cancellationToken), "text/vtt; charset=utf-8");

    /// <summary>Accepts the key however browsers copy it: alone, quoted, or as a whole cookie.</summary>
    internal static string CleanApiKey(string? input)
    {
        const string Cookie = "nebula_auth.apiToken";
        var key = input?.Trim() ?? string.Empty;
        var start = key.IndexOf(Cookie, StringComparison.Ordinal);
        if (start >= 0)
        {
            key = key[(start + Cookie.Length)..].TrimStart('"', '\'', ':', '=', ' ', '\t').Split(';')[0];
        }

        return Uri.UnescapeDataString(key.Trim('"', '\'', ';', ' ', '\t'));
    }

    private async Task<ActionResult> ServeAsync(Func<Task<string?>> load, string contentType)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            return await load().ConfigureAwait(false) is { } content ? Content(content, contentType) : NotFound();
        }
        catch (NebulaException ex)
        {
            logger.LogError("Could not load a stream from Nebula: {Reason}", ex.Message);
            return StatusCode(StatusCodes.Status502BadGateway);
        }
    }

    private void Reset(Guid userId)
    {
        streams.Revoke(userId);
        progressSync.Forget(userId);
    }

    private AccountStatus GetStatus(Guid userId)
    {
        var linked = accounts.Get(userId) is not null;
        return new AccountStatus(linked, linked && !slots.Assign(userId));
    }

    /// <summary>Gets the calling user, or null for server API keys, which belong to nobody.</summary>
    private Guid? GetUserId()
        => Guid.TryParse(User.FindFirstValue("Jellyfin-UserId"), out var id) && id != Guid.Empty ? id : null;

    /// <summary>What a user links with.</summary>
    public sealed record LinkRequest(string? ApiKey)
    {
        /// <summary>Keeps the credentials out of logs.</summary>
        public override string ToString() => nameof(LinkRequest);
    }

    /// <summary>The state of a link.</summary>
    /// <param name="Linked">Whether an account is linked.</param>
    /// <param name="RestartRequired">Whether the channel only appears after a server restart.</param>
    public sealed record AccountStatus(bool Linked, bool RestartRequired);

    /// <summary>A message for the user.</summary>
    public sealed record ErrorMessage(string Message);
}
