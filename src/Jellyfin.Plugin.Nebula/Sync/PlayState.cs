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

    /// <summary>How much of a video of unknown length has to be watched before its position counts.</summary>
    private static readonly TimeSpan _minimum = TimeSpan.FromSeconds(30);

    public static PlayState From(NebulaProgress progress)
        => progress.Completed == true ? new PlayState(true, 0) : new PlayState(false, (int)Math.Max(0, progress.Value ?? 0));

    /// <summary>Gets the state from how far a player got, or null if that is too little to count.</summary>
    /// <param name="position">The position in ticks.</param>
    /// <param name="length">The video's length in ticks, if known.</param>
    /// <param name="minPercent">Up to where a position doesn't count.</param>
    /// <param name="maxPercent">From where on a video counts as watched.</param>
    public static PlayState? From(long position, long? length, int minPercent, int maxPercent)
    {
        var reached = new PlayState(false, (int)TimeSpan.FromTicks(position).TotalSeconds);
        if (length is not > 0)
        {
            return position >= _minimum.Ticks ? reached : null;
        }

        var percent = 100m * position / length.Value;
        return percent > maxPercent || position >= length - TimeSpan.TicksPerSecond ? new PlayState(true, 0)
            : percent < minPercent || reached.Seconds == 0 ? null
            : reached;
    }

    /// <summary>
    /// Gets the state from a change made without playing the video, or null if it says nothing about watching.
    /// </summary>
    public static PlayState? From(UserItemData data, UserDataSaveReason reason)
    {
        var seconds = (int)TimeSpan.FromTicks(data.PlaybackPositionTicks).TotalSeconds;
        switch (reason)
        {
            case UserDataSaveReason.TogglePlayed:
                return data.Played ? new PlayState(true, 0) : new PlayState(false, seconds);
            case UserDataSaveReason.UpdateUserData:
                // Neither watched nor a position is no reason to throw away the position Nebula has.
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
