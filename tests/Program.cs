using System.Diagnostics;
using System.IO.Compression;
using System.IO.MemoryMappedFiles;
using System.Text;
using AMS2DualSenseFeedback.Diagnostics;
using AMS2DualSenseFeedback.Haptics;
using AMS2DualSenseFeedback.Hardware.DualSense;
using AMS2DualSenseFeedback.Settings;
using AMS2DualSenseFeedback.Telemetry;

int checks = 0, failures = 0;

Check("The reader returns only complete new updates, from the header's offsets", () =>
{
    // Offsets below were computed from AMS 2's SharedMemory.h, not from the app's struct.
    string name = $"ams2-test-{Guid.NewGuid():N}";
    using var mapping = MemoryMappedFile.CreateNew(name, 20700);
    using var view = mapping.CreateViewAccessor();
    using var reader = new Ams2SharedMemoryReader(name);
    void Sequence(uint value) => view.Write(7320, value);

    view.Write(0, 14u);
    Sequence(100);
    Assert(reader.TryConnect() && reader.TryReadNext() is null, "a leftover mapping counted as live");

    view.Write(8, 2u);
    view.Write(20, 3);
    view.Write(28 + 3 * 100 + 88, 7u);
    view.WriteArray(6444, Encoding.UTF8.GetBytes("McLaren 720S GT3"), 0, 16);
    view.Write(6808, 5u);
    view.Write(6852, 7100f);
    view.Write(6888, (byte)1);
    view.Write(6920 + 8, -61.5f);
    view.Write(7040 + 12, 28.25f);
    view.Write(7300, 0.5f);
    view.Write(7340, 0.031f);
    view.Write(7356 + 12, -0.25f);
    view.WriteArray(19388 + 3 * 40, Encoding.UTF8.GetBytes("Slick"), 0, 5);
    view.Write(20664, 4);
    Sequence(101);
    Assert(reader.TryReadNext() is null, "read while the game was writing");
    Sequence(102);
    TelemetrySnapshot t = reader.TryReadNext() ?? throw new InvalidOperationException("missed an update");
    Assert(t.GameState == Ams2GameState.Playing && t.PitMode == Ams2PitMode.DrivingOutOfGarage, "state");
    Assert(t.LapsCompleted == 7 && t.Rpm == 7100f && t.AntiLockActive && t.TractionControlSetting == 4, "car values");
    Assert(t.LocalVelocity.Z == -61.5f && t.TyreRps.RearRight == 28.25f && t.RainDensity == 0.5f, "physics values");
    Assert(t.SuspensionTravel.FrontLeft == 0.031f && t.SuspensionVelocity.RearRight == -0.25f, "suspension");
    Assert(t.Session.CarName == "McLaren 720S GT3" && t.Session.TyreCompound.RearRight == "Slick", "names");
    Assert(reader.TryReadNext() is null, "returned the same update twice");

    view.Write(0, 13u);
    Sequence(104);
    Assert(reader.TryReadNext() is null && reader.UnsupportedVersion == 13, "accepted an older layout");
});

Check("Vibration scales linearly, and the quiet threshold only mutes faint rumble", () =>
{
    var settings = new AppSettings { GameVibrationPercent = 50, QuietThresholdPercent = 5 };
    // Large 40/255 x 50% = 7.8%, above 1.5 x 5%. Small stays in proportion.
    FeedbackFrame strong = Engine().Compute(At(1), settings, DrivingState.Driving, 40, 20);
    Assert(strong is { LeftActuator: 20, RightActuator: 10 }, $"strong rumble changed: {strong}");
    // 20/255 x 50% = 3.9%: only below the threshold after the multiplier.
    FeedbackFrame faint = Engine().Compute(At(1), settings, DrivingState.Driving, 20, 20);
    Assert(faint is { LeftActuator: 0, RightActuator: 0 }, $"faint rumble played: {faint}");

    FeedbackEngine pulsing = Engine();
    pulsing.Compute(At(1), settings, DrivingState.Driving, 200, 200);
    Assert(pulsing.Compute(At(1.02), settings, DrivingState.Driving, 20, 20).LeftActuator == 10,
        "chopped a texture right after its peak");
    Assert(pulsing.Compute(At(2), settings, DrivingState.Driving, 20, 20).LeftActuator == 0, "never went quiet");
});

Check("Everything is off unless the car is being driven", () =>
{
    foreach (DrivingState state in new[] { DrivingState.None, DrivingState.Inactive })
        Assert(Engine().Compute(At(1), new AppSettings(), state, 255, 255) == FeedbackFrame.Off, $"output while {state}");

    static DrivingState State(Ams2GameState game, Ams2PitMode pit, float speed, double age)
        => DrivingStates.Classify(new TelemetrySnapshot
        {
            ObservedTimestamp = At(1), Sequence = 2, Session = Names("Car"),
            GameState = game, PitMode = pit, SpeedMetersPerSecond = speed
        }, At(1 + age));
    Assert(State(Ams2GameState.Playing, Ams2PitMode.None, 0, 0.05) == DrivingState.Driving, "stopped on track");
    Assert(State(Ams2GameState.Playing, Ams2PitMode.None, 50, 0.2) == DrivingState.None, "stale");
    Assert(State(Ams2GameState.Paused, Ams2PitMode.None, 50, 0) == DrivingState.Inactive, "paused");
    Assert(State(Ams2GameState.Replay, Ams2PitMode.None, 50, 0) == DrivingState.Inactive, "replay");
    Assert(State(Ams2GameState.Playing, Ams2PitMode.InGarage, 0, 0) == DrivingState.Inactive, "garage");
    Assert(State(Ams2GameState.Playing, Ams2PitMode.InPit, 0, 0) == DrivingState.PitBox, "pit box");
    Assert(State(Ams2GameState.Playing, Ams2PitMode.InPit, 15, 0) == DrivingState.Driving, "pit lane");
});

Check("A test plays one effect, times out, and yields to driving for good", () =>
{
    var settings = new AppSettings();
    var preview = new EffectPreview();
    var engine = new FeedbackEngine(preview);
    preview.Start(PreviewEffect.BrakeResistance, At(1));
    FeedbackFrame brake = engine.Compute(At(1.1), settings, DrivingState.Inactive, 0, 0);
    // 0x21 with all ten zones active; levels 3,4,4,5,6,6,7,7,8,8 packed as (level - 1) in 3 bits.
    var standard = new TriggerEffect(0x21, 0xFF, 0x03, 0xDA, 0xD8, 0xDA, 0x3F);
    Assert(brake == new FeedbackFrame(0, 0, standard, TriggerEffect.Off), $"brake test: {brake}");

    preview.Start(PreviewEffect.GameVibration, At(2));
    Assert(engine.Compute(At(2.1), settings, DrivingState.None, 0, 0).LeftActuator == 128, "no vibration test");
    Assert(engine.Compute(At(4), settings, DrivingState.None, 0, 0) == FeedbackFrame.Off, "test never ended");

    preview.Start(PreviewEffect.GameVibration, At(5));
    Assert(engine.Compute(At(5.1), settings, DrivingState.Driving, 0, 0).LeftActuator == 0, "test played while driving");
    Assert(engine.Compute(At(5.2), settings, DrivingState.Inactive, 0, 0) == FeedbackFrame.Off, "test resumed");
});

Check("A capture is a complete .csv.gz with matching columns", () =>
{
    string path = Path.Combine(Path.GetTempPath(), $"ams2-test-{Guid.NewGuid():N}.csv.gz");
    try
    {
        var capture = new TelemetryCapture(path);
        for (uint row = 0; row < 3; row++)
            capture.TryWrite(new TelemetrySnapshot
            {
                ObservedTimestamp = Stopwatch.GetTimestamp(), Sequence = row * 2, Rpm = 6500.5f,
                Session = Names("Car \"R\", Evo")
            }, DrivingState.Driving, 10, 20, FeedbackFrame.Off);
        capture.Finish();
        using var text = new StreamReader(new GZipStream(File.OpenRead(path), CompressionMode.Decompress));
        string[] lines = text.ReadToEnd().Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        string[] header = lines[0].Split(',');
        Assert(lines.Length == 4 && capture.Rows == 3, $"{lines.Length} lines");
        Assert(header.Distinct().Count() == header.Length, "duplicate column names");
        // The one comma inside a quoted name adds one part.
        string[] parts = lines[3].Split(',');
        Assert(parts.Length == header.Length + 1, $"{parts.Length} values for {header.Length} columns");
        Assert(parts[Array.IndexOf(header, "rpm")] == "6500.5", "rpm");
        Assert(lines[3].Contains("\"Car \"\"R\"\", Evo\""), "car name isn't quoted");
    }
    finally { File.Delete(path); }
});

Check("Broken or out-of-range settings files are handled", () =>
{
    string path = Path.Combine(Path.GetTempPath(), $"ams2-test-{Guid.NewGuid():N}.json");
    try
    {
        var saved = new AppSettings { BrakeResistance = PedalPreset.Hardest, QuietThresholdPercent = 7.5 };
        Assert(saved.TrySave(path) && AppSettings.Load(path) == saved, "didn't survive a restart");
        File.WriteAllText(path, """{ "BrakeResistance": 99, "GameVibrationPercent": 900 }""");
        Assert(AppSettings.Load(path) == new AppSettings { GameVibrationPercent = 200 }, "out-of-range values");
        File.WriteAllText(path, "{ \"BrakeRes");
        Assert(AppSettings.Load(path) == new AppSettings(), "broken file");
    }
    finally { File.Delete(path); }
});

Console.WriteLine($"{checks - failures}/{checks} passed");
return failures == 0 ? 0 : 1;

static long At(double seconds) => (long)(Stopwatch.Frequency * (seconds + 1));
static FeedbackEngine Engine() => new(new EffectPreview());
static SessionInfo Names(string car) => new(car, "GT3", "Monza", "GP", new("Slick", "Slick", "Slick", "Slick"));
static void Assert(bool ok, string detail)
{
    if (!ok) throw new InvalidOperationException(detail);
}
void Check(string name, Action body)
{
    checks++;
    try { body(); Console.WriteLine($"PASS {name}"); }
    catch (Exception exception) { failures++; Console.WriteLine($"FAIL {name}: {exception}"); }
}
