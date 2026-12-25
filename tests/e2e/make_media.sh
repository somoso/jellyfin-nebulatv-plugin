#!/bin/sh
# Makes a one-minute HLS stream with two qualities, separate audio and subtitles in the given folder.
set -eu
out=$1; mkdir -p "$out"; cd "$out"
ff() { ffmpeg -loglevel error -y "$@"; }
hls="-f hls -hls_time 6 -hls_playlist_type vod"
for h in 360 720; do
  ff -f lavfi -i "testsrc2=size=$((h * 16 / 9))x$h:rate=25:duration=60" -c:v libx264 -preset ultrafast -g 50 -pix_fmt yuv420p $hls -hls_segment_filename "v$h-%d.ts" "v$h.m3u8"
done
ff -f lavfi -i "sine=440:duration=60" -ac 2 -c:a aac $hls -hls_segment_filename "a-%d.ts" a.m3u8
ff -f lavfi -i "testsrc2=size=640x360" -frames:v 1 thumb.jpg
printf 'WEBVTT\n\n00:00:01.000 --> 00:00:05.000\nHello from Nebula\n' > s0.vtt
printf 'WEBVTT\n\n00:00:31.000 --> 00:00:35.000\nSecond half\n' > s1.vtt
printf '#EXTM3U\n#EXT-X-TARGETDURATION:30\n#EXTINF:30,\ns0.vtt\n#EXTINF:30,\ns1.vtt\n#EXT-X-ENDLIST\n' > s.m3u8
cat > master.m3u8 <<'M'
#EXTM3U
#EXT-X-VERSION:4
#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="aud",NAME="English",LANGUAGE="en",DEFAULT=YES,AUTOSELECT=YES,CHANNELS="2",URI="a.m3u8"
#EXT-X-MEDIA:TYPE=SUBTITLES,GROUP-ID="sub",NAME="English",LANGUAGE="en",DEFAULT=NO,AUTOSELECT=YES,FORCED=NO,URI="s.m3u8"
#EXT-X-STREAM-INF:BANDWIDTH=800000,RESOLUTION=640x360,CODECS="avc1.42c01e,mp4a.40.2",FRAME-RATE=25.000,AUDIO="aud",SUBTITLES="sub"
v360.m3u8
#EXT-X-STREAM-INF:BANDWIDTH=2500000,RESOLUTION=1280x720,CODECS="avc1.42c01f,mp4a.40.2",FRAME-RATE=25.000,AUDIO="aud",SUBTITLES="sub"
v720.m3u8
M
