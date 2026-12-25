using Jellyfin.Plugin.Nebula.Accounts;
using Jellyfin.Plugin.Nebula.Api;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Nebula.Sync;

/// <summary>Imports what was watched on Nebula itself, outside Jellyfin.</summary>
public class SyncProgressTask(
    NebulaClient client,
    AccountStore accounts,
    ChannelSlots slots,
    ProgressSyncService progressSync,
    IUserManager userManager,
    ILogger<SyncProgressTask> logger) : IScheduledTask
{
    private const int RecentVideos = 100;

    public string Name => "Import Nebula watch progress";

    public string Key => "NebulaSyncProgress";

    public string Description => "Updates the progress of recently watched Nebula videos for everyone with a linked account.";

    public string Category => "Nebula";

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var all = accounts.GetAll();
        for (var i = 0; i < all.Count; i++)
        {
            var userId = all[i].UserId;
            if (userManager.GetUserById(userId) is null)
            {
                logger.LogInformation("Removing the Nebula account of deleted user {User}", userId);
                accounts.Remove(userId);
                slots.Release(userId);
                progressSync.Forget(userId);
            }
            else if (Plugin.Settings.PullProgress)
            {
                try
                {
                    var videos = await client.GetListAsync<NebulaVideo>(
                        userId, "video_episodes/", [("progress", "any_progress"), ("ordering", "-progress")], RecentVideos, cancellationToken).ConfigureAwait(false);
                    var states = await client.GetProgressAsync(userId, videos.Select(v => v.Id), cancellationToken).ConfigureAwait(false);
                    var ordered = new OrderedDictionary<string, NebulaProgress>(StringComparer.Ordinal);
                    foreach (var video in videos)
                    {
                        if (states.TryGetValue(video.Id, out var state))
                        {
                            ordered.TryAdd(video.Id, state);
                        }
                    }

                    await progressSync.ImportAsync(userId, ordered).ConfigureAwait(false);
                }
                catch (NebulaException ex)
                {
                    logger.LogError("Could not import Nebula progress for user {User}: {Reason}", userId, ex.Message);
                }
            }

            progress.Report(100d * (i + 1) / all.Count);
        }
    }

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        yield return new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.IntervalTrigger,
            IntervalTicks = TimeSpan.FromMinutes(15).Ticks
        };
    }
}
