using Jellyfin.Plugin.Nebula.Playback;

namespace Jellyfin.Plugin.Nebula.Tests;

public class HlsMasterTests
{
    private const string Master = """
        #EXTM3U
        #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="hi",NAME="English, stereo",DEFAULT=YES,CHANNELS="6",URI="audio/hi.m3u8?sig=a,b"
        #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="lo",NAME="English",DEFAULT=YES,CHANNELS="2",URI="audio/lo.m3u8"
        #EXT-X-MEDIA:TYPE=SUBTITLES,GROUP-ID="sub",NAME="English",LANGUAGE="en",URI="/subs/en.m3u8"
        #EXT-X-STREAM-INF:BANDWIDTH=1000,RESOLUTION=640x360,CODECS="avc1.42c01e,mp4a.40.2",AUDIO="lo",SUBTITLES="sub"
        low.m3u8
        #EXT-X-STREAM-INF:BANDWIDTH=3000,RESOLUTION=1920x1080,CODECS="hvc1.1.6.L120,mp4a.40.2",AUDIO="hi",SUBTITLES="sub"
        hevc.m3u8
        #EXT-X-STREAM-INF:BANDWIDTH=2000,RESOLUTION=1920x1080,FRAME-RATE=23.976,CODECS="avc1.640028,ec-3",AUDIO="hi",SUBTITLES="sub"
        https://other.example/avc.m3u8?t=1
        #EXT-X-STREAM-INF:BANDWIDTH=9000,RESOLUTION=3840x2160,CODECS="hvc1.1.6.L150,mp4a.40.2",AUDIO="hi",SUBTITLES="sub"
        uhd.m3u8
        """;

    private static readonly Uri _address = new("https://cdn.example/v/master.m3u8?token=x");

    [Theory]
    [InlineData(2160, "https://cdn.example/v/uhd.m3u8")]
    [InlineData(1080, "https://other.example/avc.m3u8?t=1")]
    [InlineData(720, "https://cdn.example/v/low.m3u8")]
    [InlineData(144, "https://cdn.example/v/low.m3u8")]
    public void SelectsBestQualityWithinLimit(int maxHeight, string expected)
        => Assert.Equal(expected, HlsMaster.Parse(Master, _address, maxHeight).Selected!.Address.AbsoluteUri);

    [Fact]
    public void KeepsOnlySelectedQualityAndItsAudio()
    {
        var result = HlsMaster.Parse(Master, _address, 1080);

        Assert.Equal(
            """
            #EXTM3U
            #EXT-X-VERSION:6
            #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="hi",NAME="English, stereo",DEFAULT=YES,CHANNELS="6",URI="https://cdn.example/v/audio/hi.m3u8?sig=a,b"
            #EXT-X-STREAM-INF:BANDWIDTH=2000,RESOLUTION=1920x1080,FRAME-RATE=23.976,CODECS="avc1.640028,ec-3",AUDIO="hi"
            https://other.example/avc.m3u8?t=1

            """.ReplaceLineEndings("\n"),
            result.Playlist);
        Assert.Equal(("h264", "eac3", 6), (result.Selected!.VideoCodec, result.Selected.AudioCodec, result.AudioChannels));
        Assert.Equal("https://cdn.example/subs/en.m3u8", Assert.Single(result.Subtitles).Address.AbsoluteUri);
    }

    [Fact]
    public void MakesMediaPlaylistAbsolute()
    {
        var result = HlsMaster.Parse("#EXTM3U\r\n#EXT-X-MAP:URI=\"init.mp4\"\r\n#EXTINF:6,\r\n1.m4s\r\n", _address, 1080);

        Assert.Null(result.Selected);
        Assert.Equal("#EXTM3U\n#EXT-X-MAP:URI=\"https://cdn.example/v/init.mp4\"\n#EXTINF:6,\nhttps://cdn.example/v/1.m4s\n", result.Playlist);
    }

    [Fact]
    public void RejectsOtherContent()
        => Assert.Throws<FormatException>(() => HlsMaster.Parse("<html></html>", _address, 1080));

    [Fact]
    public void JoinsSubtitleSegments()
    {
        const string Spanning = "00:09.000 --> 00:11.000\nBoth";
        var result = StreamService.JoinSubtitles(
        [
            $"\uFEFFWEBVTT\r\nX-TIMESTAMP-MAP=MPEGTS:900000,LOCAL:00:00:00.000\r\n\r\n00:01.000 --> 00:02.000\r\nOne\r\nline two\r\n\r\n{Spanning}\r\n",
            $"WEBVTT\n\n{Spanning}\n\n1\n00:12.000 --> 00:13.000\nThree\n"
        ]);

        Assert.Equal($"WEBVTT\n\n00:01.000 --> 00:02.000\nOne\nline two\n\n{Spanning}\n\n1\n00:12.000 --> 00:13.000\nThree\n\n", result);
    }
}
