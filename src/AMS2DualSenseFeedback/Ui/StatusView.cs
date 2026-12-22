using System.Globalization;
using AMS2DualSenseFeedback.Haptics;
using AMS2DualSenseFeedback.Runtime;
using AMS2DualSenseFeedback.Telemetry;

namespace AMS2DualSenseFeedback.Ui;

internal enum StatusDot { Idle, Good, Problem }

internal sealed record SetupProblem(string Title, string Fix);

// The runtime's state in the words the window shows.
internal sealed record StatusView(
    string Controller,
    StatusDot ControllerDot,
    string Game,
    StatusDot GameDot,
    string Session,
    IReadOnlyList<SetupProblem> Problems,
    bool Driving,
    bool CanTest,
    bool ReceivesTelemetry)
{
    public static StatusView From(RuntimeStatus status, bool slipFeedback)
    {
        if (status.Failure is { } failure)
            return new StatusView("Stopped", StatusDot.Problem, "Stopped", StatusDot.Problem, "",
                [new("Restart this app", $"Feedback stopped working: {failure.Message}")],
                Driving: false, CanTest: false, ReceivesTelemetry: false);

        var problems = new List<SetupProblem>();
        (string controller, StatusDot controllerDot) = status.Controller switch
        {
            ControllerState.Connected => ("Connected USB", StatusDot.Good),
            ControllerState.Searching => ("Disconnected", StatusDot.Idle),
            ControllerState.NotFound => ("Disconnected", StatusDot.Problem),
            _ => ("Blocked", StatusDot.Problem)
        };
        switch (status.Controller)
        {
            case ControllerState.ConflictingApp:
                string app = status.ConflictingApp == "ACCDualSenseFeedback"
                    ? "ACC DualSense Feedback" : status.ConflictingApp ?? "the other controller app";
                problems.Add(new($"Close {app}",
                    $"It is using the controller. This app connects by itself once {app} is closed."));
                break;
            case ControllerState.NotFound:
                problems.Add(new("Connect the DualSense by USB",
                    "If you use HidHide, add AMS2DualSenseFeedback.exe to its Applications list."));
                break;
            case ControllerState.VirtualControllerFailed:
                problems.Add(new("Install or repair ViGEmBus",
                    "The virtual controller couldn't start. Get ViGEmBus from github.com/nefarius/ViGEmBus/releases."));
                break;
        }

        bool live = status.Driving is DrivingState.Driving or DrivingState.PitBox;
        (string game, StatusDot gameDot) = ("Waiting", StatusDot.Idle);
        if (status is { GameRunning: true, GameLoading: false, SharedMemoryFound: false })
        {
            (game, gameDot) = ("No telemetry", StatusDot.Problem);
            problems.Add(new("Turn on Shared Memory in AMS 2", "Options → System → Shared Memory → Project CARS 2"));
        }
        else if (status is { GameRunning: true, UnsupportedVersion: { } version })
        {
            (game, gameDot) = ("No telemetry", StatusDot.Problem);
            problems.Add(new("Update AMS 2",
                $"It sends shared memory version {version}, but this app needs {Ams2SharedMemoryPage.SupportedVersion} or newer."));
        }
        else if (status is { GameRunning: true, Telemetry: not null })
        {
            (game, gameDot) = live ? ("Live", StatusDot.Good) : ("Paused", StatusDot.Idle);
        }

        string slip = slipFeedback ? $" · Slip: {Describe(status.Slip)}" : "";
        string session = status switch
        {
            { GameRunning: false } => "Start AMS 2 when you're ready",
            { GameLoading: true, SharedMemoryFound: false } => "AMS 2 is loading",
            { Telemetry.Session: { CarName.Length: > 0 } names } => names.TyreCompound.FrontLeft.Length == 0
                ? names.CarName + slip : $"{names.CarName} · {names.TyreCompound.FrontLeft}{slip}",
            _ => "No car loaded yet"
        };

        return new StatusView(controller, controllerDot, game, gameDot, session, problems,
            Driving: status.Driving == DrivingState.Driving,
            CanTest: status.Controller == ControllerState.Connected && status.Driving != DrivingState.Driving,
            ReceivesTelemetry: status.Driving != DrivingState.None);
    }

    // Until the driven wheels are known, warnings can come late or not at all.
    private static string Describe(SlipReading? slip) => slip switch
    {
        null or { Drivetrain: Drivetrain.Unknown } => "Learning",
        _ => string.Create(CultureInfo.InvariantCulture, $"Ready ({slip.Drivetrain switch
        {
            Drivetrain.Rear => "RWD",
            Drivetrain.Front => "FWD",
            _ => "AWD"
        }}, {slip.SlipScale:0.000})")
    };
}
