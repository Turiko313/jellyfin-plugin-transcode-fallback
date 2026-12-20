namespace Jellyfin.Plugin.TranscodeFallback.Gpu;

public static class NvencPresetArguments
{
    private sealed record Argument(string Value, int Start, int Length);

    public static string? GetEncoder(string command) => GetEncoder(OutputArguments(command));

    private static string? GetEncoder(List<Argument> args)
    {
        // Do not adapt ambiguous outputs, including NVENC overridden by stream copy.
        var index = args.FindIndex(a => IsVideoCodec(a.Value));
        if (index < 0 || index + 1 >= args.Count || args.FindLastIndex(a => IsVideoCodec(a.Value)) != index)
            return null;
        var value = args[index + 1].Value;
        return value is "hevc_nvenc" or "h264_nvenc" or "av1_nvenc" ? value : null;
    }

    public static bool IsMpegTsHls(string command)
    {
        var args = OutputArguments(command);
        bool SingleOption(string name, string expected)
        {
            var index = args.FindIndex(a => a.Value == name);
            return index >= 0 && index + 1 < args.Count && args[index + 1].Value == expected
                && args.FindLastIndex(a => a.Value == name) == index;
        }

        return SingleOption("-f", "hls") && SingleOption("-hls_segment_type", "mpegts");
    }

    public static string WithPreset(string command, int level)
    {
        if (level is < 1 or > 5) throw new ArgumentOutOfRangeException(nameof(level));
        var args = OutputArguments(command);
        if (GetEncoder(args) is null) return command;
        var values = args.Select((a, i) => (a, i))
            .Where(x => x.a.Value is "-preset" or "-preset:v" or "-preset:v:0")
            .Select(x => x.i + 1 < args.Count ? args[x.i + 1] : throw new InvalidOperationException("Missing NVENC preset."))
            .OrderByDescending(a => a.Start).ToArray();
        foreach (var value in values) command = command.Remove(value.Start, value.Length).Insert(value.Start, $"p{level}");
        if (values.Length == 0) command = command.Insert(args.First(a => IsVideoCodec(a.Value)).Start, $"-preset p{level} ");
        return command;
    }

    private static bool IsVideoCodec(string value) => value is "-vcodec" or "-c" or "-codec"
        || value.StartsWith("-c:v", StringComparison.Ordinal) || value.StartsWith("-codec:v", StringComparison.Ordinal);

    private static List<Argument> OutputArguments(string command)
    {
        var args = new List<Argument>();
        var i = 0;
        while (i < command.Length)
        {
            if (char.IsWhiteSpace(command[i])) { i++; continue; }
            var start = i;
            char quote = '\0';
            var value = new System.Text.StringBuilder();
            while (i < command.Length && (quote != '\0' || !char.IsWhiteSpace(command[i])))
            {
                var c = command[i++];
                if (quote != '\0')
                {
                    if (c == quote) quote = '\0';
                    else if (c == '\\' && i < command.Length && command[i] == quote) value.Append(command[i++]);
                    else value.Append(c);
                }
                else if (c is '"' or '\'') quote = c;
                else value.Append(c);
            }
            if (quote != '\0') throw new InvalidOperationException("Malformed FFmpeg arguments.");
            args.Add(new(value.ToString(), start, i - start));
        }
        var input = args.FindLastIndex(a => a.Value == "-i");
        return input < 0 ? args : args.Skip(input + 2).ToList();
    }
}
