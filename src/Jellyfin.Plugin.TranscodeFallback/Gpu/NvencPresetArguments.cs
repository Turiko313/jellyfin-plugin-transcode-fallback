namespace Jellyfin.Plugin.TranscodeFallback.Gpu;

public static class NvencPresetArguments
{
    private sealed record Argument(string Value, int Start, int Length);

    public static string? GetEncoder(string command) => OutputArguments(command)
        .Select((arg, i) => (arg, i)).Where(x => IsVideoCodec(x.arg.Value))
        .Select(x => OutputArguments(command).ElementAtOrDefault(x.i + 1)?.Value)
        .FirstOrDefault(value => value is "hevc_nvenc" or "h264_nvenc" or "av1_nvenc");

    public static bool IsMpegTsHls(string command)
    {
        var args = OutputArguments(command);
        return args.Zip(args.Skip(1)).Any(pair => pair.First.Value == "-hls_segment_type" && pair.Second.Value == "mpegts")
            && args.Zip(args.Skip(1)).Any(pair => pair.First.Value == "-f" && pair.Second.Value == "hls");
    }

    public static string WithPreset(string command, int level)
    {
        if (level is < 1 or > 5) throw new ArgumentOutOfRangeException(nameof(level));
        var args = OutputArguments(command);
        if (GetEncoder(command) is null) return command;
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
