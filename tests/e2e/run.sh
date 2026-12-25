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
export NEBULA_LOGIN_URL=http://127.0.0.1:9911/auth/login/
export NEBULA_AUTHORIZATION_URL=http://127.0.0.1:9911/authorization/
export NEBULA_CONTENT_URL=http://127.0.0.1:9911/
"$@" --nowebclient --datadir "$work/data" --configdir "$work/config" --cachedir "$work/cache" --logdir "$work/log" \
  --ffmpeg "$(command -v ffmpeg)" > "$work/jellyfin.log" 2>&1 & jellyfin=$!
until curl -sf http://127.0.0.1:8096/System/Info/Public > /dev/null; do kill -0 $jellyfin; sleep 1; done
python3 "$here/test_plugin.py" http://127.0.0.1:8096 http://127.0.0.1:9911 || { grep 'ERR\]' "$work/jellyfin.log"; exit 1; }
