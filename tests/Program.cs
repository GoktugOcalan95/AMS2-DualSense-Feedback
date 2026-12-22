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
    view.Write(6880, 6);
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
    Assert(t.LapsCompleted == 7 && t.Rpm == 7100f && t.GearCount == 6 && t.AntiLockActive && t.TractionControlSetting == 4, "car values");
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
    FeedbackFrame strong = Engine().Compute(At(1), settings, DrivingState.Driving, null, 40, 20, 0);
    Assert(strong is { LeftActuator: 20, RightActuator: 10 }, $"strong rumble changed: {strong}");
    // 20/255 x 50% = 3.9%: only below the threshold after the multiplier.
    FeedbackFrame faint = Engine().Compute(At(1), settings, DrivingState.Driving, null, 20, 20, 0);
    Assert(faint is { LeftActuator: 0, RightActuator: 0 }, $"faint rumble played: {faint}");

    FeedbackEngine pulsing = Engine();
    pulsing.Compute(At(1), settings, DrivingState.Driving, null, 200, 200, 0);
    Assert(pulsing.Compute(At(1.02), settings, DrivingState.Driving, null, 20, 20, 0).LeftActuator == 10,
        "chopped a texture right after its peak");
    Assert(pulsing.Compute(At(2), settings, DrivingState.Driving, null, 20, 20, 0).LeftActuator == 0, "never went quiet");
});

Check("Everything is off unless the car is being driven", () =>
{
    foreach (DrivingState state in new[] { DrivingState.None, DrivingState.Inactive })
        Assert(Engine().Compute(At(1), new AppSettings(), state, null, 255, 255, 0) == FeedbackFrame.Off, $"output while {state}");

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
    FeedbackFrame brake = engine.Compute(At(1.1), settings, DrivingState.Inactive, null, 0, 0, 0);
    // 0x21 with all ten zones active; levels 3,4,4,5,6,6,7,7,8,8 packed as (level - 1) in 3 bits.
    var standard = new TriggerEffect(0x21, 0xFF, 0x03, 0xDA, 0xD8, 0xDA, 0x3F);
    Assert(brake == new FeedbackFrame(0, 0, standard, TriggerEffect.Off, default), $"brake test: {brake}");

    preview.Start(PreviewEffect.GameVibration, At(2));
    Assert(engine.Compute(At(2.1), settings, DrivingState.None, null, 0, 0, 0).LeftActuator == 128, "no vibration test");
    Assert(engine.Compute(At(4), settings, DrivingState.None, null, 0, 0, 0) == FeedbackFrame.Off, "test never ended");

    preview.Start(PreviewEffect.GameVibration, At(5));
    Assert(engine.Compute(At(5.1), settings, DrivingState.Driving, null, 0, 0, 0).LeftActuator == 0, "test played while driving");
    Assert(engine.Compute(At(5.2), settings, DrivingState.Inactive, null, 0, 0, 0) == FeedbackFrame.Off, "test resumed");
});

Check("Slip feedback reads AMS 2's telemetry, and each type and strength has its own feel", () =>
{
    // Packed bytes worked out by hand: zones 2-9 active, (amplitude - 1) in 3 bits per zone.
    (SlipType, SlipStrength, TriggerEffect Effect, double Tick)[] feels =
    [
        (SlipType.Pulse, SlipStrength.Low, new(0x26, 0xFC, 0x03, 0x80, 0x24, 0x49, 0x12, P8: 40), 0.23),
        (SlipType.Pulse, SlipStrength.Medium, new(0x26, 0xFC, 0x03, 0xC0, 0xB6, 0x6D, 0x1B, P8: 40), 0.32),
        (SlipType.Pulse, SlipStrength.High, new(0x26, 0xFC, 0x03, 0x40, 0xDB, 0xB6, 0x2D, P8: 40), 0.40),
        (SlipType.Wall, SlipStrength.Low, new(0x06, 130, 3), 0),
        (SlipType.Wall, SlipStrength.Medium, new(0x06, 90, 3), 0),
        (SlipType.Wall, SlipStrength.High, new(0x06, 50, 3), 0)
    ];
    foreach ((SlipType type, SlipStrength strength, TriggerEffect effect, double tick) in feels)
    {
        // The highest threshold must not mute the tick.
        var settings = new AppSettings { SlipType = type, SlipStrength = strength, QuietThresholdPercent = 15 };
        var car = new SlipDrive(settings);
        FeedbackFrame grip = car.Run(0.2, slip: 0.02f);
        Assert(grip.RightTrigger == PedalResistance.Throttle(PedalPreset.Standard), $"{type}: warned with grip");
        FeedbackFrame onset = car.RunUntilWarning(slip: 0.2f);
        Assert(onset.RightTrigger == effect, $"{type}/{strength}: {onset.RightTrigger}");
        Assert(Math.Abs(onset.RightActuator / 255d - tick) < 0.01, $"{type}/{strength}: tick {onset.RightActuator}");
        FeedbackFrame later = car.Run(0.2, slip: 0.2f);
        Assert(later.RightTrigger == effect && later is { LeftActuator: 0, RightActuator: 0 }, $"{type}: {later} after 0.2 s");
    }

    var off = new SlipDrive(new AppSettings());
    Assert(off.Run(0.3, slip: 0.2f).RightTrigger == PedalResistance.Throttle(PedalPreset.Standard), "warned while Off");
    Assert(off.Engine.Slip is { Active: true, Drivetrain: Drivetrain.Rear }, "stopped detecting while Off");
});

Check("What slip feedback learned survives a blank name, but not other tyres or a new session", () =>
{
    Assert(Remembers(Names("")), "a blank car name reset it");
    Assert(!Remembers(Names("Test car") with { TyreCompound = new("Wet", "Wet", "Wet", "Wet") }), "kept across a tyre change");
    Assert(!Remembers(Names("Other car")), "kept across a car change");
    Assert(!Remembers(Names("Test car"), sessionState: 3), "kept across a session change");

    static bool Remembers(SessionInfo session, uint sessionState = 1)
    {
        var car = new SlipDrive(new AppSettings());
        Assert(car.Engine.Slip is { Drivetrain: Drivetrain.Rear }, "never learned the car");
        car.Session = session;
        car.SessionState = sessionState;
        car.Run(0.02, slip: 0.02f);
        return car.Engine.Slip is { Drivetrain: Drivetrain.Rear };
    }
});

Check("The slip test plays from 60% R2 travel until a clear lift", () =>
{
    var settings = new AppSettings { SlipType = SlipType.Wall };
    var preview = new EffectPreview();
    var engine = new FeedbackEngine(preview);
    preview.Start(PreviewEffect.SlipFeedback, At(1));
    TriggerEffect resting = PedalResistance.Throttle(PedalPreset.Standard), wall = new(0x06, 90, 3);
    double time = 1;
    foreach ((double travel, TriggerEffect expected) in new[]
             { (0.55, resting), (0.62, wall), (0.50, wall), (0.40, resting), (0.55, resting), (0.62, wall) })
    {
        time += 0.1;
        TriggerEffect actual = engine.Compute(At(time), settings, DrivingState.Inactive, null, 0, 0, (byte)(travel * 255)).RightTrigger;
        Assert(actual == expected, $"{travel:0%}: {actual}");
    }
});

Check("The shift light learns each gear's best shift point, never past the limiter", () =>
{
    // Torque falls evenly to zero at 12600 rpm, and the next gear drops the RPM to 80%.
    // Both gears then pull equally at 12600 / (1 + 0.8) = 7000.
    var falling = new ShiftDrive(rpm => (12600 - rpm) / 20);
    Assert(Math.Abs(falling.LitAt(gear: 2) - 7680) <= 20, "not at 96% before learning");
    falling.Learn();
    // The RPM climbs by 1000 a second, so 0.3 s ahead is 300.
    Assert(Math.Abs(falling.LitAt(gear: 2) - 6700) <= 60, $"lit at {falling.LitAt(gear: 2)}, not 0.3 s before 7000");
    Assert(Math.Abs(falling.Engine.ShiftRpm!.Value - 7000) <= 60, $"learned {falling.Engine.ShiftRpm}");
    Assert(float.IsNaN(falling.LitAt(gear: 3)), "asked for a shift in top gear");

    var pulling = new ShiftDrive(_ => 300);
    pulling.Learn();
    Assert(Math.Abs(pulling.LitAt(gear: 2) - 7580) <= 20, "not 0.3 s before 98.5% with an engine that pulls to the top");
    pulling.Car = "Other car";
    Assert(Math.Abs(pulling.LitAt(gear: 2) - 7680) <= 20, "kept across a car change");
});

Check("The shift light doesn't flicker, and the lightbar shows shift before ABS before TC", () =>
{
    LightColor dark = default, blue = new(0, 90, 255), yellow = new(255, 220, 0), red = new(255, 0, 0);
    const uint tc = 1 << 6;
    var shift = new AppSettings();
    var aids = new AppSettings { ShiftLight = false, TcLight = true, AbsLight = true };
    AppSettings all = aids with { ShiftLight = true };

    FeedbackEngine engine = Engine();
    Light(engine, 1, shift, 6000);
    Assert(Light(engine, 1.2, shift, 7700) == blue && Light(engine, 1.3, shift, 7400) == blue, "flickered just below the shift point");
    // Upshifts as AMS 2 reports them: neutral, a wrong gear for one update, then the
    // new gear. Some cars go straight to the new gear.
    Assert(Light(engine, 1.4, shift, 7900, gear: 0) == dark, "still lit during the shift");
    Assert(Light(engine, 1.47, shift, 7800, gear: 2) == dark, "lit again by the wrong gear");
    Assert(Light(engine, 1.48, shift, 7700, gear: 4) == dark && Light(engine, 1.7, shift, 7700, gear: 4) == blue, "next gear");
    Assert(Light(engine, 1.8, shift, 7700, gear: 5) == dark, "still lit after a shift without neutral");
    Assert(Light(engine, 2, shift, 7700, gear: 5) == blue && Light(engine, 2.1, shift, 7700, gear: 5, throttle: 0) == dark, "lift");

    engine = Engine();
    Light(engine, 1, all, 6000);
    Assert(Light(engine, 1.2, all, 7000, flags: tc) == yellow, "TC");
    Assert(Light(engine, 1.25, all, 7000, flags: tc, abs: true) == red, "ABS over TC");
    Assert(Light(engine, 1.26, all, 7700, flags: tc, abs: true) == blue, "shift over both");
    Assert(Light(engine, 1.39, aids, 7700) == red && Light(engine, 1.45, aids, 7700) == dark, "hold");
    Assert(Light(engine, 2, aids with { AbsLight = false }, 7700, abs: true) == dark
        && Light(engine, 3, aids with { TcLight = false }, 7700, flags: tc) == dark, "showed a light that is switched off");

    var report = new byte[DualSenseReportBuilder.UsbReportLength];
    DualSenseReportBuilder.BuildUsb(FeedbackFrame.Off with { Light = new(1, 2, 3) }, report, initializeLights: false);
    Assert(report[43..48] is [0, 0, 1, 2, 3], "report bytes");

    static LightColor Light(FeedbackEngine engine, double time, AppSettings settings, float rpm, int gear = 3, float throttle = 1,
        uint flags = 0, bool abs = false)
        => engine.Compute(At(time), settings, DrivingState.Driving, new TelemetrySnapshot
        {
            ObservedTimestamp = At(time), Sequence = 2, Session = Names("Car"), GameState = Ams2GameState.Playing,
            Rpm = rpm, MaxRpm = 8000, Gear = gear, GearCount = 6, UnfilteredThrottle = throttle, CarFlags = flags, AntiLockActive = abs
        }, 0, 0, 0).Light;
});

SlipWallChecks.Run(Check);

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
            }, DrivingState.Driving, 10, 20, FeedbackFrame.Off, null, null, new AppSettings());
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
        var saved = new AppSettings { BrakeResistance = PedalPreset.Hardest, QuietThresholdPercent = 7.5, SlipType = SlipType.Wall };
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

// A rear-wheel-drive car in AMS 2's units and signs: driving forward is -Z, and
// wheels turn negative. It starts with its wheels and drivetrain learned.
sealed class SlipDrive
{
    private const float Speed = 40f;
    private readonly AppSettings _settings;
    private double _time = 1;

    public FeedbackEngine Engine { get; } = new(new EffectPreview());
    public SessionInfo Session { get; set; } = Names("Test car");
    public uint SessionState { get; set; } = 1;

    public SlipDrive(AppSettings settings)
    {
        _settings = settings;
        Run(2, slip: 0, throttle: 0.1f);
        Run(1, slip: 0.021f);
    }

    public FeedbackFrame Run(double seconds, float slip, float throttle = 0.8f)
    {
        FeedbackFrame frame = FeedbackFrame.Off;
        for (double end = _time + seconds; _time < end;) frame = Step(slip, throttle);
        return frame;
    }

    public FeedbackFrame RunUntilWarning(float slip)
    {
        for (int step = 0; step < 100; step++)
            if (Step(slip, 0.8f) is { RightTrigger.Mode: not 0x21 } frame) return frame;
        throw new InvalidOperationException("never warned");
    }

    private FeedbackFrame Step(float slip, float throttle)
    {
        _time += 0.004;
        long now = At(_time);
        return Engine.Compute(now, _settings, DrivingState.Driving, new TelemetrySnapshot
        {
            ObservedTimestamp = now, Sequence = 2, Session = Session, SessionState = SessionState,
            GameState = Ams2GameState.Playing, SpeedMetersPerSecond = Speed, Gear = 4, Throttle = throttle,
            LocalVelocity = new(0, 0, -Speed), LocalAcceleration = new(0, 0, -3),
            TyreRps = new(-Speed / 0.34f, -Speed / 0.34f, -Speed * (1 + slip) / 0.354f, -Speed * (1 + slip) / 0.354f)
        }, 0, 0, 0);
    }

    private static long At(double seconds) => (long)(Stopwatch.Frequency * (seconds + 1));
    private static SessionInfo Names(string car) => new(car, "GT3", "Monza", "GP", new("Slick", "Slick", "Slick", "Slick"));
}
// A three-speed car at full throttle whose RPM climbs by 1000 a second, with the
// given torque curve and a maximum of 8000.
sealed class ShiftDrive(Func<float, float> torque)
{
    private double _time = 1;

    public FeedbackEngine Engine { get; } = new(new EffectPreview());
    public string Car { get; set; } = "Test car";

    public void Learn()
    {
        for (int gear = 1; gear <= 3; gear++) LitAt(gear);
    }

    // Revs one gear from 4500 to 8000 rpm. Returns where the light came on, or NaN.
    public float LitAt(int gear)
    {
        float lit = float.NaN;
        for (float rpm = 4500; rpm < 8000; rpm += 4)
        {
            _time += 0.004;
            float wheel = -rpm / (100 * MathF.Pow(0.8f, gear));
            long now = (long)(Stopwatch.Frequency * _time);
            LightColor light = Engine.Compute(now, new AppSettings(), DrivingState.Driving, new TelemetrySnapshot
            {
                ObservedTimestamp = now, Sequence = 2, GameState = Ams2GameState.Playing,
                Session = new(Car, "GT3", "Monza", "GP", new("Slick", "Slick", "Slick", "Slick")),
                Rpm = rpm, MaxRpm = 8000, Gear = gear, GearCount = 3, Throttle = 1, UnfilteredThrottle = 1,
                EngineTorque = torque(rpm), SpeedMetersPerSecond = -wheel * 0.34f, LocalVelocity = new(0, 0, wheel * 0.34f),
                LocalAcceleration = new(0, 0, -3), TyreRps = new(wheel, wheel, wheel, wheel)
            }, 0, 0, 0).Light;
            if (light != default && float.IsNaN(lit)) lit = rpm;
        }
        return lit;
    }
}
