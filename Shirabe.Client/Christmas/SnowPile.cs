namespace Shirabe.Client.Christmas;

/// <summary>Snow that came off a ledge.</summary>
/// <param name="X">Where, from the left end of the ledge.</param>
/// <param name="Area">How much, in square pixels as seen.</param>
public readonly record struct Clump(double X, double Area);

/// <summary>
/// The snow lying on one ledge: the height of every few pixels of it. It grows towards a lumpy shape that thins out at
/// both ends, and stays there until it is shaken. Only the numbers; <see cref="SnowCap"/> draws it.
/// </summary>
public sealed class SnowPile(Random random)
{
    private const double ColumnWidth = 3;
    private const double EndWidth = 12; // over which the snow thins out, about the rounded corners
    private const double FillSeconds = 40; // from bare to full, on average

    // Shaken as hard as can be, nine tenths of the snow are gone in 0.4 seconds.
    private const double SpillRate = 5.8;
    private const int ClumpColumns = 8; // what falls off this stretch of the ledge comes down together
    private const double SmallestClump = 12; // square pixels; less waits for more
    private const double Dust = 0.05; // snow thinner than this is gone

    // Where the two waves that make the lumps start, so that no two ledges look the same.
    private readonly double _broad = random.NextDouble() * Math.Tau;
    private readonly double _fine = random.NextDouble() * Math.Tau;

    private double[] _heights = [];
    private double[] _limits = [];
    private double[] _loose = []; // area shaken loose in each stretch that has not come down yet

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
        _loose = new double[(count + ClumpColumns - 1) / ClumpColumns];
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

    /// <summary>Slides the snow along the ledge and lets some of it fall.</summary>
    /// <param name="strength">How hard the ledge is shaken, 0 to 1.</param>
    /// <param name="direction">Which way the snow slides: -1 left, 1 right, 0 neither.</param>
    /// <param name="fallen">Gets what comes off the ledge in this time.</param>
    /// <returns>Whether anything changed.</returns>
    public bool Shake(double strength, double direction, double seconds, ICollection<Clump> fallen)
    {
        if (IsEmpty || strength <= 0 || seconds <= 0) return false;

        var share = 1 - Math.Exp(-SpillRate * Math.Min(1, strength) * seconds);
        var column = Width / _heights.Length;
        Slide(share * Math.Clamp(direction, -1, 1), column);

        var left = false;
        for (var i = 0; i < _heights.Length; i++)
        {
            // Unevenly, so that the snow breaks up rather than sinks.
            var lost = _heights[i] * Math.Min(1, share * (0.5 + random.NextDouble()));
            if (_heights[i] - lost < Dust) lost = _heights[i];
            _heights[i] -= lost;
            _loose[i / ClumpColumns] += lost * column;
            left |= _heights[i] > 0;
        }

        for (var stretch = 0; stretch < _loose.Length; stretch++)
        {
            if (_loose[stretch] < SmallestClump) continue;

            var x = Math.Min(Width, (stretch + random.NextDouble()) * ClumpColumns * column);
            fallen.Add(new Clump(x, _loose[stretch]));
            _loose[stretch] = 0;
        }

        IsEmpty = !left;
        Version++;
        return true;
    }

    // Moves a share of every column into its neighbour; what passes an end, or finds no room, is loose.
    private void Slide(double share, double column)
    {
        if (share == 0) return;

        var step = Math.Sign(share);
        var moved = Math.Abs(share);
        var coming = 0.0;
        // Against the slide, so that each column is read before it is changed.
        var first = step > 0 ? 0 : _heights.Length - 1;
        for (var i = first; i >= 0 && i < _heights.Length; i += step)
        {
            var going = _heights[i] * moved;
            var height = _heights[i] - going + coming;
            _heights[i] = Math.Min(_limits[i], height);
            _loose[i / ClumpColumns] += (height - _heights[i]) * column;
            coming = going;
        }

        var last = step > 0 ? _loose.Length - 1 : 0;
        _loose[last] += coming * column;
    }

    public void Clear()
    {
        Array.Clear(_loose);
        Array.Clear(_heights);
        IsEmpty = true;
        Version++;
    }
}