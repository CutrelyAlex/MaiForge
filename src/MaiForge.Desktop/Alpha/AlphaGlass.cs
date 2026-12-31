// SPDX-License-Identifier: GPL-3.0-only
// MajdataViewAlpha v0.6.2 AlphaGlassMesh.Build and AlphaGlassMesh.shader.
// Both preview and export project the same seeded cells into a floating-point UV map.
using System.Numerics;
using SkiaSharp;

namespace MaiForge.Desktop;

internal static class AlphaGlass
{
    private sealed record Shard(Vector2 Center, Vector2[] Polygon, float Radius, float Seed);
    private static readonly Shard[] Cells = Build().OrderBy(shard => shard.Seed).ToArray();

    private const string Face = """
            uniform float2 dimensions;
            uniform float2 slope;
            uniform float shine;
            half4 main(float2 p) {
                float2 uv = p / dimensions;
                return half4(clamp(uv + slope, 0.0, 1.0), shine, 1.0);
            }
            """;
    private static readonly Lazy<SKRuntimeEffect> Shader = new(() =>
        SKRuntimeEffect.CreateShader(Face, out var message) ?? throw new InvalidOperationException(message));

    private static Shard[] Build()
    {
        var random = new System.Random(6173);
        float Next() => (float)random.NextDouble();
        var sites = new List<Vector2>();
        // Stress is dense near the impact and sparse outside. No grid or rings.
        for(var attempt=0; attempt<2000 && sites.Count<66; attempt++)
        {
            var angle=Next()*MathF.PI*2;
            var radius=MathF.Pow(Next(),.8f)*.78f;
            var point=new Vector2(MathF.Cos(angle),MathF.Sin(angle))*radius;
            if(MathF.Abs(point.X)>.5f || MathF.Abs(point.Y)>.5f) continue;
            var spacing=.022f+radius*.14f;
            if(sites.Exists(other=>(other-point).LengthSquared()<spacing*spacing)) continue;
            sites.Add(point);
        }
        var polygons = new List<List<Vector2>>();
        foreach(var site in sites)
        {
            var polygon=new List<Vector2>{new(-.5f,-.5f),new(.5f,-.5f),new(.5f,.5f),new(-.5f,.5f)};
            foreach(var other in sites)
            {
                if(other==site) continue;
                polygon=Cut(polygon,other-site,(other+site)*.5f);
            }
            if(polygon.Count>=3) polygons.Add(polygon);
        }
        List<Shard> result = [];
        foreach (var original in polygons)
        {
            var polygon = new List<Vector2>();
            for (var i=0; i<original.Count; i++)
            {
                var a=original[i]; var b=original[(i+1)%original.Count];
                polygon.Add(a);
                var reverse=a.X>b.X || a.X==b.X && a.Y>b.Y;
                var first=reverse?b:a; var second=reverse?a:b;
                var direction=second-first; var length=direction.Length();
                var divisions=Math.Clamp((int)MathF.Ceiling(length/.04f),1,6);
                if (MathF.Abs(a.X)==.5f && a.X==b.X || MathF.Abs(a.Y)==.5f && a.Y==b.Y) divisions=1;
                var normal=new Vector2(-direction.Y,direction.X)/length;
                var key= new Vector2(MathF.Round((first.X+second.X)*10000),MathF.Round((first.Y+second.Y)*10000));
                var seed=key.X*.173f+key.Y*.317f;
                for(var part=1;part<divisions;part++)
                {
                    var t=(float)part/divisions;
                    var sharedT=reverse?1-t:t;
                    var chip=MathF.Sin(seed+sharedT*37)*MathF.Sin(sharedT*MathF.PI)*MathF.Min(.003f,length*.035f);
                    polygon.Add(Vector2.Lerp(a,b,t)+normal*chip);
                }
            }
            var center = Vector2.Zero;
            foreach (var point in polygon) center += point;
            center /= polygon.Count;
            var area = 0f;
            for (var i = 0; i < polygon.Count; i++)
                area += Cross(polygon[i] - center, polygon[(i+1) % polygon.Count] - center) * .5f;
            var radius = MathF.Sqrt(area);
            result.Add(new(center, [.. polygon], radius, Next()));
        }
        return [.. result];
    }

    public static SKBitmap Map(int width, int height, float strength, float phase)
    {
        var map = new SKBitmap(new SKImageInfo(width, height, SKColorType.RgbaF16, SKAlphaType.Premul));
        try
        {
            using var c = new SKCanvas(map);
            Draw(c, width, height, strength, phase);
            return map;
        }
        catch { map.Dispose(); throw; }
    }

    internal static void Draw(SKCanvas c, int width, int height, float strength, float phase)
    {
        using var paint = new SKPaint { BlendMode = SKBlendMode.Src };
        c.Clear(SKColors.Transparent);
        float aspect = (float)width / height;
        float scatter = Math.Clamp((strength - .3f) / .7f, 0, 1);
        static float Frac(float x) => x - MathF.Floor(x);
        var effect = Shader.Value;
        foreach (var shard in Cells)
        {
            var center = shard.Center * new Vector2(aspect, 1);
            float seed = shard.Seed;
            float since = Math.Max(0, phase - .13f - center.Length() * .26f);
            float kick = 1 - MathF.Pow(2, -since * 44), drift = Math.Min(1, since);
            float motion = scatter * (kick * .72f + drift * .28f);
            float impulse = float.Lerp(.075f, .032f, Math.Min(1, shard.Radius * 7)) * float.Lerp(.76f, 1.27f, seed);
            float travel = scatter * (impulse * kick + drift * .07f) * float.Lerp(.55f, 2.1f, scatter);
            float lift = scatter * (kick * float.Lerp(.035f, .135f, seed) + drift * .035f);
            var direction = Vector2.Normalize(Vector2.Normalize(center) +
                (new Vector2(Frac(seed * 7.1f), Frac(seed * 19.3f)) - new Vector2(.5f)) * .48f);
            var axis = Vector2.Normalize(new Vector2(-direction.Y, direction.X) +
                (new Vector2(Frac(seed * 23.7f), Frac(seed * 3.17f)) - new Vector2(.5f)) * .70f);
            var turn = Quaternion.CreateFromAxisAngle(new(axis, 0), motion * float.Lerp(-.55f, .60f, Frac(seed * 11.7f)));
            var points = new SKPoint[shard.Polygon.Length + 2];
            var tex = new SKPoint[points.Length];
            for (int i = 0; i < points.Length; ++i)
            {
                var pos = i == 0 ? shard.Center : shard.Polygon[(i - 1) % shard.Polygon.Length];
                var local = Vector3.Transform(new Vector3((pos - shard.Center) * new Vector2(aspect, 1), 0), turn);
                var at = (new Vector2(local.X, local.Y) + center + direction * travel) / (1 - (local.Z + lift) * .76f);
                points[i] = new((.5f + at.X / aspect) * width, (.5f - at.Y) * height);
                tex[i] = new((pos.X + .5f) * width, (pos.Y + .5f) * height);
            }
            float crack = Math.Clamp((phase * 3.6f - center.Length()) / .025f, 0, 1) * Math.Min(strength * 5, 1);
            float bend = float.Lerp(.025f, .16f, seed) * crack * (.012f + .040f * Math.Min(1, shard.Radius / .14f));
            var uniforms = new SKRuntimeEffectUniforms(effect)
            {
                ["dimensions"] = new float[] { width, height },
                ["slope"] = new float[] { -MathF.Sin(seed * 51) * bend / aspect, -MathF.Cos(seed * 37) * bend },
                ["shine"] = crack * .04f + motion * .08f
            };
            using var shader = effect.ToShader(uniforms);
            paint.Shader = shader;
            paint.Style = SKPaintStyle.Fill;
            c.DrawVertices(SKVertexMode.TriangleFan, points, tex, null, SKBlendMode.Modulate, null, paint);
            if (crack <= 0) continue;
            paint.Shader = null;
            paint.Style = SKPaintStyle.Stroke;
            paint.StrokeWidth = (.65f + seed * 1.6f) * crack;
            paint.Color = new SKColor((byte)(255 * (.5f + shard.Center.X)), (byte)(255 * (.5f + shard.Center.Y)), (byte)(130 * crack));
            using var path = new SKPath();
            path.AddPoly(points[1..], true);
            c.DrawPath(path, paint);
            paint.Color = SKColors.White;
        }
    }

    static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    static List<Vector2> Cut(List<Vector2> polygon, Vector2 normal, Vector2 midpoint)
    {
        var result = new List<Vector2>(polygon.Count + 1);
        if (polygon.Count == 0) return result;
        var previous = polygon[^1];
        var previousDistance = Vector2.Dot(previous-midpoint, normal);
        foreach (var next in polygon)
        {
            var distance = Vector2.Dot(next-midpoint, normal);
            if ((previousDistance <= 0f) != (distance <= 0f))
                result.Add(Vector2.Lerp(previous,next,previousDistance/(previousDistance-distance)));
            if (distance <= 0f) result.Add(next);
            previous = next;
            previousDistance = distance;
        }
        return result;
    }
}
