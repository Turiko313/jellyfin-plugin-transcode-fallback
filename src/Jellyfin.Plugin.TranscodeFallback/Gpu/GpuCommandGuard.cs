namespace Jellyfin.Plugin.TranscodeFallback.Gpu;

public static class GpuCommandGuard
{
    public static void Validate(string commandLine)
    {
        var tokens = Tokenize(commandLine);
        // FFmpeg codec options before an input select a decoder (e.g. hevc_cuvid).
        // Only output codec options can authorize a video encoder.
        var lastInput = tokens.LastIndexOf("-i");
        var found = false;
        for (var i = lastInput < 0 ? 0 : lastInput + 2; i < tokens.Count; i++)
        {
            var option = tokens[i];
            if (option is not ("-vcodec" or "-c" or "-codec")
                && !option.StartsWith("-codec:v", StringComparison.Ordinal)
                && !option.StartsWith("-c:v", StringComparison.Ordinal)) continue;
            found = true;
            if (++i >= tokens.Count || tokens[i] is not ("copy" or "hevc_nvenc" or "h264_nvenc" or "av1_nvenc"))
                throw new InvalidOperationException("Video encoding blocked: only NVIDIA NVENC is permitted.");
        }
        if (!found) throw new InvalidOperationException("Video encoding blocked: no explicit NVENC encoder or stream copy.");
    }

    private static List<string> Tokenize(string command)
    {
        var result = new List<string>();
        var current = new System.Text.StringBuilder();
        char quote = '\0';
        var inToken = false;
        for (var i = 0; i < command.Length; i++)
        {
            var c = command[i];
            if (quote != '\0')
            {
                if (c == quote) quote = '\0';
                else if (c == '\\' && i + 1 < command.Length && command[i + 1] == quote)
                    current.Append(command[++i]);
                else current.Append(c);
                continue;
            }
            if (c is '"' or '\'') { quote = c; inToken = true; }
            else if (char.IsWhiteSpace(c))
            {
                if (inToken) { result.Add(current.ToString()); current.Clear(); inToken = false; }
            }
            else { current.Append(c); inToken = true; }
        }
        if (quote != '\0') throw new InvalidOperationException("Malformed FFmpeg arguments.");
        if (inToken) result.Add(current.ToString());
        return result;
    }
}
