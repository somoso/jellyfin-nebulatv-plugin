using Jellyfin.Plugin.Nebula.Api;
using Jellyfin.Plugin.Nebula.Sync;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.Nebula.Tests;

public class PlayStateTests
{
    [Theory]
    [InlineData(600, 1200, false, 600)]
    [InlineData(1079, 1200, false, 1079)]
    [InlineData(1081, 1200, true, 0)]
    [InlineData(1200, 1200, true, 0)]
    [InlineData(30, 200, false, 30)] // Short, which Jellyfin counts as watched right away.
    [InlineData(300, 0, false, 300)] // Of unknown length, which Jellyfin does too.
    public void TellsWatchedFromPosition(int seconds, int length, bool completed, int expected)
        => Assert.Equal(new PlayState(completed, expected), Reached(seconds, length));

    [Theory]
    [InlineData(0, 1200)]
    [InlineData(59, 1200)]
    [InlineData(0, 0)]
    [InlineData(10, 0)]
    public void IgnoresTheBeginning(int seconds, int length) => Assert.Null(Reached(seconds, length));

    [Theory]
    [InlineData(UserDataSaveReason.UpdateUserData, true, 90, false, 90)]
    [InlineData(UserDataSaveReason.UpdateUserData, true, 0, true, 0)]
    [InlineData(UserDataSaveReason.TogglePlayed, true, 90, true, 0)]
    [InlineData(UserDataSaveReason.TogglePlayed, false, 0, false, 0)]
    public void SendsWatchChanges(UserDataSaveReason reason, bool played, int seconds, bool completed, int expected)
        => Assert.Equal(new PlayState(completed, expected), PlayState.From(Data(played, seconds), reason));

    [Theory]
    [InlineData(UserDataSaveReason.PlaybackProgress, true)] // Decided by the position instead.
    [InlineData(UserDataSaveReason.PlaybackFinished, true)]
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

    private static PlayState? Reached(int seconds, int length)
        => PlayState.From(TimeSpan.FromSeconds(seconds).Ticks, length == 0 ? null : TimeSpan.FromSeconds(length).Ticks, 5, 90);

    private static UserItemData Data(bool played, int seconds)
        => new() { Key = "k", Played = played, PlaybackPositionTicks = TimeSpan.FromSeconds(seconds).Ticks };
}
