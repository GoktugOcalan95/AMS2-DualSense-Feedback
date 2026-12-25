# AMS2 DualSense Feedback

DualSense trigger resistance, throttle and brake feedback, vibration and lightbar for Automobilista 2 on Windows.

## Setup

1. Install [ViGEmBus](https://github.com/nefarius/ViGEmBus/releases) and connect the DualSense by USB.
2. In AMS 2, set **Options → System → Shared Memory** to **Project CARS 2**.
3. Disable Steam Input for AMS 2, and close DS4Windows and ACC DualSense Feedback.
4. If you use HidHide, add `AMS2DualSenseFeedback.exe` to its Applications list.
5. Run `AMS2DualSenseFeedback.exe` from a writable folder, then start AMS 2 and drive.

Changes apply at once and are saved to `AMS2DualSenseFeedback.settings.json` next to the EXE. Hover the `?` beside
a setting for what it does, and press **Test** to feel it while the game is paused.

Each pedal has a **resistance curve** (how the force changes as you press) and a **strength**.

**Feedback** warns you through the pedal when easing off would help. Choose **Pulse** (the pedal taps your
finger, the default), **Constant** (the pedal pushes back the whole time) or **Off**. It warns when:

- **Throttle:** the driven tyres slide past their grip limit, with TC on or off. The app learns each car while you drive, and
  starts over with a new car, tyre type or session.
- **Brake, without ABS:** a wheel starts to lock.
- **Brake, with ABS:** ABS works while you steer. Braking in a straight line stays silent.

**Vibration mode** decides what the grips do, and **Vibration strength** how strongly:

- **Immersive** (the default) plays everything in Focused, plus what the car is doing:
  - **Right grip:** kerbs, and the engine very faintly.
  - **Left grip:** grass and gravel, a tap for a bump, a fading thump for a hard landing.
  - **Both grips:** a tap for a gear shift, a hard hit for a collision.

  Each grip plays the strongest of its effects, so a warning never cuts these off.
- **Focused** is silent unless you should react:
  - **Right grip:** too much throttle.
  - **Left grip:** too much brake.
  - **Left grip, pulsing:** understeer.
  - **Both grips:** oversteer, on or off the throttle.
  - **Left grip, on the throttle:** you are on the rev limiter, so shift up. Only plays when none of the others do, and never in top gear or below 50 km/h.

  All but the last get stronger the further past the limit you are. The first two follow the pedal warnings above, also with pedal feedback off.
- **Vanilla** plays only AMS 2's own rumble, which the other two ignore.

The **lightbar** has three lights you can switch on separately. If several apply at once, the first in this list wins:

- **Shift Up** (blue): comes on at the best moment to shift up. The app learns it for each gear from the
  engine's torque, leads that moment by 0.1 s and the limiter by about 0.25 s, and starts over with a new car. Until a gear is learned, the light comes on at 97% of max RPM.
- **ABS Active** (red): ABS works.
- **TC Active** (yellow): TC cuts power.

**Start Telemetry Capture** records to `captures\` as `.csv.gz` until you stop it or close the app. You can start it at any time, and
one recording can span several sessions: it waits whenever AMS 2 sends nothing.

## Build

```
dotnet build AMS2DualSenseFeedback.sln
dotnet run --project tests/AMS2DualSenseFeedback.Tests.csproj
dotnet publish src/AMS2DualSenseFeedback -p:PublishProfile=Portable
```

The publish command writes to `dist/AMS2DualSenseFeedback-<version>/`. Raise `Version` in the project file for each new build.

## License

MIT. Based on [ACC DualSense Feedback](https://github.com/Adudumax/ACC-DualSense-Feedback) by Adudumax.
Uses Nefarius.ViGEm.Client (MIT, see `licenses/`).
