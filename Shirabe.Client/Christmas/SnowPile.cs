namespace Shirabe.Client.Christmas;

/// <summary>
/// The snow lying on one ledge: the height of every few pixels of it. It grows towards a lumpy shape that thins out at
/// both ends, and stays there. Only the numbers; <see cref="SnowCap"/> draws it.
/// </summary>
public sealed class SnowPile(Random random)
{
    private const double ColumnWidth = 3;
    private const double EndWidth = 12; // over which the snow thins out, about the rounded corners
    private const double FillSeconds = 40; // from bare to full, on average

    // Where the two waves that make the lumps start, so that no two ledges look the same.
    private readonly double _broad = random.NextDouble() * Math.Tau;
    private readonly double _fine = random.NextDouble() * Math.Tau;

    private double[] _heights = [];
    private double[] _limits = [];

    public double Width { get; private set; }

    public double Depth { get; private set; }

    /// <summary>From left to right, each between nothing and <see cref="Depth"/>.</summary>
    public ReadOnlySpan<double> Heights => _heights;

    public bool IsEmpty { get; private set; } = true;

    /// <summary>Goes up with every change, so that whoever draws the pile can tell.</summary>
    public int Version { get; private set; }

    /// <summary>The time of the <see cref="SnowField"/> up to which the pile has had its snow.</summary>
    public double GrownUntil { get; set; }

    /// <summary>The middle of a column, measured from the left end of the ledge.</summary>
    public double ColumnCenter(int column) => (column + 0.5) * Width / _heights.Length;

    /// <summary>Fits the pile to a ledge, keeping the shape of what lies there.</summary>
    public void Resize(double width, double depth)
    {
        if (width == Width && depth == Depth) return;

        var before = _heights;
        Width = width;
        Depth = depth;
        var count = width > 0 && depth > 0 ? (int)Math.Ceiling(width / ColumnWidth) : 0;
        _heights = new double[count];
        _limits = new double[count];
        for (var i = 0; i < count; i++)
        {
            var x = ColumnCenter(i);
            var end = Math.Min(1, Math.Min(x, width - x) / EndWidth);
            var lumps = 0.72 + 0.18 * Math.Sin(x * Math.Tau / 90 + _broad) + 0.1 * Math.Sin(x * Math.Tau / 31 + _fine);
            _limits[i] = depth * Math.Sqrt(end) * lumps;
            if (before.Length > 0) _heights[i] = Math.Min(_limits[i], before[i * before.Length / count]);
        }

        if (count == 0) IsEmpty = true;
        Version++;
    }

    /// <summary>
    /// Adds what has fallen since <see cref="GrownUntil"/>, however long that is. A pile that has no ledge yet keeps
    /// waiting for it.
    /// </summary>
    public bool GrowTo(double now)
    {
        if (_heights.Length == 0) return false;

        var seconds = now - GrownUntil;
        GrownUntil = now;
        return Grow(seconds);
    }

    /// <summary>Adds what falls in that time.</summary>
    /// <returns>Whether anything changed: a full pile does not.</returns>
    public bool Grow(double seconds)
    {
        if (seconds <= 0) return false;

        var changed = false;
        for (var i = 0; i < _heights.Length; i++)
        {
            if (_heights[i] >= _limits[i]) continue;

            var fallen = _limits[i] * seconds / FillSeconds * (0.5 + random.NextDouble());
            _heights[i] = Math.Min(_limits[i], _heights[i] + fallen);
            changed = true;
        }

        if (changed)
        {
            IsEmpty = false;
            Version++;
        }

        return changed;
    }

    public void Clear()
    {
        Array.Clear(_heights);
        IsEmpty = true;
        Version++;
    }
}