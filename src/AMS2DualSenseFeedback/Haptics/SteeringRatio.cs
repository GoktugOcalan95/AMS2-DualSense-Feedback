namespace AMS2DualSenseFeedback.Haptics;

// Learns how much steering a car needs in calm cornering, in absolute values:
// steering = C1 * yaw / speed + C2 * speed * yaw. C1 is the steering ratio, C2 how much
// more steering the car needs as speed rises. It learns from the averages of whole pieces
// of a corner, and only where steering and turning are both steady: the car follows the
// steering with a delay, so while they change the ratio reads too low or too high.
internal sealed class SteeringRatio
{
    // Clean frames are taken at about 60 Hz, so this is about 0.25 s.
    private const int MinPieceFrames = 16;
    private const double MaxPieceSeconds = 1.5, MaxGapSeconds = 0.1;
    private const int PiecesToLearn = 6, MaxPieces = 128;
    // How much steering or curvature may change from the first to the last quarter of a piece,
    // as a share of its average.
    private const double MaxChange = 0.3;

    // What the ratio is assumed to be before anything is learned, and how sure that is.
    private const double C1Prior = 6, C1Spread = 1.5, C2Prior = 0.0005, C2Spread = 0.002;
    // A piece that is this far off in steering counts half.
    private const double TypicalError = 0.008;
    private const int FitRounds = 12;

    // One clean frame, or the averages of several.
    private readonly record struct Piece(double Steering, double Curvature, double Lateral);

    private readonly Piece[] _pieces = new Piece[MaxPieces];
    private int _count, _next;

    private readonly List<Piece> _frames = [];
    private bool _left;
    private double _pieceStart, _lastFrame;

    public bool Ready => _count >= PiecesToLearn;
    public float C1 { get; private set; }
    public float C2 { get; private set; }

    public void Reset()
    {
        _count = _next = 0;
        _frames.Clear();
        C1 = C2 = 0f;
    }

    // One clean frame of calm cornering. Steering and yaw are absolute, speed is in m/s.
    public void Add(double time, float steering, float yaw, float speed, bool left)
    {
        ClosePiece(time, left);
        if (_frames.Count == 0)
        {
            _pieceStart = time;
            _left = left;
        }
        _lastFrame = time;
        _frames.Add(new(steering, yaw / speed, speed * yaw));
    }

    private void ClosePiece(double time, bool left)
    {
        if (_frames.Count == 0 || (left == _left && time >= _lastFrame && time - _lastFrame <= MaxGapSeconds
            && time - _pieceStart <= MaxPieceSeconds)) return;
        if (_frames.Count >= MinPieceFrames && Steady())
        {
            _pieces[_next] = Average(0, _frames.Count);
            _next = (_next + 1) % MaxPieces;
            _count = Math.Min(_count + 1, MaxPieces);
            if (Ready) Fit();
        }
        _frames.Clear();
    }

    private bool Steady()
    {
        int quarter = _frames.Count / 4;
        Piece all = Average(0, _frames.Count), first = Average(0, quarter), last = Average(_frames.Count - quarter, quarter);
        return Math.Abs(last.Steering - first.Steering) < MaxChange * all.Steering
            && Math.Abs(last.Curvature - first.Curvature) < MaxChange * all.Curvature;
    }

    private Piece Average(int start, int count)
    {
        double steering = 0, curvature = 0, lateral = 0;
        for (int i = start; i < start + count; i++)
        {
            steering += _frames[i].Steering;
            curvature += _frames[i].Curvature;
            lateral += _frames[i].Lateral;
        }
        return new(steering / count, curvature / count, lateral / count);
    }

    // Least squares, repeated so that pieces which don't fit, such as understeer, count less.
    private void Fit()
    {
        const double prior1 = 1 / (C1Spread * C1Spread), prior2 = 1 / (C2Spread * C2Spread);
        double c1 = C1Prior, c2 = C2Prior;
        for (int round = 0; round < FitRounds; round++)
        {
            double a = prior1, b = 0, c = prior2, u = C1Prior * prior1, v = C2Prior * prior2;
            foreach (Piece piece in _pieces.AsSpan(0, _count))
            {
                double error = (piece.Steering - c1 * piece.Curvature - c2 * piece.Lateral) / TypicalError;
                double weight = 1 / (1 + error * error) / (TypicalError * TypicalError);
                a += weight * piece.Curvature * piece.Curvature;
                b += weight * piece.Curvature * piece.Lateral;
                c += weight * piece.Lateral * piece.Lateral;
                u += weight * piece.Curvature * piece.Steering;
                v += weight * piece.Lateral * piece.Steering;
            }
            double determinant = a * c - b * b;
            c1 = (u * c - v * b) / determinant;
            c2 = (a * v - b * u) / determinant;
            if (c2 < 0) (c1, c2) = (u / a, 0);
        }
        (C1, C2) = ((float)c1, (float)c2);
    }
}
