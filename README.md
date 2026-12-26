# Nebula for Jellyfin

Watch [nebula.tv](https://nebula.tv) in Jellyfin with your own Nebula account. Each Jellyfin user links their own account and gets their own channel with:

- **Library:** latest videos from the channels you follow, followed channels, Watch Later and watch history
- **Explore:** newest videos, Nebula Originals, Plus and First, categories, and all channels
- **Watch progress in both directions:** start in Jellyfin and continue on Nebula, or the other way round
- **Subtitles**, and a quality limit set by the administrator

This is an unofficial plugin, not affiliated with Nebula. It needs an active Nebula subscription and relies on Nebula's undocumented web API, which can change at any time.

## Install

Needs Jellyfin 12.0 or newer.

1. In Jellyfin, open Dashboard → Plugins → Manage Repositories and add a repository with this address:

   ```
   https://github.com/somoso/jellyfin-nebulatv-plugin/releases/latest/download/manifest.json
   ```

2. Find Nebula among the available plugins and install it.
3. Restart Jellyfin.

Jellyfin installs new versions by itself from then on, unless you turn off its plugin update task.

To install a build of your own instead, run `./package.sh` (needs the .NET 10 SDK and Python 3), copy the folder `artifacts/Nebula_VERSION` into the `plugins` folder of Jellyfin's data folder, and restart.

## Link an account

Every user opens `http://YOUR-JELLYFIN/Nebula/Link`, signs in to Jellyfin if asked, and pastes their Nebula key. The page explains where to find it: it is the cookie `nebula_auth.apiToken` in a browser that is signed in at nebula.tv. The channel then appears on their home screen. Administrators find the address and the settings under Dashboard → Plugins → Nebula.

- Use HTTPS, unless you open the page on the server itself. Without it, others on the network could read the key while it is sent, and the page warns about that.
- Jellyfin can't sign in with your email and password, because Nebula asks for a captcha.
- After ten attempts within ten minutes, the page asks you to wait.
- If the channel stops loading, the key may have expired. Sign in at nebula.tv again and link the new one.
- Users who may only access selected channels need the new channel enabled in their user settings.
- Three people can link an account between two server restarts. Beyond that, the page asks for a restart.

The key is kept in `plugins/configurations/Jellyfin.Plugin.Nebula.accounts.json`, unencrypted but readable only by the account Jellyfin runs as. Treat that file, and backups of it, like a password. Unlinking deletes the key.

## Good to know

- **Privacy between users:** others don't see your channel, in search either, and only you can play its videos. The ids and details of your items, such as titles and folders, are not guaranteed to stay private, though, as long as "Enable access to all channels" is on for other users: Jellyfin doesn't always check who is asking for them. Turning that off for the other users is what separates them from your channel.
- **Players** need to send a login, as Jellyfin's own apps do. Server API keys work too, but addresses without a login don't, not for subtitles either.
- **Updating from 1.0.1:** Jellyfin creates the items in the channel anew. Watch progress is imported from Nebula again as you open the folders, unless importing is turned off in the settings. Favorites, and progress that Nebula doesn't have, are lost. "Continue watching" stays empty until you open the folders.
- **Channel names:** the channel is named after your Jellyfin user name when you first link. If another linked user has that name already, a number is added.
- **Large folders** stop at 200 entries by default. Raise the limit in the settings.
- **New videos** show up within 30 minutes by default, and progress from Nebula within 15 (the scheduled task "Import Nebula watch progress").
- **Watched or not:** a video counts as watched from 90% on, and a position in the first 5% isn't kept. Both can be changed under Dashboard → Playback → Resume. The minimum length set there doesn't apply to Nebula videos.
- **Playback** always goes through your server, which repackages the stream without re-encoding it when the player supports the format.
- Podcasts and classes are not included.

## Development

```bash
dotnet test
```

After changing a package, run `dotnet restore` and commit the changed `packages.lock.json` files. The release workflow only accepts what they list.

The end-to-end tests run a real Jellyfin server against a stand-in for Nebula. They need `ffmpeg`, `python3` and a Jellyfin server:

```bash
tests/e2e/run.sh jellyfin
```

| Folder | Purpose |
| --- | --- |
| `Accounts` | Linked accounts, and the channel each one gets |
| `Api` | Nebula API client |
| `Channels` | Library and explore folders |
| `Playback` | Playlists and subtitles for FFmpeg |
| `Sync` | Watch progress in both directions |
| `Web` | Account page, settings page and HTTP endpoints |

### Publish a release

1. Raise `<Version>` in `Directory.Build.props` and merge it into `main`.
2. On GitHub, open Actions → Publish → Run workflow on `main`. Pushing a tag such as `v1.0.3.0` does the same, if its commit is on `main`.

The workflow runs the unit tests, creates the GitHub release and adds the version to the manifest that Jellyfin reads. If you create the release on GitHub yourself, its tag has to be `v` and the version, and the workflow adds the files. Until it has finished, the manifest address doesn't work. Each version can only be published once.
