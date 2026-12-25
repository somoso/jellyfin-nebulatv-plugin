using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.Nebula.Api;
using MediaBrowser.Controller;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;

namespace Jellyfin.Plugin.Nebula.Playback;

/// <summary>Gives Jellyfin an address on this server to play a Nebula video from.</summary>
/// <remarks>
/// FFmpeg reads the playlist again whenever the viewer seeks. Going through this server means it gets
/// one with fresh credentials each time, and those never appear in media info, logs or clients.
/// </remarks>
public sealed partial class StreamService(NebulaClient client, IServerApplicationHost applicationHost)
{
    private static readonly TimeSpan _ticketLifetime = TimeSpan.FromHours(24);

    private readonly ConcurrentDictionary<string, Ticket> _tickets = new(StringComparer.Ordinal);
    private readonly Lock _ticketLock = new();

    /// <summary>Describes how to play a video.</summary>
    public async Task<MediaSourceInfo> CreateMediaSourceAsync(Guid userId, string videoId, CancellationToken cancellationToken)
    {
        var master = await LoadAsync(userId, videoId, cancellationToken).ConfigureAwait(false);
        var address = $"{applicationHost.GetApiUrlForLocalAccess()}/Nebula/Stream/{IssueTicket(userId, videoId)}";

        // Index -1 tells Jellyfin to let FFmpeg find the tracks, as their order isn't known up front.
        var streams = new List<MediaStream>
        {
            new()
            {
                Type = MediaStreamType.Video,
                Index = -1,
                IsDefault = true,
                Codec = master.Selected?.VideoCodec ?? "h264",
                Width = master.Selected?.Width is > 0 ? master.Selected.Width : null,
                Height = master.Selected?.Height is > 0 ? master.Selected.Height : null,
                BitRate = master.Selected?.Bandwidth is > 0 ? master.Selected.Bandwidth : null,
                RealFrameRate = master.Selected?.FrameRate,
                AverageFrameRate = master.Selected?.FrameRate
            },
            new()
            {
                Type = MediaStreamType.Audio,
                Index = -1,
                IsDefault = true,
                Codec = master.Selected?.AudioCodec ?? "aac",
                Channels = master.AudioChannels
            }
        };
        streams.AddRange(master.Subtitles.Select((subtitle, i) => new MediaStream
        {
            Type = MediaStreamType.Subtitle,
            Index = i,
            // Jellyfin would give clients the address below as it is if this matched their "vtt" exactly.
            Codec = "webvtt",
            Title = subtitle.Name,
            Language = subtitle.Language,
            IsForced = subtitle.Forced,
            IsExternal = true,
            SupportsExternalStream = true,
            Path = $"{address}/{i}.vtt"
        }));

        return new MediaSourceInfo
        {
            Name = "Nebula",
            Protocol = MediaProtocol.Http,
            Path = $"{address}/master.m3u8",
            Container = "hls",
            Bitrate = master.Selected?.Bandwidth is > 0 ? master.Selected.Bandwidth : null,
            MediaStreams = streams,
            // The address may only work from the server itself, so clients have to stream through Jellyfin.
            SupportsDirectPlay = false,
            SupportsDirectStream = true,
            SupportsTranscoding = true,
            SupportsProbing = false
        };
    }

    /// <summary>Gets the playlist for a ticket, or null if the ticket isn't valid.</summary>
    public async Task<string?> GetPlaylistAsync(string ticket, CancellationToken cancellationToken)
        => Redeem(ticket) is { } video
            ? (await LoadAsync(video.UserId, video.VideoId, cancellationToken).ConfigureAwait(false)).Playlist
            : null;

    /// <summary>Gets a subtitle track as a single WebVTT file, or null if there is no such track.</summary>
    public async Task<string?> GetSubtitleAsync(string ticket, int index, CancellationToken cancellationToken)
    {
        if (Redeem(ticket) is not { } video)
        {
            return null;
        }

        var master = await LoadAsync(video.UserId, video.VideoId, cancellationToken).ConfigureAwait(false);
        if (index < 0 || index >= master.Subtitles.Count)
        {
            return null;
        }

        var (text, address) = await client.GetTextAsync(master.Subtitles[index].Address, cancellationToken).ConfigureAwait(false);
        if (!text.StartsWith("#EXTM3U", StringComparison.Ordinal))
        {
            return text;
        }

        var segments = new List<string>();
        foreach (var segment in HlsMaster.GetSegments(text, address))
        {
            segments.Add((await client.GetTextAsync(segment, cancellationToken).ConfigureAwait(false)).Text);
        }

        return JoinSubtitles(segments);
    }

    /// <summary>Invalidates everything handed out for a user.</summary>
    public void Revoke(Guid userId)
    {
        foreach (var (key, ticket) in _tickets)
        {
            if (ticket.UserId == userId)
            {
                _tickets.TryRemove(key, out _);
            }
        }
    }

    /// <summary>Merges WebVTT segments, dropping repeated headers and cues that span two segments.</summary>
    internal static string JoinSubtitles(IEnumerable<string> segments)
    {
        var output = new StringBuilder("WEBVTT\n\n");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var segment in segments)
        {
            foreach (var block in BlankLineRegex().Split(segment.ReplaceLineEndings("\n")))
            {
                var cue = block.Trim('\n', '\uFEFF');
                if (cue.Contains("-->", StringComparison.Ordinal) && seen.Add(cue))
                {
                    output.Append(cue).Append("\n\n");
                }
            }
        }

        return output.ToString();
    }

    [GeneratedRegex("\n{2,}")]
    private static partial Regex BlankLineRegex();

    private async Task<HlsMaster> LoadAsync(Guid userId, string videoId, CancellationToken cancellationToken)
    {
        var (playlist, address) = await client.GetManifestAsync(userId, videoId, cancellationToken).ConfigureAwait(false);
        try
        {
            return HlsMaster.Parse(playlist, address, Plugin.Settings.MaxHeight);
        }
        catch (FormatException)
        {
            throw new NebulaException("Nebula did not return a playlist for this video.");
        }
    }

    private string IssueTicket(Guid userId, string videoId)
    {
        lock (_ticketLock)
        {
            var now = DateTime.UtcNow;
            var existing = default(string);
            foreach (var (key, ticket) in _tickets)
            {
                if (now - ticket.LastUsed > _ticketLifetime)
                {
                    _tickets.TryRemove(key, out _);
                }
                else if (ticket.UserId == userId && ticket.VideoId == videoId)
                {
                    existing = key;
                }
            }

            existing ??= Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
            _tickets[existing] = new Ticket(userId, videoId, now);
            return existing;
        }
    }

    private Ticket? Redeem(string key)
    {
        if (!_tickets.TryGetValue(key, out var ticket) || DateTime.UtcNow - ticket.LastUsed > _ticketLifetime)
        {
            return null;
        }

        _tickets.TryUpdate(key, ticket with { LastUsed = DateTime.UtcNow }, ticket);
        return ticket;
    }

    private sealed record Ticket(Guid UserId, string VideoId, DateTime LastUsed);
}
