using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.Nebula.Playback;

/// <summary>An HLS master playlist narrowed down to one quality.</summary>
/// <remarks>
/// FFmpeg opens every quality listed in a playlist before it starts, so handing it a single one makes
/// playback start faster.
/// </remarks>
internal sealed partial class HlsMaster
{
    private HlsMaster(string playlist, Variant? selected, IReadOnlyList<Rendition> subtitles, int audioChannels)
    {
        Playlist = playlist;
        Selected = selected;
        Subtitles = subtitles;
        AudioChannels = audioChannels;
    }

    /// <summary>Gets the playlist with only the selected quality and absolute addresses.</summary>
    public string Playlist { get; }

    /// <summary>Gets the selected quality, or null if the source was not a master playlist.</summary>
    public Variant? Selected { get; }

    public IReadOnlyList<Rendition> Subtitles { get; }

    public int AudioChannels { get; }

    public static HlsMaster Parse(string text, Uri address, int maxHeight)
    {
        var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (lines.Count == 0 || !lines[0].StartsWith("#EXTM3U", StringComparison.Ordinal))
        {
            throw new FormatException("Not an HLS playlist.");
        }

        var variants = new List<Variant>();
        var media = new List<Dictionary<string, string>>();
        var pending = default(string);
        foreach (var line in lines)
        {
            if (line.StartsWith("#EXT-X-STREAM-INF:", StringComparison.Ordinal))
            {
                pending = line;
            }
            else if (line.StartsWith("#EXT-X-MEDIA:", StringComparison.Ordinal))
            {
                media.Add(Attributes(line));
            }
            else if (line[0] != '#' && pending is not null)
            {
                variants.Add(Variant.Create(Attributes(pending), new Uri(address, line)));
                pending = null;
            }
        }

        if (variants.Count == 0)
        {
            return new HlsMaster(MakeAbsolute(lines, address), null, [], 2);
        }

        var selected = Select(variants, maxHeight);
        var audio = media.Where(m => m.GetValueOrDefault("TYPE") == "AUDIO" && m.GetValueOrDefault("GROUP-ID") == selected.AudioGroup).ToList();
        var subtitles = media
            .Where(m => m.GetValueOrDefault("TYPE") == "SUBTITLES" && m.ContainsKey("URI") && m.GetValueOrDefault("GROUP-ID") == selected.SubtitleGroup)
            .Select(m => new Rendition(
                m.GetValueOrDefault("NAME") ?? "Subtitles",
                m.GetValueOrDefault("LANGUAGE"),
                m.GetValueOrDefault("FORCED") == "YES",
                new Uri(address, m["URI"])))
            .ToList();

        var output = new StringBuilder("#EXTM3U\n#EXT-X-VERSION:6\n");
        foreach (var rendition in audio)
        {
            if (rendition.TryGetValue("URI", out var uri))
            {
                rendition["URI"] = new Uri(address, uri).AbsoluteUri;
            }

            output.Append("#EXT-X-MEDIA:").Append(Format(rendition)).Append('\n');
        }

        output.Append("#EXT-X-STREAM-INF:")
            .Append(Format(selected.Attributes.Where(a => a.Key is not ("SUBTITLES" or "CLOSED-CAPTIONS" or "VIDEO"))))
            .Append('\n').Append(selected.Address.AbsoluteUri).Append('\n');

        var channels = audio.Select(a => a.GetValueOrDefault("CHANNELS")?.Split('/')[0])
            .Select(c => int.TryParse(c, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 2)
            .FirstOrDefault(2);
        return new HlsMaster(output.ToString(), selected, subtitles, channels);
    }

    /// <summary>Gets the addresses of the segments in a media playlist.</summary>
    public static IEnumerable<Uri> GetSegments(string text, Uri address)
        => text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && l[0] != '#').Select(l => new Uri(address, l));

    private static Variant Select(List<Variant> variants, int maxHeight)
    {
        var candidates = variants.Where(v => v.Height > 0).ToList();
        if (candidates.Count == 0)
        {
            return variants.MaxBy(v => v.Bandwidth)!;
        }

        var fitting = candidates.Where(v => v.Height <= maxHeight).ToList();
        if (fitting.Count == 0)
        {
            var lowest = candidates.Min(v => v.Height);
            fitting = candidates.Where(v => v.Height == lowest).ToList();
        }

        // At the same size, H.264 plays on the most devices without being converted.
        return fitting.OrderByDescending(v => v.Height)
            .ThenByDescending(v => v.VideoCodec == "h264")
            .ThenByDescending(v => v.Bandwidth)
            .First();
    }

    private static string MakeAbsolute(IEnumerable<string> lines, Uri address)
    {
        var output = new StringBuilder();
        foreach (var line in lines)
        {
            output.Append(line[0] == '#'
                ? UriAttributeRegex().Replace(line, m => $"URI=\"{new Uri(address, m.Groups[1].Value).AbsoluteUri}\"")
                : new Uri(address, line).AbsoluteUri).Append('\n');
        }

        return output.ToString();
    }

    private static Dictionary<string, string> Attributes(string line)
    {
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match match in AttributeRegex().Matches(line[(line.IndexOf(':', StringComparison.Ordinal) + 1)..]))
        {
            attributes[match.Groups[1].Value] = match.Groups[2].Value.Trim('"');
        }

        return attributes;
    }

    private static string Format(IEnumerable<KeyValuePair<string, string>> attributes)
        => string.Join(',', attributes.Select(a => IsQuoted(a.Key) ? $"{a.Key}=\"{a.Value}\"" : $"{a.Key}={a.Value}"));

    private static bool IsQuoted(string attribute) => attribute is not (
        "TYPE" or "DEFAULT" or "AUTOSELECT" or "FORCED" or "BANDWIDTH" or "AVERAGE-BANDWIDTH"
        or "RESOLUTION" or "FRAME-RATE" or "HDCP-LEVEL" or "VIDEO-RANGE" or "SCORE" or "PROGRAM-ID");

    [GeneratedRegex("([A-Z0-9-]+)=(\"[^\"]*\"|[^,]*)")]
    private static partial Regex AttributeRegex();

    [GeneratedRegex("URI=\"([^\"]*)\"")]
    private static partial Regex UriAttributeRegex();

    /// <summary>A subtitle track.</summary>
    internal sealed record Rendition(string Name, string? Language, bool Forced, Uri Address);

    /// <summary>One quality of the video.</summary>
    internal sealed record Variant(Uri Address, int Width, int Height, int Bandwidth, float? FrameRate, string VideoCodec, string AudioCodec, IReadOnlyDictionary<string, string> Attributes)
    {
        public string? AudioGroup => Attributes.GetValueOrDefault("AUDIO");

        public string? SubtitleGroup => Attributes.GetValueOrDefault("SUBTITLES");

        public static Variant Create(IReadOnlyDictionary<string, string> attributes, Uri address)
        {
            var size = attributes.GetValueOrDefault("RESOLUTION")?.Split('x');
            var codecs = attributes.GetValueOrDefault("CODECS")?.Split(',').Select(c => c.Trim().Split('.')[0]).ToList() ?? [];
            return new Variant(
                address,
                size?.Length == 2 ? Int(size[0]) : 0,
                size?.Length == 2 ? Int(size[1]) : 0,
                Int(attributes.GetValueOrDefault("BANDWIDTH")),
                float.TryParse(attributes.GetValueOrDefault("FRAME-RATE"), NumberStyles.Float, CultureInfo.InvariantCulture, out var rate) ? rate : null,
                codecs.Select(VideoCodecName).FirstOrDefault(c => c is not null) ?? "h264",
                codecs.Select(AudioCodecName).FirstOrDefault(c => c is not null) ?? "aac",
                attributes);
        }

        private static int Int(string? value)
            => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;

        private static string? VideoCodecName(string codec) => codec switch
        {
            "avc1" or "avc3" => "h264",
            "hvc1" or "hev1" => "hevc",
            "av01" => "av1",
            "vp09" => "vp9",
            _ => null
        };

        private static string? AudioCodecName(string codec) => codec switch
        {
            "mp4a" => "aac",
            "ac-3" => "ac3",
            "ec-3" => "eac3",
            "Opus" or "opus" => "opus",
            _ => null
        };
    }
}
