# AMS2 DualSense Feedback

DualSense trigger resistance, slip feedback, vibration and lightbar for Automobilista 2 on Windows.

## Setup

1. Install [ViGEmBus](https://github.com/nefarius/ViGEmBus/releases) and connect the DualSense by USB.
2. In AMS 2, set **Options → System → Shared Memory** to **Project CARS 2**.
3. Disable Steam Input for AMS 2, and close DS4Windows and ACC DualSense Feedback.
4. If you use HidHide, add `AMS2DualSenseFeedback.exe` to its Applications list.
5. Run `AMS2DualSenseFeedback.exe` from a writable folder, then start AMS 2 and drive.

Changes apply at once and are saved to `AMS2DualSenseFeedback.settings.json` next to the EXE. Hover the `?` beside
a setting for what it does, and press **Test** to feel it while the game is paused.

**Slip feedback** warns you through R2 when the driven tyres slide past their grip limit, with TC on or off. It is off until you
choose **Pulse** (R2 goes light and pulses) or **Wall** (R2 pushes back). It learns each car while you drive, and starts over
with a new car, tyre type or session.

The **lightbar** has three lights you can switch on separately. If several apply at once, the first in this list wins:

- **Optimal Shift Light** (blue): comes on just before the best moment to shift up. The app learns it for each gear from the
  engine's torque, and starts over with a new car. Until a gear is learned, the light comes on at 96% of max RPM.
- **ABS Active Light** (red): ABS works.
- **TC Active Light** (yellow): TC cuts power.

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
