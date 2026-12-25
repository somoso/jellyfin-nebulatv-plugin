using Jellyfin.Plugin.Nebula.Api;
using Jellyfin.Plugin.Nebula.Sync;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.Nebula.Tests;

public class PlayStateTests
{
    [Theory]
    [InlineData(UserDataSaveReason.PlaybackProgress, false, 90, false, 90)]
    [InlineData(UserDataSaveReason.PlaybackProgress, true, 90, false, 90)] // Watching again.
    [InlineData(UserDataSaveReason.PlaybackFinished, true, 0, true, 0)]
    [InlineData(UserDataSaveReason.TogglePlayed, true, 90, true, 0)]
    [InlineData(UserDataSaveReason.TogglePlayed, false, 0, false, 0)]
    public void SendsWatchChanges(UserDataSaveReason reason, bool played, int seconds, bool completed, int expected)
        => Assert.Equal(new PlayState(completed, expected), PlayState.From(Data(played, seconds), reason));

    [Theory]
    [InlineData(UserDataSaveReason.PlaybackProgress, false)] // The first few percent, which Jellyfin doesn't keep.
    [InlineData(UserDataSaveReason.UpdateUserData, false)]
    [InlineData(UserDataSaveReason.UpdateUserRating, true)]
    [InlineData(UserDataSaveReason.PlaybackStart, true)]
    [InlineData(UserDataSaveReason.Import, true)]
    public void IgnoresOtherChanges(UserDataSaveReason reason, bool played)
        => Assert.Null(PlayState.From(Data(played, 0), reason));

    [Fact]
    public void AppliesPosition()
    {
        var data = Data(true, 0);

        Assert.True(PlayState.From(new NebulaProgress(42.7, false)).ApplyTo(data, DateTime.UnixEpoch));
        Assert.Equal((false, TimeSpan.FromSeconds(42).Ticks, DateTime.UnixEpoch), (data.Played, data.PlaybackPositionTicks, data.LastPlayedDate!.Value));
    }

    [Fact]
    public void AppliesCompletion()
    {
        var data = Data(false, 42);

        Assert.True(PlayState.From(new NebulaProgress(600, true)).ApplyTo(data, DateTime.UnixEpoch));
        Assert.Equal((true, 0L, 1), (data.Played, data.PlaybackPositionTicks, data.PlayCount));
    }

    [Fact]
    public void LeavesEqualStateAlone()
        => Assert.False(new PlayState(false, 42).ApplyTo(Data(false, 43), DateTime.UnixEpoch));

    private static UserItemData Data(bool played, int seconds)
        => new() { Key = "k", Played = played, PlaybackPositionTicks = TimeSpan.FromSeconds(seconds).Ticks };
}
