using System.Collections.Concurrent;
using System.Net;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.Nebula.Accounts;
using Jellyfin.Plugin.Nebula.Api;
using Jellyfin.Plugin.Nebula.Channels;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Nebula.Sync;

/// <summary>Keeps watch progress the same in Jellyfin and on Nebula.</summary>
public sealed class ProgressSyncService(
    NebulaClient client,
    AccountStore accounts,
    ILibraryManager libraryManager,
    IUserManager userManager,
    IUserDataManager userDataManager,
    ILogger<ProgressSyncService> logger) : BackgroundService
{
    /// <summary>Players report every few seconds, which is more often than Nebula needs to know.</summary>
    private static readonly TimeSpan _pushInterval = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan _retryInterval = TimeSpan.FromMinutes(1);

    /// <summary>How long after playing a video here what Nebula says about it may be out of date.</summary>
    private static readonly TimeSpan _settleTime = TimeSpan.FromMinutes(2);

    /// <summary>When to look again for items that Jellyfin is still creating.</summary>
    private static readonly TimeSpan[] _importDelays = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)];

    /// <summary>The newest state of each video that Nebula has yet to receive.</summary>
    private readonly ConcurrentDictionary<VideoKey, Push> _pending = new();
    private readonly ConcurrentDictionary<VideoKey, (DateTime At, PlayState State)> _recent = new();
    private readonly SemaphoreSlim _signal = new(0, 1);
    private readonly CancellationTokenSource _stopping = new();

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        userDataManager.UserDataSaved += OnUserDataSaved;
        return base.StartAsync(cancellationToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        userDataManager.UserDataSaved -= OnUserDataSaved;
        await _stopping.CancelAsync().ConfigureAwait(false);
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    public override void Dispose()
    {
        _stopping.Dispose();
        _signal.Dispose();
        base.Dispose();
    }

    /// <summary>Applies progress loaded from Nebula to the user's items.</summary>
    /// <param name="userId">The user.</param>
    /// <param name="progress">The progress by video id, most recently watched first if known.</param>
    /// <param name="listedItems">
    /// The ids of the items about to be listed. Jellyfin creates those only after the listing has been
    /// returned, and doesn't announce it, so any that are missing are looked for again shortly.
    /// </param>
    /// <returns>A task for the items that exist already.</returns>
    internal async Task ImportAsync(Guid userId, IReadOnlyDictionary<string, NebulaProgress> progress, IReadOnlyCollection<string>? listedItems = null)
    {
        var found = await ImportOnceAsync(userId, progress).ConfigureAwait(false);
        var missing = listedItems?.Where(id => !found.Contains(id)).ToList();
        if (missing is { Count: > 0 })
        {
            _ = ImportWhenCreatedAsync(userId, progress, missing, _stopping.Token);
        }
    }

    /// <summary>Forgets everything held for a user.</summary>
    internal void Forget(Guid userId)
    {
        foreach (var key in _pending.Keys.Concat(_recent.Keys).Where(k => k.UserId == userId).ToList())
        {
            _pending.TryRemove(key, out _);
            _recent.TryRemove(key, out _);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            DeleteOutdatedItems();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not remove outdated Nebula items");
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            await _signal.WaitAsync(_retryInterval, stoppingToken).ConfigureAwait(false);
            foreach (var (key, push) in _pending)
            {
                await SendAsync(key, push, stoppingToken).ConfigureAwait(false);
            }

            foreach (var (key, recent) in _recent)
            {
                if (DateTime.UtcNow - recent.At > _settleTime)
                {
                    _recent.TryRemove(new(key, recent));
                }
            }
        }
    }

    /// <summary>
    /// Deletes items whose ids were made without the account's secret, as version 1.0.1 did, or for an
    /// account that is gone. Jellyfin only does so once the owner opens the channel.
    /// </summary>
    /// <remarks>
    /// The new items get their progress from Nebula like any others. Nothing is sent there: Jellyfin
    /// doesn't report a deletion as a change of progress, and <see cref="OnUserDataSaved"/> ignores such items.
    /// </remarks>
    private void DeleteOutdatedItems()
    {
        var channels = libraryManager
            .GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.Channel] })
            .Where(c => c.Name.StartsWith("Nebula (", StringComparison.Ordinal));
        foreach (var channel in channels)
        {
            // Everything else is in one of the folders at the top, and goes with it.
            var outdated = libraryManager
                .GetItemList(new InternalItemsQuery { ParentId = channel.Id })
                .Where(i => ItemPath.GetUserId(i.ExternalId) is not null && ItemPath.TryParse(i.ExternalId, accounts) is null);
            foreach (var item in outdated)
            {
                libraryManager.DeleteItem(item, new DeleteOptions { DeleteFileLocation = false }, false);
            }
        }
    }

    private async Task SendAsync(VideoKey key, Push push, CancellationToken cancellationToken)
    {
        try
        {
            // The same video can be in several folders, each with an item of its own.
            await ApplyAsync(key.UserId, new Dictionary<string, PlayState> { [key.VideoId] = push.State }, push.ItemId).ConfigureAwait(false);

            if (push.State.Completed)
            {
                await client.SetCompletedAsync(key.UserId, key.VideoId, cancellationToken).ConfigureAwait(false);
            }
            else if (push.State.Seconds > 0)
            {
                await client.SetPositionAsync(key.UserId, key.VideoId, push.State.Seconds, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await client.ClearProgressAsync(key.UserId, key.VideoId, cancellationToken).ConfigureAwait(false);
            }

            logger.LogDebug("Sent {State} for {Video} to Nebula", push.State, key.VideoId);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (NebulaException ex) when (ex is not NebulaAuthException && ex.Status is null or >= HttpStatusCode.InternalServerError or HttpStatusCode.TooManyRequests)
        {
            logger.LogWarning("Could not send watch progress to Nebula, will try again: {Reason}", ex.Message);
            return;
        }
        catch (Exception ex)
        {
            logger.LogError("Could not send watch progress to Nebula: {Reason}", ex.Message);
        }

        // Leaves a newer state that arrived in the meantime in place.
        _pending.TryRemove(new(key, push));
    }

    private void OnUserDataSaved(object? sender, UserDataSaveEventArgs e)
    {
        if (!Plugin.Settings.PushProgress
            || ItemPath.TryParse(e.Item.ExternalId, accounts) is not { VideoId: { } videoId } path
            || !e.Item.ProviderIds.ContainsKey(Plugin.ProviderKey)
            || path.UserId != e.UserId
            || PlayState.From(e.UserData, e.SaveReason) is not { } state)
        {
            return;
        }

        var key = new VideoKey(e.UserId, videoId);
        var now = DateTime.UtcNow;
        if (e.SaveReason == UserDataSaveReason.PlaybackProgress
            && _recent.TryGetValue(key, out var recent)
            && (now - recent.At < _pushInterval || (state.Completed && recent.State.Completed)))
        {
            return;
        }

        _recent[key] = (now, state);
        _pending[key] = new Push(state, e.Item.Id);
        try
        {
            _signal.Release();
        }
        catch (SemaphoreFullException)
        {
            // Already about to run.
        }
    }

    private async Task ImportWhenCreatedAsync(
        Guid userId, IReadOnlyDictionary<string, NebulaProgress> progress, List<string> missing, CancellationToken cancellationToken)
    {
        try
        {
            foreach (var delay in _importDelays)
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                var found = await ImportOnceAsync(userId, progress).ConfigureAwait(false);
                if (missing.TrueForAll(found.Contains))
                {
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not import watch progress from Nebula");
        }
    }

    private Task<HashSet<string>> ImportOnceAsync(Guid userId, IReadOnlyDictionary<string, NebulaProgress> progress)
    {
        var states = new Dictionary<string, PlayState>(StringComparer.Ordinal);
        foreach (var (videoId, value) in progress)
        {
            // What was just watched here is newer than what Nebula knows.
            var key = new VideoKey(userId, videoId);
            if (!_pending.ContainsKey(key) && !(_recent.TryGetValue(key, out var recent) && DateTime.UtcNow - recent.At < _settleTime))
            {
                states[videoId] = PlayState.From(value);
            }
        }

        return ApplyAsync(userId, states, null, progress.Keys);
    }

    /// <summary>Applies states to every item showing one of the videos.</summary>
    /// <param name="userId">The user.</param>
    /// <param name="states">The states by video id.</param>
    /// <param name="playedItemId">The item a state came from, which is up to date already.</param>
    /// <param name="videoIds">The videos to look for, if more than those with a state.</param>
    /// <returns>The external ids of all items found.</returns>
    private async Task<HashSet<string>> ApplyAsync(
        Guid userId, Dictionary<string, PlayState> states, Guid? playedItemId, IEnumerable<string>? videoIds = null)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        string[] wanted = [.. videoIds ?? states.Keys];
        if (wanted.Length == 0 || userManager.GetUserById(userId) is not { } user)
        {
            return found;
        }

        var copies = libraryManager
            .GetItemList(new InternalItemsQuery { HasAnyProviderIds = new Dictionary<string, string[]> { [Plugin.ProviderKey] = wanted } })
            .Select(item => (Item: item, Path: ItemPath.TryParse(item.ExternalId, accounts)))
            .Where(x => x.Path?.UserId == userId && x.Path?.VideoId is not null)
            .ToLookup(x => x.Path!.Value.VideoId!, x => x.Item, StringComparer.Ordinal);

        // The first state is the most recent one. Keeping that order sorts "Continue Watching".
        var now = DateTime.UtcNow;
        foreach (var videoId in wanted)
        {
            var items = copies[videoId].OrderBy(i => i.ExternalId, StringComparer.Ordinal).ToList();
            found.UnionWith(items.Select(i => i.ExternalId));
            if (items.Count == 0 || !states.TryGetValue(videoId, out var state))
            {
                continue;
            }

            foreach (var item in items)
            {
                if (item.Id != playedItemId && userDataManager.GetUserData(user, item) is { } data && state.ApplyTo(data, now))
                {
                    // The reason keeps this from being sent back to Nebula.
                    userDataManager.SaveUserData(user, item, data, UserDataSaveReason.Import, CancellationToken.None);
                }
            }

            await ShowOnceAsync(items, state, playedItemId).ConfigureAwait(false);
            now = now.AddSeconds(-1);
        }

        return found;
    }

    /// <summary>Keeps a video that is in several folders from appearing more than once in "Continue Watching".</summary>
    /// <remarks>
    /// Jellyfin leaves virtual items out of that list and out of search, but still shows them in their folder.
    /// </remarks>
    private static async Task ShowOnceAsync(List<BaseItem> items, PlayState state, Guid? playedItemId)
    {
        var inProgress = state is { Completed: false, Seconds: > 0 };
        var shown = items.Find(i => i.Id == playedItemId) ?? items.Find(i => !i.IsVirtualItem) ?? items[0];
        foreach (var item in items)
        {
            var hide = inProgress && item != shown;
            if (item.IsVirtualItem != hide)
            {
                item.IsVirtualItem = hide;
                await item.UpdateToRepositoryAsync(ItemUpdateType.None, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private readonly record struct VideoKey(Guid UserId, string VideoId);

    private sealed record Push(PlayState State, Guid ItemId);
}
