using System.Runtime.InteropServices;
using System.Text.Json;

// PCM output belongs to the player host process, allowing window-only audio capture.
sealed class NativeAudioOutput : IDisposable
{
    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    struct Format { public ushort Tag, Channels; public uint Rate, Bytes; public ushort Align, Bits, Extra; }
    [StructLayout(LayoutKind.Sequential)]
    struct Header
    {
        public IntPtr Data; public uint Length, Recorded; public UIntPtr User;
        public uint Flags, Loops; public IntPtr Next; public UIntPtr Reserved;
    }
    [DllImport("winmm.dll")] static extern uint waveOutOpen(out IntPtr device, uint id, ref Format format, IntPtr callback, IntPtr instance, uint flags);
    [DllImport("winmm.dll")] static extern uint waveOutPrepareHeader(IntPtr device, IntPtr header, uint size);
    [DllImport("winmm.dll")] static extern uint waveOutWrite(IntPtr device, IntPtr header, uint size);
    [DllImport("winmm.dll")] static extern uint waveOutUnprepareHeader(IntPtr device, IntPtr header, uint size);
    [DllImport("winmm.dll")] static extern uint waveOutReset(IntPtr device);
    [DllImport("winmm.dll")] static extern uint waveOutClose(IntPtr device);
    static readonly uint HeaderSize = (uint)Marshal.SizeOf<Header>();
    readonly Queue<(IntPtr Header, IntPtr Data)> queued = new();
    IntPtr device;
    public long Packets { get; private set; }
    public long InputPackets { get; private set; }
    public long SignalPackets { get; private set; }
    public DateTime LastPacketUtc { get; private set; }

    public NativeAudioOutput()
    {
        var format = new Format { Tag = 1, Channels = 2, Rate = 48000, Bytes = 192000, Align = 4, Bits = 16 };
        Check(waveOutOpen(out device, uint.MaxValue, ref format, IntPtr.Zero, IntPtr.Zero, 0));
    }

    public void Write(byte[] pcm, bool hasInput, bool suppressOutput = false)
    {
        if (device == IntPtr.Zero) return;
        if (pcm.Length != 8192) throw new ArgumentException("Unexpected PCM block size.", nameof(pcm));
        if (suppressOutput)
        {
            RecordPacket(pcm, hasInput);
            return;
        }
        while (queued.TryPeek(out var first) && (Marshal.PtrToStructure<Header>(first.Header).Flags & 1) != 0)
        {
            Release(first); queued.Dequeue();
        }
        // Keep latency bounded when the UI is delayed. Never accumulate unbounded audio.
        if (queued.Count >= 6) return;
        var data = Marshal.AllocHGlobal(pcm.Length);
        var header = Marshal.AllocHGlobal((int)HeaderSize);
        var prepared = false;
        try
        {
            Marshal.Copy(pcm, 0, data, pcm.Length);
            Marshal.StructureToPtr(new Header { Data = data, Length = (uint)pcm.Length }, header, false);
            Check(waveOutPrepareHeader(device, header, HeaderSize)); prepared = true;
            Check(waveOutWrite(device, header, HeaderSize));
            queued.Enqueue((header, data));
            RecordPacket(pcm, hasInput);
        }
        catch
        {
            if (prepared) waveOutUnprepareHeader(device, header, HeaderSize);
            Marshal.FreeHGlobal(header); Marshal.FreeHGlobal(data); throw;
        }
    }

    void RecordPacket(byte[] pcm, bool hasInput)
    {
        Packets++;
        LastPacketUtc = DateTime.UtcNow;
        if (!hasInput) return;
        InputPackets++;
        for (var i = 0; i < pcm.Length; i += 2)
            if (BitConverter.ToInt16(pcm, i) != 0) { SignalPackets++; break; }
    }

    void Release((IntPtr Header, IntPtr Data) block)
    {
        Check(waveOutUnprepareHeader(device, block.Header, HeaderSize));
        Marshal.FreeHGlobal(block.Header); Marshal.FreeHGlobal(block.Data);
    }
    static void Check(uint result) { if (result != 0) throw new InvalidOperationException($"播放器音频输出失败（{result}）。"); }
    public void Reset()
    {
        if (device == IntPtr.Zero) return;
        Check(waveOutReset(device));
        while (queued.TryPeek(out var block)) { Release(block); queued.Dequeue(); }
    }
    public void Dispose()
    {
        if (device == IntPtr.Zero) return;
        Reset();
        Check(waveOutClose(device)); device = IntPtr.Zero;
    }
}

static class NativeAudioPacket
{
    public static bool TryParse(string raw, string expectedToken, out byte[] pcm, out bool hasInput)
    {
        pcm = []; hasInput = false;
        if (raw.Length > 12000) return false;
        try
        {
            using var message = JsonDocument.Parse(raw);
            var root = message.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("type", out var kind) || kind.ValueKind != JsonValueKind.String || kind.GetString() != "projection-audio" ||
                !root.TryGetProperty("token", out var token) || token.ValueKind != JsonValueKind.String || token.GetString() != expectedToken ||
                !root.TryGetProperty("pcm", out var samples) || samples.ValueKind != JsonValueKind.String ||
                !root.TryGetProperty("hasInput", out var input) || input.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return false;
            var decoded = Convert.FromBase64String(samples.GetString()!);
            if (decoded.Length != 8192) return false;
            pcm = decoded; hasInput = input.GetBoolean(); return true;
        }
        catch (Exception error) when (error is JsonException or FormatException) { return false; }
    }
}
