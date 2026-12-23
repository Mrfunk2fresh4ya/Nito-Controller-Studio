using System.Globalization;
using System.Text;
using System.Text.Json;

namespace SteelplayBridge.Capture;

public sealed record CaptureHeader(int Version, string Name, uint Slot, DateTimeOffset StartedUtc);
public sealed record CaptureSample(double ElapsedMs, NormalizedInputState State);
public sealed record CaptureMarker(double ElapsedMs, string Label);
public sealed record CaptureSession(CaptureHeader Header, IReadOnlyList<CaptureSample> Samples,
    IReadOnlyList<CaptureMarker> Markers, bool IsComplete, string StopReason, string Warning);
internal sealed record CaptureRecord(string Kind, double ElapsedMs = 0, CaptureHeader? Header = null,
    NormalizedInputState? State = null, string? Text = null);

public sealed class CaptureWriter : IDisposable
{
    public const int MaxSamples = 100_000;
    public const double MaxDurationMs = 30 * 60 * 1000;
    private readonly StreamWriter writer;
    private readonly uint slot;
    private double lastTime;
    private double lastFlush;
    private bool closed;
    public string PartialPath { get; }
    public int SampleCount { get; private set; }
    public int MarkerCount { get; private set; }

    public CaptureWriter(string root, string name, uint slot)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(slot, 3u);
        if (string.IsNullOrWhiteSpace(name) || name.Length > 100) throw new ArgumentException("Use a capture name of 1–100 characters.", nameof(name));
        this.slot = slot;
        Directory.CreateDirectory(root);
        PartialPath = Path.Combine(root, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.jsonl.partial");
        writer = new StreamWriter(new FileStream(PartialPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read), new UTF8Encoding(false));
        Write(new("header", Header: new(1, name.Trim(), slot, DateTimeOffset.UtcNow)));
        writer.Flush();
    }

    public void AddSample(double elapsedMs, NormalizedInputState state)
    {
        CheckTime(elapsedMs);
        CaptureStore.ValidateState(state, slot);
        if (SampleCount >= MaxSamples) throw new InvalidOperationException("Capture sample limit reached.");
        Write(new("sample", elapsedMs, State: state));
        SampleCount++;
    }

    public void AddMarker(double elapsedMs, string label)
    {
        CheckTime(elapsedMs);
        if (string.IsNullOrWhiteSpace(label) || label.Length > 200) throw new ArgumentException("Marker text must be 1–200 characters.", nameof(label));
        if (MarkerCount >= 1000) throw new InvalidOperationException("Capture marker limit reached.");
        Write(new("marker", elapsedMs, Text: label.Trim()));
        MarkerCount++;
        writer.Flush();
    }

    public string Complete(double elapsedMs, string reason)
    {
        CheckTime(elapsedMs);
        Write(new("end", elapsedMs, Text: reason));
        Dispose();
        var finalPath = PartialPath[..^8];
        File.Move(PartialPath, finalPath);
        return finalPath;
    }

    private void CheckTime(double time)
    {
        ObjectDisposedException.ThrowIf(closed, this);
        if (!double.IsFinite(time) || time < lastTime) throw new InvalidDataException("Capture time must be finite and monotonic.");
    }

    private void Write(CaptureRecord record)
    {
        writer.WriteLine(JsonSerializer.Serialize(record));
        lastTime = record.ElapsedMs;
        if (lastTime - lastFlush >= 250) { writer.Flush(); lastFlush = lastTime; }
    }

    public void Dispose()
    {
        if (closed) return;
        closed = true;
        writer.Dispose();
    }
}

public static class CaptureStore
{
    public static string DefaultRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NitoControllerStudio", "Public", "Captures");

    public static CaptureSession Load(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length > 64 * 1024 * 1024) throw new InvalidDataException("Capture exceeds the 64 MiB import limit.");
        using var reader = new StreamReader(file);
        CaptureHeader? header = null;
        var samples = new List<CaptureSample>();
        var markers = new List<CaptureMarker>();
        bool complete = false;
        double last = 0;
        string reason = "Interrupted capture", warning = "";
        while (reader.ReadLine() is { } line)
        {
            CaptureRecord record;
            try { record = JsonSerializer.Deserialize<CaptureRecord>(line) ?? throw new JsonException("Empty record."); }
            catch (JsonException) when (path.EndsWith(".partial", StringComparison.OrdinalIgnoreCase) && reader.EndOfStream && header is not null)
            { warning = "Recovered readable records; the final interrupted record was omitted."; break; }
            if (complete) throw new InvalidDataException("Capture contains data after its end record.");
            if (!double.IsFinite(record.ElapsedMs) || record.ElapsedMs < last) throw new InvalidDataException("Invalid capture time order.");
            last = record.ElapsedMs;
            if (header is null)
            {
                if (record.Kind != "header" || record.Header is not { Version: 1, Slot: <= 3 } h || string.IsNullOrWhiteSpace(h.Name) || h.Name.Length > 100)
                    throw new InvalidDataException("Unsupported capture header.");
                header = h;
                continue;
            }
            switch (record.Kind)
            {
                case "sample" when record.State is { } state:
                    ValidateState(state, header.Slot);
                    if (samples.Count >= CaptureWriter.MaxSamples) throw new InvalidDataException("Capture has too many samples.");
                    samples.Add(new(record.ElapsedMs, state));
                    break;
                case "marker" when record.Text is { Length: > 0 and <= 200 } text:
                    if (markers.Count >= 1000) throw new InvalidDataException("Capture has too many markers.");
                    markers.Add(new(record.ElapsedMs, text));
                    break;
                case "end": complete = true; reason = record.Text ?? "Stopped"; break;
                default: throw new InvalidDataException("Unknown or invalid capture record.");
            }
        }
        if (header is null) throw new InvalidDataException("Capture is empty.");
        if (!complete && warning.Length == 0) warning = "Unfinished capture. Readable samples were recovered.";
        return new(header, samples.AsReadOnly(), markers.AsReadOnly(), complete, reason, warning);
    }

    internal static void ValidateState(NormalizedInputState state, uint slot)
    {
        if (state.UserIndex != slot) throw new InvalidDataException("Capture sample belongs to a different slot.");
        float[] axes = [state.LeftX, state.LeftY, state.RightX, state.RightY];
        if (axes.Any(x => !float.IsFinite(x) || x < -1 || x > 1) || !float.IsFinite(state.LeftTrigger) || !float.IsFinite(state.RightTrigger)
            || state.LeftTrigger is < 0 or > 1 || state.RightTrigger is < 0 or > 1)
            throw new InvalidDataException("Capture contains invalid axis or trigger values.");
    }

    public static void ExportCsv(CaptureSession session, string path)
    {
        ArgumentNullException.ThrowIfNull(session);
        using var writer = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write), new UTF8Encoding(true));
        writer.WriteLine("elapsed_ms,slot,connected,packet,buttons,left_x,left_y,right_x,right_y,left_trigger,right_trigger");
        foreach (var sample in session.Samples)
        {
            var s = sample.State;
            writer.WriteLine(string.Join(',', new[] { sample.ElapsedMs.ToString("F3", CultureInfo.InvariantCulture), s.UserIndex.ToString(CultureInfo.InvariantCulture), s.IsConnected ? "1" : "0", s.PacketNumber.ToString(CultureInfo.InvariantCulture), ((ushort)s.Buttons).ToString(CultureInfo.InvariantCulture),
                s.LeftX.ToString("R", CultureInfo.InvariantCulture), s.LeftY.ToString("R", CultureInfo.InvariantCulture), s.RightX.ToString("R", CultureInfo.InvariantCulture), s.RightY.ToString("R", CultureInfo.InvariantCulture), s.LeftTrigger.ToString("R", CultureInfo.InvariantCulture), s.RightTrigger.ToString("R", CultureInfo.InvariantCulture) }));
        }
    }
}
