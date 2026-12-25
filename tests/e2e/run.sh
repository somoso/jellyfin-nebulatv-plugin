#!/bin/sh
# Runs the end-to-end tests against a fresh Jellyfin server and a stand-in for Nebula.
# Usage: run.sh JELLYFIN_COMMAND...   e.g. run.sh jellyfin   or   run.sh dotnet /path/to/jellyfin.dll
# Needs ffmpeg and python3, and ports 8096 and 9911 to be free.
set -eu
here=$(cd "$(dirname "$0")" && pwd)
"$here/../../package.sh"
work=$(mktemp -d)
trap 'kill $jellyfin $mock 2>/dev/null; wait; rm -rf "$work"' EXIT
jellyfin='' mock=''
sh "$here/make_media.sh" "$work/media"
mkdir -p "$work/data/plugins"
cp -r "$here"/../../artifacts/Nebula_* "$work/data/plugins/"
python3 "$here/mock_nebula.py" 9911 "$work/media" & mock=$!
export NEBULA_AUTHORIZATION_URL=http://127.0.0.1:9911/authorization/
export NEBULA_CONTENT_URL=http://127.0.0.1:9911/
export PYTHONDONTWRITEBYTECODE=1

start_jellyfin() {
  "$@" --nowebclient --datadir "$work/data" --configdir "$work/config" --cachedir "$work/cache" --logdir "$work/log" \
    --ffmpeg "$(command -v ffmpeg)" > "$work/jellyfin.log" 2>&1 & jellyfin=$!
  # The page Jellyfin shows while it starts answers requests too, so those don't tell when it is ready.
  until grep -q "Startup complete" "$work/jellyfin.log"; do kill -0 $jellyfin; sleep 1; done
}

run_test() {
  test=$1; shift
  python3 "$here/$test" http://127.0.0.1:8096 http://127.0.0.1:9911 "$@" || { grep 'ERR\]' "$work/jellyfin.log"; exit 1; }
}

start_jellyfin "$@"
run_test test_plugin.py

# Accounts saved by version 1.0.1 have no secret to make item ids with.
run_test test_upgrade.py "$work" alison before
kill $jellyfin; wait $jellyfin || true
sed -i.bak 's/,"ItemSecret":"[0-9a-f]*"//g' "$work"/data/plugins/configurations/Jellyfin.Plugin.Nebula.accounts.json
start_jellyfin "$@"
run_test test_upgrade.py "$work" alison after
