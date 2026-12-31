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
    view.Write(6436, -0.75f);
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
    Assert(t.LocalVelocity.Z == -61.5f && t.TyreRps.RearRight == 28.25f && t.RainDensity == 0.5f && t.UnfilteredSteering == -0.75f, "physics values");
    Assert(t.SuspensionTravel.FrontLeft == 0.031f && t.SuspensionVelocity.RearRight == -0.25f, "suspension");
    Assert(t.Session.CarName == "McLaren 720S GT3" && t.Session.TyreCompound.RearRight == "Slick", "names");
    Assert(reader.TryReadNext() is null, "returned the same update twice");

    // One broken value would stop the app or spoil what it learned.
    view.Write(6872, float.NaN);
    Sequence(104);
    Assert(reader.TryReadNext() is null, "passed on steering that isn't a number");
    view.Write(6872, 0.25f);
    Sequence(106);
    Assert(reader.TryReadNext() is { Steering: 0.25f }, "didn't recover from a broken update");

    view.Write(0, 13u);
    Sequence(108);
    Assert(reader.TryReadNext() is null && reader.UnsupportedVersion == 13, "accepted an older layout");
});

Check("Vanilla plays AMS 2's rumble at the chosen strength, Focused ignores it", () =>
{
    var vanilla = new AppSettings { VibrationMode = VibrationMode.Vanilla, VibrationPercent = 50 };
    FeedbackFrame frame = Engine().Compute(At(1), vanilla, DrivingState.Driving, null, 40, 20, 0, 0);
    Assert(frame is { LeftActuator: 20, RightActuator: 10 }, $"Vanilla at 50%: {frame}");
    frame = Engine().Compute(At(1), vanilla with { VibrationPercent = 200 }, DrivingState.Driving, null, 200, 20, 0, 0);
    Assert(frame is { LeftActuator: 255, RightActuator: 40 }, $"Vanilla at 200%: {frame}");
    frame = Engine().Compute(At(1), new AppSettings { VibrationMode = VibrationMode.Focused }, DrivingState.Driving, null, 200, 200, 0, 0);
    Assert(frame is { LeftActuator: 0, RightActuator: 0 }, $"Focused: {frame}");
});

Check("Focused: a slide plays in both grips, and no warning hides it", () =>
{
    // The limit on slicks is 0.08 rad: 1.25, 1.525, 1.35, 2.15 and 1 times the limit. From 1.47
    // to 2.13 the left grip goes from 25% to 100%, the right from 50% to 100%. Once started it lasts to 1.28.
    var car = new SlipDrive(new AppSettings { VibrationMode = VibrationMode.Focused });
    foreach ((float angle, int left, int right) in new[] { (0.100f, 0, 0), (0.122f, 80, 138), (0.108f, 64, 128), (0.172f, 255, 255), (0.080f, 0, 0) })
    {
        FeedbackFrame frame = car.Run(0.05, slip: 0, throttle: 0, angle: angle);
        Assert(Near(frame, left, right), $"slide of {angle}: {frame}");
    }
    Assert(Near(new SlipDrive(new AppSettings { VibrationMode = VibrationMode.Focused, VibrationPercent = 50 }).Run(0.05, slip: 0, throttle: 0, angle: 0.172f), 128, 128),
        "strength at 50%");

    // A lock is steady and only adds to a small slide's left grip.
    var locked = new SlipDrive(new AppSettings { VibrationMode = VibrationMode.Focused });
    locked.Run(0.1, slip: -0.25f, throttle: 0, brake: 0.8f, angle: 0.172f);
    Assert(locked.Engine.BrakeSlip is { Active: true }, "no lock");
    foreach ((float slip, float angle, int left, int right) in new[] { (-0.25f, 0.172f, 255, 255), (-0.7f, 0.122f, 255, 138) })
        for (int step = 0; step < 250; step++)
        {
            FeedbackFrame frame = locked.Run(0.002, slip, throttle: 0, brake: 0.8f, angle: angle);
            Assert(Near(frame, left, right), $"lock at {slip} in a slide of {angle}: {frame}");
        }

    car = new SlipDrive(new AppSettings { VibrationMode = VibrationMode.Vanilla });
    FeedbackFrame quiet = car.RunUntilWarning(slip: 0.4f);
    Assert(quiet is { LeftActuator: 0, RightActuator: 0 }, $"Vanilla: {quiet}");
});

Check("Focused: understeer pulses in the left grip, over a rear slide too", () =>
{
    // Half strength is 62.5% left. A rear slide of 1.5 is just past its start: 28% left, 52% right.
    foreach ((float rear, float between, float small) in new[] { (0f, 0f, 0f), (1.5f, 0.284f, 0.523f) })
    {
        var grips = new GripVibration();
        int pulses = 0;
        float previous = 0f;
        for (int step = 0; step < 250; step++)
        {
            (float Large, float Small) level = grips.Compute(At(1 + step * 0.004), null, null, rear, 0.5f, false);
            Assert(Math.Abs(level.Small - small) < 0.001f
                && (Math.Abs(level.Large - 0.625f) < 0.001f || Math.Abs(level.Large - between) < 0.001f), $"rear slide {rear}: {level}");
            if (level.Large > previous && level.Large > 0.5f) pulses++;
            previous = level.Large;
        }
        Assert(pulses == 3, $"{pulses} pulses in a second");
        Assert(grips.Compute(At(2.1), null, null, 0f, null, false) == (0f, 0f), "didn't end with the warning");
    }
});

Check("Focused: the rev limiter runs the left grip until the RPM falls, unless another warning plays", () =>
{
    var engine = Engine();
    double time = 1;
    // Maximum 8000 rpm, 6 gears. The warning starts at 7960 rpm and ends below 7840.
    foreach ((string moment, float rpm, int gear, float throttle, float speed, int left) in new[]
    {
        ("just below the limiter", 7950f, 3, 1f, 45f, 0), ("on it", 7970f, 3, 1f, 45f, 153), ("bouncing", 7850f, 3, 1f, 45f, 153),
        ("after the bounce", 7830f, 3, 1f, 45f, 0), ("launching", 8000f, 1, 1f, 10f, 0), ("in top gear", 8000f, 6, 1f, 70f, 0),
        ("in neutral", 8000f, 0, 1f, 45f, 0), ("off the throttle", 8000f, 3, 0.2f, 45f, 0),
        // Like the Copa Truck, which has a gear more than the game reports.
        ("in an unreported gear", 8000f, 7, 1f, 80f, 0), ("below that gear", 8000f, 6, 1f, 70f, 153)
    })
    {
        time += 0.01;
        FeedbackFrame frame = engine.Compute(At(time), new AppSettings { VibrationMode = VibrationMode.Focused }, DrivingState.Driving, new TelemetrySnapshot
        {
            ObservedTimestamp = At(time), Sequence = 2, Session = Names("Car"), GameState = Ams2GameState.Playing,
            Rpm = rpm, MaxRpm = 8000, Gear = gear, GearCount = 6, UnfilteredThrottle = throttle, SpeedMetersPerSecond = speed,
            LocalVelocity = new(0, 0, -speed), TyreRps = new(-speed / 0.34f, -speed / 0.34f, -speed / 0.34f, -speed / 0.34f)
        }, 0, 0, 0, 0);
        Assert(frame.LeftActuator == left && frame.RightActuator == 0, $"{moment}: {frame}");
    }

    (float Large, float Small) level = new GripVibration().Compute(At(1), 0.5f, null, 0f, null, limiter: true);
    Assert(level.Large == 0f && level.Small > 0f, $"with too much throttle: {level}");
});

Check("Focused: wheelspin doesn't move where a slide starts", () =>
{
    var car = new SlipDrive(new AppSettings { VibrationMode = VibrationMode.Focused });
    float before = car.Engine.Slip!.SlipScale;
    // The limit moves after 15 slides, at least a second apart.
    for (int slide = 0; slide < 15; slide++)
    {
        car.Run(1.0, slip: 0.02f);
        car.Run(0.2, slip: 0.25f);
        car.Run(0.1, slip: 0.5f);
    }
    Assert(car.Engine.Slip!.SlipScale > before * 1.2f, "setup did not teach a higher limit");
    FeedbackFrame frame = car.Run(0.5, slip: 0, throttle: 0, angle: 0.122f);
    Assert(Near(frame, 80, 138), $"after wheelspin: {frame}");
});

Check("The throttle warning plays while stuck with spinning wheels, also on little throttle", () =>
{
    // Crawling at 7 km/h in gravel while the wheels turn at 36.
    var car = new SlipDrive(new AppSettings { VibrationMode = VibrationMode.Focused }) { Speed = 2f };
    Assert(Near(car.Run(0.2, slip: 0.02f, throttle: 0.5f, angle: 0.4f), 0, 0), "warned about the angle at walking pace");
    foreach (float throttle in new[] { 0.5f, 0.22f })
        Assert(car.Run(0.3, slip: 4f, throttle: throttle).RightActuator > 0, $"silent at {throttle} throttle");
    Assert(car.Run(0.05, slip: 4f, throttle: 0).RightActuator == 0, "didn't end off the throttle");

    // In Immersive the off-track rumble joins in, although the suspension is still. It is 20%
    // here and 80% at speed.
    car = new SlipDrive(new AppSettings { VibrationMode = VibrationMode.Immersive }) { Speed = 2f, Terrain = new(8, 8, 8, 8) };
    FeedbackFrame digging = car.Run(0.7, slip: 4f, throttle: 0.5f);
    Assert(Near(digging, 52, 255), $"digging in: {digging}");
});

Check("The throttle warning lasts while TC cuts the throttle, but not through a lift", () =>
{
    // Either way the engine gets 50% instead of 80%, and the slip starts to fall.
    foreach (bool tc in new[] { true, false })
    {
        var car = new SlipDrive(new AppSettings());
        car.RunUntilWarning(slip: 0.4f);
        car.Run(0.05, slip: 0.4f);
        car.TcCut = tc ? 0.3f : 0f;
        car.Run(0.05, slip: 0.35f, throttle: tc ? 0.8f : 0.5f);
        Assert(car.Engine.Slip is { } slip && slip.Active == tc, tc ? "TC ended it" : "a lift didn't end it");
        if (!tc) continue;
        // The flag can end before the throttle is back.
        car.TcFlag = false;
        car.Run(0.008, slip: 0.34f);
        Assert(car.Engine.Slip is { Active: true }, "the end of TC ended it");
    }
});

Check("Focused: a slide lasts through a spin, but not through a pause or into reverse", () =>
{
    var car = new SlipDrive(new AppSettings { VibrationMode = VibrationMode.Focused });
    FeedbackFrame frame = car.Run(0.05, slip: 0, throttle: 0, angle: 3.1f);
    Assert(Near(frame, 255, 255), $"sliding backwards: {frame}");
    car.Gear = -1;
    frame = car.Run(0.05, slip: 0, throttle: 0, angle: 3.1f);
    Assert(Near(frame, 0, 0), $"reversing: {frame}");

    car = new SlipDrive(new AppSettings { VibrationMode = VibrationMode.Focused });
    car.Run(0.05, slip: 0, throttle: 0, angle: 0.122f);
    car.State = DrivingState.Inactive;
    car.Run(0.05, slip: 0, throttle: 0, angle: 0.122f);
    car.State = DrivingState.Driving;
    frame = car.Run(0.05, slip: 0, throttle: 0, angle: 0.108f);
    Assert(Near(frame, 0, 0), $"below the start after a pause: {frame}");
});

Check("Immersive: each moment plays its own effect", () =>
{
    // The car's normal suspension speed is 0.019. All wheels at 10 times that are a kerb or
    // gravel of size 0.29, one at 7 and 17.5 times bumps of 0.13 and 0.83, two at 57.5 times a
    // landing of 0.5.
    const float normal = 0.019f;
    Wheels<float> smooth = new(normal, normal, normal, normal), rough = new(0.19f, 0.19f, 0.19f, 0.19f);
    foreach ((string moment, uint terrain, Wheels<float> suspension, int left, int right) in new[]
    {
        ("smooth road", 0u, smooth, 0, 0), ("rumble strip", 10u, rough, 0, 109), ("gravel", 8u, rough, 86, 0), ("smooth run-off", 46u, smooth, 0, 0)
    })
    {
        SlipDrive car = Car();
        car.Terrain = new(terrain, terrain, terrain, terrain);
        car.SuspensionVelocity = suspension;
        FeedbackFrame frame = Coast(car, 0.05);
        Assert(Near(frame, left, right), $"{moment}: {frame}");
    }

    foreach ((string moment, Wheels<float> suspension, int start, double length) in new[]
    {
        ("small bump", smooth with { RearLeft = 0.133f }, 65, 0.06), ("bump", smooth with { RearLeft = 0.3325f }, 136, 0.06), ("landing", smooth with { FrontLeft = 1.0925f, FrontRight = 1.0925f }, 217, 0.35)
    })
    {
        SlipDrive car = Car();
        car.SuspensionVelocity = suspension;
        Coast(car, 0.004);
        car.SuspensionVelocity = smooth;
        FeedbackFrame frame = Coast(car, 0.004);
        Assert(Math.Abs(frame.LeftActuator - start) <= 3 && frame.RightActuator == 0, $"{moment}: {frame}");
        Assert(Near(Coast(car, length), 0, 0), $"{moment} didn't end");
    }

    SlipDrive bumpy = Car();
    foreach ((float hit, int left) in new[] { (0.133f, 65), (0.3325f, 136) })
    {
        bumpy.SuspensionVelocity = smooth with { RearLeft = hit };
        Coast(bumpy, 0.004);
        bumpy.SuspensionVelocity = smooth;
        FeedbackFrame frame = Coast(bumpy, 0.02);
        Assert(Math.Abs(frame.LeftActuator - left) <= 3, $"bump of {hit}: {frame}");
    }

    // One shift through neutral and a wrong gear.
    SlipDrive shifting = Car();
    int taps = 0;
    bool playing = false;
    foreach (int gear in new[] { 4, 0, 1, 5, 5, 5, 5, 5 })
    {
        shifting.Gear = gear;
        for (int step = 0; step < 10; step++)
        {
            FeedbackFrame frame = Coast(shifting, 0.004);
            Assert(Near(frame, 0, 0) || Near(frame, 128, 153), $"shift: {frame}");
            if (frame.LeftActuator > 0 && !playing) taps++;
            playing = frame.LeftActuator > 0;
        }
    }
    Assert(taps == 1, $"{taps} taps for one shift");

    // The engine at standstill, half its revs: 10% x 0.85.
    SlipDrive idling = Car();
    (idling.Speed, idling.Rpm) = (0f, 4000f);
    Assert(Near(Coast(idling, 0.6), 0, 22), "engine");

    static SlipDrive Car() => new(new AppSettings { VibrationMode = VibrationMode.Immersive });
    static FeedbackFrame Coast(SlipDrive car, double seconds) => car.Run(seconds, slip: 0, throttle: 0);
});

Check("Immersive: each grip plays its strongest effect, and a pause ends them all", () =>
{
    var focused = new SlipDrive(new AppSettings { VibrationMode = VibrationMode.Focused });
    var car = new SlipDrive(new AppSettings { VibrationMode = VibrationMode.Immersive }) { SuspensionVelocity = new(0.19f, 0.19f, 0.19f, 0.19f) };
    byte warning = focused.RunUntilWarning(slip: 0.4f).RightActuator;
    car.RunUntilWarning(slip: 0.4f);
    // The kerb is 43% (109), weaker than the throttle warning. Digging into gravel is 80%.
    Assert(warning > 100, $"warning too weak to tell: {warning}");
    foreach ((string moment, uint terrain, float rpm, int left) in new[]
        { ("kerb", 10u, 0f, 0), ("spinning on gravel", 8u, 0f, 204), ("on the limiter", 0u, 8000f, 153) })
    {
        car.Terrain = new(terrain, terrain, terrain, terrain);
        car.Rpm = rpm;
        if (terrain == 0) car.SuspensionVelocity = default;
        // The rumble lasts 0.1 s past the rough surface.
        FeedbackFrame frame = car.Run(0.15, slip: 0.4f), expected = focused.Run(0.15, slip: 0.4f);
        Assert(Math.Abs(frame.LeftActuator - left) <= 1 && frame.RightActuator == expected.RightActuator && expected.LeftActuator == 0,
            $"{moment}: {frame}, Focused {expected}");
    }

    // Cornering at 6.9 g is no collision, and neither is the game stopping the car in its pit box.
    car = new SlipDrive(new AppSettings { VibrationMode = VibrationMode.Immersive }) { Yaw = 1.7f };
    FeedbackFrame hit = car.Run(0.1, slip: 0, throttle: 0);
    Assert(Near(hit, 0, 0), $"fast corner: {hit}");
    car = new SlipDrive(new AppSettings { VibrationMode = VibrationMode.Immersive }) { Speed = 36, PitMode = Ams2PitMode.DrivingIntoPits };
    hit = car.Run(0.05, slip: 0, throttle: 0);
    Assert(Near(hit, 0, 0), $"pit box: {hit}");

    // 40 to 36 m/s at once is about 8 g.
    car = new SlipDrive(new AppSettings { VibrationMode = VibrationMode.Immersive }) { Speed = 36 };
    hit = car.Run(0.05, slip: 0, throttle: 0);
    Assert(hit.LeftActuator is > 178 and < 205 && hit.RightActuator == hit.LeftActuator, $"collision: {hit}");
    car.State = DrivingState.Inactive;
    car.Run(0.1, slip: 0, throttle: 0);
    car.State = DrivingState.Driving;
    hit = car.Run(0.004, slip: 0, throttle: 0);
    Assert(Near(hit, 0, 0), $"after a pause: {hit}");
});

Check("Everything is off unless the car is being driven", () =>
{
    foreach (DrivingState state in new[] { DrivingState.None, DrivingState.Inactive })
        Assert(Engine().Compute(At(1), new AppSettings { VibrationMode = VibrationMode.Vanilla }, state, null, 255, 255, 0, 0)
            == FeedbackFrame.Off, $"output while {state}");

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
    FeedbackFrame brake = engine.Compute(At(1.1), settings, DrivingState.Inactive, null, 0, 0, 255, 255);
    Assert(brake == new FeedbackFrame(0, 0, new(0x01, 0, 45), TriggerEffect.Off, default), $"brake test: {brake}");

    preview.Start(PreviewEffect.VanillaVibration, At(2));
    Assert(engine.Compute(At(2.1), settings, DrivingState.None, null, 0, 0, 0, 0).LeftActuator == 128, "no vibration test");
    Assert(engine.Compute(At(4), settings, DrivingState.None, null, 0, 0, 0, 0) == FeedbackFrame.Off, "test never ended");

    preview.Start(PreviewEffect.VanillaVibration, At(5));
    Assert(engine.Compute(At(5.1), settings, DrivingState.Driving, null, 0, 0, 0, 0).LeftActuator == 0, "test played while driving");
    Assert(engine.Compute(At(5.2), settings, DrivingState.Inactive, null, 0, 0, 0, 0) == FeedbackFrame.Off, "test resumed");

    // Throttle, brake, understeer and slide, each at half its size, then the limiter. Understeer is off again 0.2 s into its pulse.
    preview.Start(PreviewEffect.FocusedVibration, At(5.3));
    foreach ((double time, int left, int right) in new[] { (6.3, 0, 191), (7.5, 0, 0), (8.7, 159, 0), (11.1, 159, 0), (11.3, 0, 0), (13.5, 159, 191), (14.6, 0, 0), (15.9, 153, 0), (17, 0, 0) })
    {
        FeedbackFrame grips = engine.Compute(At(time), settings, DrivingState.Inactive, null, 0, 0, 0, 0);
        Assert(Math.Abs(grips.LeftActuator - left) <= 1 && Math.Abs(grips.RightActuator - right) <= 1, $"grips at {time} s: {grips}");
    }

    var lights = new AppSettings { ShiftLight = true, AbsLight = true };
    preview.Start(PreviewEffect.Lights, At(13), lights: 2);
    foreach ((double time, LightColor expected) in new[] { (14.9, Lightbar.Shift), (15.1, Lightbar.Abs), (16.9, Lightbar.Abs), (17.1, default) })
        Assert(engine.Compute(At(time), lights, DrivingState.Inactive, null, 0, 0, 0, 0).Light == expected, $"light at {time} s");
});

Check("Each resistance curve has its force along the travel", () =>
{
    (ResistanceCurve, ResistanceStrength, byte[] Forces)[] curves =
    [
        (ResistanceCurve.Constant, ResistanceStrength.Lightest, [1, 1, 1]),
        (ResistanceCurve.Constant, ResistanceStrength.Heaviest, [60, 60, 60]),
        (ResistanceCurve.Progressive, ResistanceStrength.Lightest, [1, 8, 15]),
        (ResistanceCurve.Plateau, ResistanceStrength.Standard, [10, 45, 45]),
        (ResistanceCurve.Peak, ResistanceStrength.Heavier, [20, 55, 20])
    ];
    foreach ((ResistanceCurve curve, ResistanceStrength strength, byte[] forces) in curves)
        for (int step = 0; step < 3; step++)
        {
            byte position = (byte)(step * 127.5);
            var settings = new AppSettings { BrakeResistanceCurve = curve, BrakeResistanceStrength = strength };
            FeedbackFrame frame = Engine().Compute(At(1), settings, DrivingState.Driving, null, 0, 0, position, 0);
            Assert(frame.LeftTrigger == new TriggerEffect(0x01, 0, forces[step]) && frame.RightTrigger == new TriggerEffect(0x01, 0, 10),
                $"{curve}/{strength} at {position}: {frame}");
        }
    Assert(Engine().Compute(At(1), new AppSettings { BrakeResistanceCurve = ResistanceCurve.Off }, DrivingState.Driving, null, 0, 0, 255, 0)
        .LeftTrigger == TriggerEffect.Off, "resistance while Off");
});

Check("Feedback reads AMS 2's telemetry on both pedals, and each type has its own feel", () =>
{
    TriggerEffect resting = new(0x01, 0, 10);
    TriggerEffect wall = new(0x06, 90, 3);
    foreach (FeedbackType type in new[] { FeedbackType.Pulse, FeedbackType.Wall })
    {
        var throttle = new SlipDrive(new AppSettings { ThrottleFeedbackType = type, BrakeFeedbackType = FeedbackType.Off });
        Assert(throttle.Run(0.2, slip: 0.02f).RightTrigger == resting, $"{type}: warned with grip");
        // Five times the limit, where the grips are at their strongest.
        FeedbackFrame frame = throttle.RunUntilWarning(slip: 0.4f);
        // About 0, 40, 60, 90 and 110 ms into the warning.
        foreach ((double wait, bool tap) in new[] { (0, true), (0.036, true), (0.020, false), (0.028, false), (0.020, true) })
        {
            if (wait > 0) frame = throttle.Run(wait, slip: 0.4f);
            Assert(frame.RightTrigger == (tap || type == FeedbackType.Wall ? wall : resting) && frame.LeftTrigger == resting
                && frame is { LeftActuator: 0, RightActuator: 255 }, $"{type} after {wait} s more: {frame}");
        }

        // Rear wheels turning 30% slower than the ground, with the wheel sizes learned on throttle.
        var brake = new SlipDrive(new AppSettings { ThrottleFeedbackType = FeedbackType.Off, BrakeFeedbackType = type });
        Assert(brake.Run(0.2, slip: -0.05f, throttle: 0, brake: 0.8f).LeftTrigger == resting, $"{type}: warned below the limit");
        int warned = 0, grip = 0;
        for (int step = 0; step < 50; step++)
        {
            frame = brake.Run(0.002, slip: -0.3f, throttle: 0, brake: 0.8f);
            if (frame.LeftTrigger == wall) warned++;
            grip = Math.Max(grip, frame.LeftActuator);
            Assert(frame.RightActuator == 0, $"{type}: the brake warned in the right grip");
            Assert(frame.RightTrigger == resting, $"{type}: the brake warned on R2");
        }
        Assert(warned > 0, $"{type}: no brake warning");
        // 0.3 is 29% of the way from 0.18 to 0.6, so 25% + 0.29 x 75%.
        Assert(Math.Abs(grip - 118) <= 1, $"{type}: grips at {grip} for a light lock");
    }

    var off = new SlipDrive(new AppSettings { ThrottleFeedbackType = FeedbackType.Off, BrakeFeedbackType = FeedbackType.Off });
    Assert(off.Run(0.3, slip: 0.2f).RightTrigger == resting, "throttle warned while Off");
    Assert(off.Engine.Slip is { Active: true, Drivetrain: Drivetrain.Rear }, "stopped detecting while Off");
    Assert(off.Run(0.3, slip: -0.3f, throttle: 0, brake: 0.8f).LeftTrigger == resting, "brake warned while Off");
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

Check("The feedback tests play from 60% of the pedal until a clear lift", () =>
{
    TriggerEffect wall = new(0x06, 90, 3);
    foreach (PreviewEffect test in new[] { PreviewEffect.ThrottleFeedback, PreviewEffect.BrakeFeedback })
    {
        var settings = new AppSettings { ThrottleFeedbackType = FeedbackType.Wall, BrakeFeedbackType = FeedbackType.Wall };
        var preview = new EffectPreview();
        var engine = new FeedbackEngine(preview);
        preview.Start(test, At(1));
        double time = 1;
        foreach ((double travel, bool warns) in new[] { (0.55, false), (0.62, true), (0.50, true), (0.40, false), (0.55, false), (0.62, true) })
        {
            time += 0.1;
            byte position = (byte)(travel * 255);
            FeedbackFrame frame = engine.Compute(At(time), settings, DrivingState.Inactive, null, 0, 0, position, position);
            (TriggerEffect tested, TriggerEffect other) = test == PreviewEffect.BrakeFeedback
                ? (frame.LeftTrigger, frame.RightTrigger) : (frame.RightTrigger, frame.LeftTrigger);
            Assert(tested == wall == warns && other == TriggerEffect.Off && frame is { LeftActuator: 0, RightActuator: 0 }, $"{test} at {travel:0%}: {frame}");
        }
    }
});

Check("The shift light learns each gear's best shift point, never past the limiter", () =>
{
    // Torque falls evenly to zero at 12600 rpm, and the next gear drops the RPM to 80%.
    // Both gears then pull equally at 12600 / (1 + 0.8) = 7000, and the light leads that by 0.1 s.
    var falling = new ShiftDrive(rpm => (12600 - rpm) / 20);
    falling.Learn();
    Assert(Math.Abs(falling.LitAt(gear: 2) - 6900) <= 50, $"lit at {falling.LitAt(gear: 2)}, not at 6900");
    Assert(Math.Abs(falling.Engine.ShiftRpm!.Value - 6900) <= 50, $"learned {falling.Engine.ShiftRpm}");
    Assert(float.IsNaN(falling.LitAt(gear: 3)), "asked for a shift in top gear");

    // An engine that pulls to the top: 0.25 s before the limiter, or at 99% where the RPM climbs slowly.
    var slow = new ShiftDrive(_ => 300, climb: 200);
    Assert(Math.Abs(slow.LitAt(gear: 2) - 7760) <= 20, "not at 97% before learning");
    slow.Learn();
    Assert(Math.Abs(slow.LitAt(gear: 2) - 7920) <= 20, "not at 99% in a slow gear");
    var pulling = new ShiftDrive(_ => 300);
    pulling.Learn();
    Assert(Math.Abs(pulling.LitAt(gear: 2) - 7750) <= 20, $"lit at {pulling.LitAt(gear: 2)}, not 0.25 s before the limiter");
    slow.Car = "Other car";
    Assert(Math.Abs(slow.LitAt(gear: 2) - 7760) <= 20, "kept across a car change");
});

Check("The shift light doesn't flicker, and the lightbar shows shift before ABS before TC", () =>
{
    LightColor dark = default, blue = new(0, 90, 255), yellow = new(255, 220, 0), red = new(255, 0, 0);
    const uint tc = 1 << 6;
    var shift = new AppSettings { ShiftLight = true };
    var aids = new AppSettings { TcLight = true, AbsLight = true };
    AppSettings all = aids with { ShiftLight = true };

    FeedbackEngine engine = Engine();
    Light(engine, 1, shift, 6000);
    Assert(Light(engine, 1.2, shift, 7800) == blue && Light(engine, 1.3, shift, 7400) == blue, "flickered just below the shift point");
    // Upshifts as AMS 2 reports them: neutral, a wrong gear for one update, then the
    // new gear. Some cars go straight to the new gear.
    Assert(Light(engine, 1.4, shift, 7900, gear: 0) == dark, "still lit during the shift");
    Assert(Light(engine, 1.47, shift, 7850, gear: 2) == dark, "lit again by the wrong gear");
    Assert(Light(engine, 1.48, shift, 7800, gear: 4) == dark && Light(engine, 1.7, shift, 7800, gear: 4) == blue, "next gear");
    Assert(Light(engine, 1.8, shift, 7800, gear: 5) == dark, "still lit after a shift without neutral");
    Assert(Light(engine, 2, shift, 7800, gear: 5) == blue && Light(engine, 2.1, shift, 7800, gear: 5, throttle: 0) == dark, "lift");

    engine = Engine();
    Light(engine, 1, all, 6000);
    Assert(Light(engine, 1.2, all, 7000, flags: tc) == yellow, "TC");
    Assert(Light(engine, 1.25, all, 7000, flags: tc, abs: true) == red, "ABS over TC");
    Assert(Light(engine, 1.26, all, 7800, flags: tc, abs: true) == blue, "shift over both");
    Assert(Light(engine, 1.39, aids, 7800) == red && Light(engine, 1.45, aids, 7800) == dark, "hold");
    Assert(Light(engine, 2, aids with { AbsLight = false }, 7800, abs: true) == dark
        && Light(engine, 3, aids with { TcLight = false }, 7800, flags: tc) == dark, "showed a light that is switched off");

    var report = new byte[DualSenseReportBuilder.UsbReportLength];
    DualSenseReportBuilder.BuildUsb(FeedbackFrame.Off with { Light = new(1, 2, 3) }, report, initializeLights: false);
    Assert(report[43..48] is [0, 0, 1, 2, 3], "report bytes");

    static LightColor Light(FeedbackEngine engine, double time, AppSettings settings, float rpm, int gear = 3, float throttle = 1,
        uint flags = 0, bool abs = false)
        => engine.Compute(At(time), settings, DrivingState.Driving, new TelemetrySnapshot
        {
            ObservedTimestamp = At(time), Sequence = 2, Session = Names("Car"), GameState = Ams2GameState.Playing,
            Rpm = rpm, MaxRpm = 8000, Gear = gear, GearCount = 6, UnfilteredThrottle = throttle, CarFlags = flags, AntiLockActive = abs
        }, 0, 0, 0, 0).Light;
});

SlipWallChecks.Run(Check);
BrakeSlipChecks.Run(Check);
UndersteerChecks.Run(Check);

Check("A capture is a complete .csv.gz with matching columns", () =>
{
    string path = Path.Combine(Path.GetTempPath(), $"ams2-test-{Guid.NewGuid():N}.csv.gz");
    try
    {
        var capture = new TelemetryCapture(path);
        // The app missed the updates 4 and 6.
        foreach (uint sequence in new uint[] { 0, 2, 8 })
            capture.TryWrite(new TelemetrySnapshot
            {
                ObservedTimestamp = Stopwatch.GetTimestamp(), Sequence = sequence, Rpm = 6500.5f,
                Session = Names("Car \"R\", Evo")
            }, DrivingState.Driving, new ControllerInput(-32767, 0, 255, 51), 10, 20, FeedbackFrame.Off, null, null, null, null, new AppSettings());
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
        Assert(lines[2].EndsWith(",0") && lines[3].EndsWith(",2"), "missed updates");
        Assert(lines[3].Contains(",-1.00000,0.00000,1.00000,0.20000,10,20,"), "controller input");
        Assert(lines[3].Contains("\"Car \"\"R\"\", Evo\""), "car name isn't quoted");
    }
    finally { File.Delete(path); }
});

Check("Broken or out-of-range settings files are handled", () =>
{
    string path = Path.Combine(Path.GetTempPath(), $"ams2-test-{Guid.NewGuid():N}.json");
    try
    {
        var saved = new AppSettings { BrakeResistanceCurve = ResistanceCurve.Peak, VibrationMode = VibrationMode.Vanilla, ThrottleFeedbackType = FeedbackType.Wall };
        Assert(saved.TrySave(path) && AppSettings.Load(path) == saved, "didn't survive a restart");
        File.WriteAllText(path, """{ "BrakeResistanceCurve": 99, "VibrationPercent": 900 }""");
        Assert(AppSettings.Load(path) == new AppSettings { VibrationPercent = 200 }, "out-of-range values");
        // The app shows Wall as Constant.
        File.WriteAllText(path, """{ "ThrottleFeedbackType": "Constant", "ShiftLight": 1, "VibrationPercent": 50 }""");
        Assert(AppSettings.Load(path) == new AppSettings { VibrationPercent = 50 }, "one unknown word reset the other settings");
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
static bool Near(FeedbackFrame frame, int left, int right)
    => Math.Abs(frame.LeftActuator - left) <= 1 && Math.Abs(frame.RightActuator - right) <= 1;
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
    private readonly AppSettings _settings;
    private double _time = 1;

    public FeedbackEngine Engine { get; } = new(new EffectPreview());
    public SessionInfo Session { get; set; } = Names("Test car");
    public uint SessionState { get; set; } = 1;
    public DrivingState State { get; set; } = DrivingState.Driving;
    public int Gear { get; set; } = 4;
    public float Speed { get; set; } = 40f;
    public float Yaw { get; set; }
    public Ams2PitMode PitMode { get; set; }
    public float Rpm { get; set; }
    // How much of the throttle TC takes away.
    public float TcCut { get; set; }
    public bool TcFlag { get; set; } = true;
    public Wheels<uint> Terrain { get; set; }
    // The level a car starts with before its own is learned.
    public Wheels<float> SuspensionVelocity { get; set; } = new(0.019f, 0.019f, 0.019f, 0.019f);

    public SlipDrive(AppSettings settings)
    {
        _settings = settings;
        Run(2, slip: 0, throttle: 0.1f);
        Run(1, slip: 0.021f);
    }

    public FeedbackFrame Run(double seconds, float slip, float throttle = 0.8f, float brake = 0f, float angle = 0f)
    {
        FeedbackFrame frame = FeedbackFrame.Off;
        for (double end = _time + seconds; _time < end;) frame = Step(slip, throttle, brake, angle);
        return frame;
    }

    public FeedbackFrame RunUntilWarning(float slip)
    {
        for (int step = 0; step < 100; step++)
            if (Step(slip, 0.8f, 0f, 0f) is { RightTrigger.Mode: not 0x01 } frame) return frame;
        throw new InvalidOperationException("never warned");
    }

    private FeedbackFrame Step(float slip, float throttle, float brake, float angle)
    {
        _time += 0.004;
        long now = At(_time);
        return Engine.Compute(now, _settings, State, new TelemetrySnapshot
        {
            ObservedTimestamp = now, Sequence = 2, Session = Session, SessionState = SessionState,
            GameState = Ams2GameState.Playing, PitMode = PitMode, SpeedMetersPerSecond = Speed, Gear = Gear, Throttle = throttle - TcCut, UnfilteredThrottle = throttle, Brake = brake,
            CarFlags = TcCut > 0 && TcFlag ? 1u << 6 : 0, Rpm = Rpm, MaxRpm = 8000, Terrain = Terrain, SuspensionVelocity = SuspensionVelocity,
            AntiLockSetting = -1, TyreFlags = new(7, 7, 7, 7),
            LocalVelocity = new(Speed * MathF.Sin(angle), 0, -Speed * MathF.Cos(angle)), LocalAcceleration = new(0, 0, -3), AngularVelocity = new(0, Yaw, 0),
            TyreRps = new(-Speed / 0.34f, -Speed / 0.34f, -Speed * (1 + slip) / 0.354f, -Speed * (1 + slip) / 0.354f)
        }, 0, 0, 0, 0);
    }

    private static long At(double seconds) => (long)(Stopwatch.Frequency * (seconds + 1));
    private static SessionInfo Names(string car) => new(car, "GT3", "Monza", "GP", new("Slick", "Slick", "Slick", "Slick"));
}
// A three-speed car at full throttle whose RPM climbs by the given amount a second,
// with the given torque curve and a maximum of 8000.
sealed class ShiftDrive(Func<float, float> torque, float climb = 1000)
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
        for (float rpm = 4500; rpm < 8000; rpm += climb * 0.004f)
        {
            _time += 0.004;
            float wheel = -rpm / (100 * MathF.Pow(0.8f, gear));
            long now = (long)(Stopwatch.Frequency * _time);
            LightColor light = Engine.Compute(now, new AppSettings { ShiftLight = true }, DrivingState.Driving, new TelemetrySnapshot
            {
                ObservedTimestamp = now, Sequence = 2, GameState = Ams2GameState.Playing,
                Session = new(Car, "GT3", "Monza", "GP", new("Slick", "Slick", "Slick", "Slick")),
                Rpm = rpm, MaxRpm = 8000, Gear = gear, GearCount = 3, Throttle = 1, UnfilteredThrottle = 1,
                EngineTorque = torque(rpm), SpeedMetersPerSecond = -wheel * 0.34f, LocalVelocity = new(0, 0, wheel * 0.34f),
                LocalAcceleration = new(0, 0, wheel * 0.34f * climb / rpm), TyreRps = new(wheel, wheel, wheel, wheel)
            }, 0, 0, 0, 0).Light;
            if (light != default && float.IsNaN(lit)) lit = rpm;
        }
        return lit;
    }
}
