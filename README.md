# AMS2 DualSense Feedback

DualSense trigger resistance, throttle and brake feedback, vibration and lightbar for Automobilista 2 on Windows.

## Setup

1. Install [ViGEmBus](https://github.com/nefarius/ViGEmBus/releases) and connect the DualSense by USB.
2. In AMS 2, set **Options → System → Shared Memory** to **Project CARS 2**.
3. Disable Steam Input for AMS 2, and close DS4Windows and ACC DualSense Feedback.
4. If you use HidHide, add `AMS2DualSenseFeedback.exe` to its Applications list.
5. Run `AMS2DualSenseFeedback.exe` from a writable folder, then start AMS 2 and drive.

## Throttle and brake

| Setting | What it does |
| --- | --- |
| **Resistance curve** | How the resistance builds up as you press |
| **Resistance strength** | How hard the pedal is to push |
| **Feedback type** | How the pedal warns you to ease off |

| Resistance curve | Feel |
| --- | --- |
| **Off** | No resistance |
| **Constant** | The same force all the way |
| **Progressive** (default) | Increases evenly to full travel |
| **Plateau** | Increases to half travel, then holds |
| **Peaky** | Increases to half travel, then falls back |

| Feedback type | Feel |
| --- | --- |
| **Off** | No warning |
| **Pulse** (default) | Resistance pulses between normal and hard |
| **Constant** | The pedal pushes back firmly with a stiff buzz |

| Pedal | Warns you when |
| --- | --- |
| **Throttle** | The driven tyres slide past their grip limit |
| **Brake, with ABS** | ABS feedback is active during cornering; straightline braking is silent |
| **Brake, without ABS** | A wheel starts to lock |

The app learns the grip limit for each car while you drive: a rough value in a few corners, a more precise one after a lap or two.

## Vibrations

**Vibration strength** sets how strong the vibrations are for the chosen **Vibration mode**:

| Vibration mode | What you feel |
| --- | --- |
| **Vanilla** | Only AMS 2's own rumble |
| **Immersive** (default) | Replaces the game's rumble with a more detailed implementation |
| **Focused** | A stripped down version of Immersive, that focuses on essential feedback vibrations |

## Lightbar

The lightbar shows a colour when the chosen event happens.

| Light toggle | Colour | On when |
| --- | --- | --- |
| **Shift Up** | Blue | Lights up at the optimal moment to shift up |
| **ABS Active** | Red | Lights up when ABS activates |
| **TC Active** | Yellow | Lights up when Traction control cuts power |

If you enable several lights, the priority is the order of the table.

## Build

Build and test the code:

```
dotnet build AMS2DualSenseFeedback.sln
dotnet run --project tests/AMS2DualSenseFeedback.Tests.csproj
```

Publish an app folder you can run on its own, with one of two profiles:

| Profile | Telemetry capture availability | Output folder |
| --- | --- | --- |
| **Portable** | No | `dist/AMS2DualSenseFeedback-<version>/` |
| **Developer** | Yes | `dist/AMS2DualSenseFeedback-<version>-telemetry/` |

```
dotnet publish src/AMS2DualSenseFeedback -p:PublishProfile=Portable
dotnet publish src/AMS2DualSenseFeedback -p:PublishProfile=Developer
```

`Version` is raised in the project file for each new build.

## Tools

Only in the `Developer` build.

| Button | What it does |
| --- | --- |
| **Start Telemetry Capture** | Records to a `.csv.gz` file in `captures\`; you can start it at any time |
| **Open Captures** | Opens the `captures\` folder |

## License

MIT. Based on [ACC DualSense Feedback](https://github.com/Adudumax/ACC-DualSense-Feedback) by Adudumax.
Uses Nefarius.ViGEm.Client (MIT, see `licenses/`).
