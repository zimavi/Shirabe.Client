namespace Shirabe.Client.Christmas;

/// <summary>One falling flake, in device-independent pixels.</summary>
/// <param name="Phase">Where the flake is in its side-to-side sway, in radians.</param>
public record struct Flake(double X, double Y, double Radius, double Speed, double Phase);

/// <summary>
/// The flakes falling over an area: bigger ones fall faster, all sway a little, and one that leaves the bottom starts
/// again at the top. Their number follows the size of the area. Only the motion; <see cref="SnowOverlay"/> draws it.
/// </summary>
public sealed class Snowfall(Random random)
{
    public const int MaxFlakes = 120;
    public const double MinRadius = 1;
    public const double MaxRadius = 2.8;

    private const double AreaPerFlake = 9000;
    private const double SwaySpeed = 12; // sideways, at the widest point of the sway
    private const double SwayRate = 1.3; // radians a second

    private readonly Flake[] _flakes = new Flake[MaxFlakes];
    private int _count;
    private double _width;
    private double _height;

    public ReadOnlySpan<Flake> Flakes => _flakes.AsSpan(0, _count);

    /// <summary>Takes away all flakes, so that the next ones drift in from above again.</summary>
    public void Clear() => _count = 0;

    public void Resize(double width, double height)
    {
        if (width == _width && height == _height && _count > 0) return;

        // Flakes keep their place across the width, so that a wider window is not bare on the right.
        if (_width > 0 && width > 0)
            for (var i = 0; i < _count; i++)
                _flakes[i].X *= width / _width;

        _width = width;
        _height = height;
        var wanted = width > 0 && height > 0 ? (int)Math.Min(MaxFlakes, width * height / AreaPerFlake) : 0;

        // The first flakes come in from above; ones added to a snowfall under way do too.
        for (var i = _count; i < wanted; i++) _flakes[i] = NewFlake(-random.NextDouble() * height);
        _count = wanted;
    }

    public void Step(double seconds)
    {
        for (var i = 0; i < _count; i++)
        {
            ref var flake = ref _flakes[i];
            flake.Phase = (flake.Phase + SwayRate * seconds) % Math.Tau;
            flake.X += Math.Sin(flake.Phase) * SwaySpeed * seconds;
            flake.Y += flake.Speed * seconds;

            if (flake.X < 0) flake.X += _width;
            else if (flake.X > _width) flake.X -= _width;

            if (flake.Y - flake.Radius > _height) flake = NewFlake(-MaxRadius);
        }
    }

    private Flake NewFlake(double y)
    {
        var size = random.NextDouble();
        return new Flake(
            random.NextDouble() * _width, y,
            MinRadius + size * (MaxRadius - MinRadius),
            18 + size * 30 + random.NextDouble() * 8,
            random.NextDouble() * Math.Tau);
    }
}