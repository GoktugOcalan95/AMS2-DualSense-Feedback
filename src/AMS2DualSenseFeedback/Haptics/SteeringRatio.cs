namespace AMS2DualSenseFeedback.Haptics;

// Learns how much steering a car needs in calm cornering, in absolute values:
// steering = C1 * yaw / speed + C2 * speed * yaw. C1 is the steering ratio, C2 how much
// more steering the car needs as speed rises. It learns from the averages of whole pieces
// of a corner: the car follows the steering with a delay, which single frames would include.
internal sealed class SteeringRatio
{
    // Clean frames are taken at about 60 Hz, so this is about 0.25 s.
    private const int MinPieceFrames = 16;
    private const double MaxPieceSeconds = 1.5, MaxGapSeconds = 0.1;
    private const int PiecesToLearn = 8, MaxPieces = 128;

    // What the ratio is assumed to be before anything is learned, and how sure that is.
    private const double C1Prior = 6, C1Spread = 1.5, C2Prior = 0.0005, C2Spread = 0.002;
    // A piece that is this far off in steering counts half.
    private const double TypicalError = 0.008;
    private const int FitRounds = 12;

    private readonly record struct Piece(double Steering, double Curvature, double Lateral);

    private readonly Piece[] _pieces = new Piece[MaxPieces];
    private int _count, _next;

    private int _frames;
    private bool _left;
    private double _pieceStart, _lastFrame;
    private Piece _sum;

    public bool Ready => _count >= PiecesToLearn;
    public float C1 { get; private set; }
    public float C2 { get; private set; }

    public void Reset()
    {
        _count = _next = _frames = 0;
        C1 = C2 = 0f;
    }

    // One clean frame of calm cornering. Steering and yaw are absolute, speed is in m/s.
    public void Add(double time, float steering, float yaw, float speed, bool left)
    {
        ClosePiece(time, left);
        if (_frames == 0)
        {
            _pieceStart = time;
            _left = left;
            _sum = default;
        }
        _frames++;
        _lastFrame = time;
        _sum = new(_sum.Steering + steering, _sum.Curvature + yaw / speed, _sum.Lateral + speed * yaw);
    }

    private void ClosePiece(double time, bool left)
    {
        if (_frames == 0 || (left == _left && time >= _lastFrame && time - _lastFrame <= MaxGapSeconds
            && time - _pieceStart <= MaxPieceSeconds)) return;
        if (_frames >= MinPieceFrames)
        {
            _pieces[_next] = new(_sum.Steering / _frames, _sum.Curvature / _frames, _sum.Lateral / _frames);
            _next = (_next + 1) % MaxPieces;
            _count = Math.Min(_count + 1, MaxPieces);
            if (Ready) Fit();
        }
        _frames = 0;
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
