using Jellyfin.Plugin.Nebula.Api;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.Nebula.Sync;

/// <summary>A watch state in the terms both sides share.</summary>
/// <param name="Completed">Whether the video counts as watched.</param>
/// <param name="Seconds">Where to resume, if it isn't completed.</param>
internal readonly record struct PlayState(bool Completed, int Seconds)
{
    /// <summary>Positions closer than this are the same, since Nebula only stores whole seconds.</summary>
    private static readonly TimeSpan _tolerance = TimeSpan.FromSeconds(2);

    public static PlayState From(NebulaProgress progress)
        => progress.Completed == true ? new PlayState(true, 0) : new PlayState(false, (int)Math.Max(0, progress.Value ?? 0));

    /// <summary>Gets the state to send to Nebula, or null if this change says nothing about watching.</summary>
    public static PlayState? From(UserItemData data, UserDataSaveReason reason)
    {
        var seconds = (int)TimeSpan.FromTicks(data.PlaybackPositionTicks).TotalSeconds;
        switch (reason)
        {
            case UserDataSaveReason.TogglePlayed:
                return data.Played ? new PlayState(true, 0) : new PlayState(false, seconds);
            case UserDataSaveReason.PlaybackProgress:
            case UserDataSaveReason.PlaybackFinished:
            case UserDataSaveReason.UpdateUserData:
                // Jellyfin keeps the position at zero during the first few percent of a video. That is
                // no reason to throw away the position Nebula has.
                return seconds > 0 ? new PlayState(false, seconds) : data.Played ? new PlayState(true, 0) : null;
            default:
                return null;
        }
    }

    /// <summary>Updates Jellyfin's data to this state.</summary>
    /// <returns>Whether anything changed.</returns>
    public bool ApplyTo(UserItemData data, DateTime now)
    {
        var position = TimeSpan.FromSeconds(Seconds);
        if (data.Played == Completed && (TimeSpan.FromTicks(data.PlaybackPositionTicks) - position).Duration() < _tolerance)
        {
            return false;
        }

        data.Played = Completed;
        data.PlaybackPositionTicks = position.Ticks;
        if (Completed)
        {
            data.PlayCount = Math.Max(1, data.PlayCount);
        }

        if (Completed || Seconds > 0)
        {
            // Nebula doesn't say when it was watched.
            data.LastPlayedDate = now;
        }

        return true;
    }
}
