using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;

using SkiaSharp;

namespace Shirabe.Client.Immersive;

/// <summary>The shader that makes a softened cover flow like a liquid over the window.</summary>
internal static class FluidBackdrop
{
    // The picture is smooth, so a small one stretched looks the same and is cheap, also without a graphics card.
    private const int Width = 320;

    private const string Sksl = """
        uniform shader cover;
        uniform float2 size;
        uniform float2 image;
        uniform float time;

        float2 flow(float2 p, float t) {
            p += 0.35 * float2(sin(p.y * 2.3 + t * 0.31), sin(p.x * 1.9 - t * 0.27));
            p += 0.20 * float2(sin(p.y * 4.1 - t * 0.43 + 1.7), sin(p.x * 3.7 + t * 0.37 + 4.2));
            p += 0.10 * float2(sin((p.x + p.y) * 5.3 + t * 0.53), sin((p.x - p.y) * 4.7 - t * 0.47));
            return p;
        }

        half4 main(float2 at) {
            float2 p = (at - size * 0.5) / max(size.x, size.y);
            float turn = time * 0.03;
            p = float2x2(cos(turn), sin(turn), -sin(turn), cos(turn)) * p;
            float2 q = flow(p * 2.0, time);
            return cover.eval((q * 0.3 + 0.5) * image);
        }
        """;

    private static SKRuntimeEffect? _effect;

    /// <exception cref="InvalidOperationException">The shader does not compile.</exception>
    private static SKRuntimeEffect Effect =>
        _effect ??= SKRuntimeEffect.CreateShader(Sksl, out var errors) ?? throw new InvalidOperationException(errors);

    public static ICustomDrawOperation Operation(Rect bounds, SKImage cover, double time, double opacity) =>
        new Draw(bounds, cover, time, opacity);

    /// <summary>Fills a rectangle of the given size, from the origin, with the cover as it flows at that time.</summary>
    public static void Paint(SKCanvas canvas, GRContext? gpu, SKImage cover, float width, float height, double time,
        double opacity)
    {
        if (width < 1 || height < 1) return;

        var info = new SKImageInfo(Width, Math.Max(1, (int)(Width * height / width)));
        using var small = gpu is null ? SKSurface.Create(info) : SKSurface.Create(gpu, true, info);
        if (small is null) return;

        var sampling = new SKSamplingOptions(SKFilterMode.Linear);
        using var picture = cover.ToShader(SKShaderTileMode.Mirror, SKShaderTileMode.Mirror, sampling);
        using var uniforms = new SKRuntimeEffectUniforms(Effect)
        {
            ["size"] = new[] { (float)info.Width, info.Height },
            ["image"] = new[] { (float)cover.Width, cover.Height },
            ["time"] = (float)time,
        };
        using var children = new SKRuntimeEffectChildren(Effect) { ["cover"] = picture };
        using var shader = Effect.ToShader(uniforms, children);
        using var fill = new SKPaint { Shader = shader };
        small.Canvas.DrawRect(0, 0, info.Width, info.Height, fill);

        using var drawn = small.Snapshot();
        using var faded = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Round(Math.Clamp(opacity, 0, 1) * 255)) };
        canvas.DrawImage(drawn, new SKRect(0, 0, width, height), sampling, faded);
    }

    private sealed class Draw(Rect bounds, SKImage cover, double time, double opacity) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } skia) return;

            using var lease = skia.Lease();
            Paint(lease.SkCanvas, lease.GrContext, cover, (float)bounds.Width, (float)bounds.Height, time,
                opacity * lease.CurrentOpacity);
        }

        public bool HitTest(Point p) => false;

        public bool Equals(ICustomDrawOperation? other) => false; // it moves: drawn anew every frame

        public void Dispose()
        {
        }
    }
}