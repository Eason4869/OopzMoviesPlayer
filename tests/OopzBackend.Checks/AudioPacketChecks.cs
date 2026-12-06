using System.Text.Json;

static class AudioPacketChecks
{
    public static void Run()
    {
        const string token = "test-window-token";
        foreach (var raw in new[] { "null", "1", "[]", "{}", "{", "{\"type\":3}",
            "{\"type\":\"projection-audio\",\"token\":5}", new string('x', 12001) })
            if (NativeAudioPacket.TryParse(raw, token, out _, out _)) throw new Exception("Malformed/unrelated audio message accepted");
        string Message(string supplied, string samples, bool input) => JsonSerializer.Serialize(new { type = "projection-audio", token = supplied, pcm = samples, hasInput = input });
        var pcm = Convert.ToBase64String(new byte[8192]);
        if (NativeAudioPacket.TryParse(Message("other-window", pcm, true), token, out _, out _)) throw new Exception("Cross-window audio token accepted");
        if (NativeAudioPacket.TryParse(Message(token, "not-base64", true), token, out _, out _)) throw new Exception("Invalid PCM encoding accepted");
        if (NativeAudioPacket.TryParse(Message(token, "AAAA", true), token, out _, out _)) throw new Exception("Invalid PCM block accepted");
        if (!NativeAudioPacket.TryParse(Message(token, pcm, false), token, out var bytes, out var input) || bytes.Length != 8192 || input)
            throw new Exception("Transport silence must retain no-input status");
        if (!NativeAudioPacket.TryParse(Message(token, pcm, true), token, out _, out input) || !input) throw new Exception("Input provenance lost");
        Console.WriteLine("PASS audio message bounds, malformed messages, token isolation, PCM size and input provenance");
    }
}
