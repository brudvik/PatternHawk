namespace PatternHawk.Desktop.Scene;

/// <summary>
/// SkSL sources of the shader effects. Each defines <c>float3 fx(float2 p)</c>, the colour at pixel <c>p</c>, and
/// gets <c>res</c> (pixels), <c>t</c> (seconds), <c>travel</c> (distance covered at a speed the bass nudges,
/// summed frame by frame), <c>bass</c> and <c>kick</c> (0–1), the palette <c>c0</c>–<c>c3</c> and the helpers in
/// <see cref="Prelude"/>. <see cref="Postlude"/> samples <c>fx</c> one, two or four times per pixel (<c>aa</c>),
/// which smooths the hard edges, and dithers the result so gradients do not band.
/// </summary>
/// <remarks>Never multiply <c>t</c> by <c>bass</c>: a change in the bass would then jump everything. Use <c>travel</c>.</remarks>
internal static class Shaders
{
    public const string Prelude = """
        uniform float2 res;
        uniform float t;
        uniform float travel;
        uniform float bass;
        uniform float kick;
        uniform float aa;
        uniform float3 c0;
        uniform float3 c1;
        uniform float3 c2;
        uniform float3 c3;

        float3 pal(float v) {
            v = fract(v);
            if (v < 0.25) return mix(c0, c1, v * 4.0);
            if (v < 0.5) return mix(c1, c2, (v - 0.25) * 4.0);
            if (v < 0.75) return mix(c2, c3, (v - 0.5) * 4.0);
            return mix(c3, c0, (v - 0.75) * 4.0);
        }

        float hash(float2 p) {
            return fract(sin(dot(p, float2(127.1, 311.7))) * 43758.5453);
        }

        float noise(float2 p) {
            float2 i = floor(p);
            float2 f = fract(p);
            f = f * f * (3.0 - 2.0 * f);
            return mix(mix(hash(i), hash(i + float2(1.0, 0.0)), f.x),
                       mix(hash(i + float2(0.0, 1.0)), hash(i + float2(1.0, 1.0)), f.x), f.y);
        }

        """;

    public const string Postlude = """

        half4 main(float2 p) {
            float3 c;
            if (aa > 3.0) {
                c = (fx(p + float2(-0.125, -0.375)) + fx(p + float2(0.375, -0.125))
                   + fx(p + float2(0.125, 0.375)) + fx(p + float2(-0.375, 0.125))) * 0.25;
            } else if (aa > 1.5) {
                c = (fx(p + float2(-0.25, -0.25)) + fx(p + float2(0.25, 0.25))) * 0.5;
            } else {
                c = fx(p);
            }
            c += (hash(p + fract(t * 7.0)) - 0.5) / 255.0;
            return half4(half3(clamp(c, 0.0, 1.0)), 1.0);
        }
        """;

    /// <summary>The classic: four sine waves summed and run through the palette, with a soft sheen.</summary>
    public const string Plasma = """
        float3 fx(float2 p) {
            float2 uv = p / res.y * 5.0;
            float tt = t * 0.8;
            float v = sin(uv.x + tt)
                    + sin(uv.y * 1.3 - tt * 1.2)
                    + sin((uv.x + uv.y) * 0.7 + tt * 0.8)
                    + sin(length(uv - float2(2.5 + sin(tt * 0.7) * 2.5, 2.5 + cos(tt * 0.5) * 2.5)) * 2.0 - tt * 1.6);
            float3 c = pal(v * 0.125 + t * 0.04);
            c += float3(1.0) * pow(0.5 + 0.5 * sin(v * 3.1415927 + t), 12.0) * 0.08;
            return c * (0.85 + kick * 0.15);
        }
        """;

    /// <summary>A calm flight down a gently curving tunnel of bevelled tiles, fading into fog.</summary>
    public const string Tunnel = """
        float3 fx(float2 p) {
            float2 uv = (p - 0.5 * res) / res.y;
            uv += float2(sin(t * 0.31) * 0.1, cos(t * 0.23) * 0.07);
            float r = max(length(uv), 0.0001);
            float a = atan(uv.y, uv.x) / 6.2831853;
            float2 g = float2((0.3 / r + travel * 1.4) * 1.5, a * 6.0 + t * 0.04);
            float2 f = fract(g) - 0.5;
            float chk = mod(floor(g.x) + floor(g.y), 2.0);
            float edge = max(abs(f.x), abs(f.y));
            float groove = smoothstep(0.5, 0.4, edge);
            float3 c = pal(floor(g.x) * 0.035 + 0.35) * (0.5 + 0.25 * chk) * (0.3 + 0.7 * groove);
            c += c3 * pow(max(0.0, 0.5 - f.x - f.y), 3.0) * 0.25 * groove;
            float fog = smoothstep(0.0, 0.5, r);
            return c * fog * (0.9 + kick * 0.12) + c2 * 0.06 * (1.0 - fog);
        }
        """;

    /// <summary>The Amiga twister: a square column twisting as it turns, four lit faces with a polished shine.</summary>
    public const string Twister = """
        float3 fx(float2 p) {
            float2 uv = (p - 0.5 * res) / res.y;
            float ang = uv.y * 2.4 * sin(t * 0.37) + t * 0.9;
            float w = 0.2 + bass * 0.03;
            float x = uv.x + sin(uv.y * 3.0 + t * 0.8) * 0.12;
            float3 c = mix(c0, mix(c0, c1, 0.3), p.y / res.y) + c1 * 0.18 * exp(-abs(x) * 5.0);
            for (int i = 0; i < 4; i++) {
                float a0 = ang + float(i) * 1.5707963;
                float x1 = sin(a0) * w;
                float x2 = sin(a0 + 1.5707963) * w;
                if (x2 > x1 && x >= x1 && x < x2) {
                    float shade = (x2 - x1) / (w * 1.4142);
                    float across = (x - x1) / (x2 - x1);
                    float stripe = 0.9 + 0.1 * sin(uv.y * 80.0);
                    c = pal(float(i) * 0.25 + 0.12) * (0.25 + 0.75 * shade) * stripe;
                    c += float3(1.0) * pow(shade, 6.0) * pow(1.0 - abs(across - 0.35) * 2.0, 4.0) * 0.35;
                }
            }
            return c;
        }
        """;

    /// <summary>A rotating, zooming plane of tiles with a glossy dot in each, like an endless pattern grid.</summary>
    public const string Rotozoom = """
        float3 fx(float2 p) {
            float2 uv = (p - 0.5 * res) / res.y;
            float a = t * 0.35;
            float s = sin(a);
            float co = cos(a);
            float zoom = 3.0 + 2.0 * sin(t * 0.27);
            float pw = zoom / res.y;
            float2 q = float2(uv.x * co - uv.y * s, uv.x * s + uv.y * co) * zoom + float2(t * 0.7, t * 0.3);
            float2 f = fract(q) - 0.5;
            float2 i = floor(q);
            float chk = mod(i.x + i.y, 2.0);
            float3 c = mix(c0, mix(c0, c1, 0.35), chk);
            c *= 0.75 + 0.25 * smoothstep(0.5, 0.45, max(abs(f.x), abs(f.y)));
            float radius = 0.2 + bass * 0.03;
            float d = 1.0 - smoothstep(radius - pw, radius + pw, length(f));
            float3 dot3 = mix(c2, c3, chk) * (0.75 + 0.5 * smoothstep(radius, 0.0, length(f + float2(0.06, 0.06))));
            c = mix(c, dot3, d);
            return c + c3 * 0.1 * kick;
        }
        """;

    /// <summary>Two sets of rings drifting over each other: the moiré of the early PC demos.</summary>
    public const string Interference = """
        float3 fx(float2 p) {
            float2 uv = (p - 0.5 * res) / res.y;
            float2 p1 = float2(sin(t * 0.5) * 0.45, cos(t * 0.37) * 0.28);
            float2 p2 = float2(cos(t * 0.41) * 0.45, sin(t * 0.53) * 0.28);
            float r1 = length(uv - p1) * 22.0;
            float r2 = length(uv - p2) * 22.0;
            float w = 22.0 / res.y * 1.2;
            float v = smoothstep(-w, w, sin(r1) * sin(r2));
            float3 ring = pal(floor(r1 / 3.1415927) * 0.06 + t * 0.03 + 0.35);
            float3 c = mix(mix(c0, c1, 0.35), ring, v);
            return c * (0.92 + kick * 0.1);
        }
        """;

    /// <summary>Six blobs of glossy goo melting into each other, lit from above left.</summary>
    public const string Metaballs = """
        float3 fx(float2 p) {
            float2 uv = (p - 0.5 * res) / res.y;
            float s = 0.0;
            float2 g = float2(0.0);
            for (int i = 0; i < 6; i++) {
                float fi = float(i);
                float2 ctr = float2(sin(t * (0.43 + fi * 0.11) + fi * 1.3) * 0.62, cos(t * (0.37 + fi * 0.09) + fi * 2.1) * 0.34);
                float2 d = uv - ctr;
                float q = dot(d, d) + 0.0001;
                float k = 0.012 + bass * 0.002;
                s += k / q;
                g += -2.0 * k * d / (q * q);
            }
            float3 n = normalize(float3(-g * 0.03, 1.0));
            float3 l = normalize(float3(-0.45, -0.55, 0.7));
            float diff = clamp(dot(n, l), 0.0, 1.0);
            float spec = pow(clamp(dot(reflect(float3(0.0, 0.0, -1.0), n), l), 0.0, 1.0), 28.0);
            float body = smoothstep(0.96, 1.12, s);
            float3 bg = c0 + c2 * min(s * 0.05, 0.25);
            float3 col = pal(0.45 + t * 0.02 + min(s, 8.0) * 0.01) * (0.3 + 0.8 * diff) + float3(spec * 0.85);
            return mix(bg, col, body);
        }
        """;

    /// <summary>Amiga copper bars swinging up and down, shaded like polished metal.</summary>
    public const string Copper = """
        float3 fx(float2 p) {
            float2 uv = p / res;
            float3 c = mix(c0 * 0.5, mix(c0, c1, 0.25), uv.y);
            for (int i = 0; i < 7; i++) {
                float fi = float(i);
                float y = 0.5 + 0.36 * sin(t * 1.1 + fi * 0.62) * (0.8 + 0.2 * sin(t * 0.3));
                float w = 0.035 + bass * 0.012;
                float d = abs(uv.y - y) / w;
                float cover = smoothstep(1.0, 1.0 - 2.0 / (w * res.y), d);
                float sh = max(0.0, 1.0 - d * d);
                float3 bar = pal(fi / 7.0 + t * 0.03) * sh + float3(1.0) * pow(sh, 10.0) * 0.6;
                c = mix(c, bar, cover);
            }
            return c * (0.92 + kick * 0.12);
        }
        """;

    /// <summary>The fire effect: flames rising from the bottom, burning hotter on the beat.</summary>
    public const string Fire = """
        float3 fx(float2 p) {
            float2 uv = p / res;
            float2 q = float2(uv.x * res.x / res.y * 5.0, uv.y * 4.0 + t * 1.6);
            float n = noise(q) * 0.5 + noise(q * 2.0 + float2(t * 0.3, 0.0)) * 0.27
                    + noise(q * 4.0 - float2(0.0, t)) * 0.15 + noise(q * 8.0) * 0.08;
            float heat = n * pow(uv.y, 1.6) * (1.55 + kick * 0.2);
            float3 c = c0 * 0.5;
            c = mix(c, c1 * 0.8, smoothstep(0.18, 0.38, heat));
            c = mix(c, c3, smoothstep(0.38, 0.62, heat));
            return mix(c, mix(c3, float3(1.0), 0.75), smoothstep(0.7, 0.95, heat));
        }
        """;

    /// <summary>A mirror kaleidoscope with eight segments turning slowly over a plasma.</summary>
    public const string Kaleidoscope = """
        float3 fx(float2 p) {
            float2 uv = (p - 0.5 * res) / res.y;
            float r = length(uv);
            float seg = 6.2831853 / 8.0;
            float a = mod(atan(uv.y, uv.x) + t * 0.15, seg);
            a = abs(a - seg * 0.5);
            float2 k = float2(cos(a), sin(a)) * r;
            float v = sin(k.x * 11.0 + t * 0.9) + sin(k.y * 13.0 - t * 1.1) + sin(r * 16.0 - t * 1.4);
            float3 c = pal(v * 0.14 + t * 0.03) * (0.25 + smoothstep(1.1, 0.0, r));
            return c * (0.9 + kick * 0.12);
        }
        """;

    /// <summary>
    /// Liquid chrome: five drops of mirror metal melting together and apart, ray marched, reflecting a sky made of
    /// the palette with a bright horizon.
    /// </summary>
    public const string LiquidChrome = """
        float smin(float a, float b, float k) {
            float h = clamp(0.5 + 0.5 * (b - a) / k, 0.0, 1.0);
            return mix(b, a, h) - k * h * (1.0 - h);
        }

        float scene(float3 q) {
            float d = 100.0;
            for (int i = 0; i < 5; i++) {
                float fi = float(i);
                float3 ctr = float3(sin(t * 0.47 + fi * 1.7) * 1.15, cos(t * 0.39 + fi * 2.3) * 0.62, sin(t * 0.31 + fi * 0.9) * 0.6);
                d = smin(d, length(q - ctr) - (0.48 + 0.08 * sin(fi * 2.0 + t * 0.8)) - bass * 0.04, 0.55);
            }
            return d;
        }

        float3 sky(float3 dir) {
            float y = dir.y;
            float3 c = mix(c0, c1, smoothstep(-0.6, 0.0, -y));
            c = mix(c, c2, smoothstep(0.0, 0.7, -y) * 0.6);
            c += c3 * smoothstep(0.08, 0.0, abs(y + 0.05)) * 0.9;
            c += float3(1.0) * pow(max(0.0, dot(dir, normalize(float3(0.6, -0.7, -0.4)))), 60.0);
            c += c2 * smoothstep(0.985, 1.0, sin(dir.x * 9.0 + t * 0.3)) * smoothstep(0.0, -0.4, y) * 0.4;
            return c;
        }

        float3 fx(float2 p) {
            float2 uv = (p - 0.5 * res) / res.y;
            float3 ro = float3(0.0, 0.0, -4.0);
            float3 rd = normalize(float3(uv, 1.5));
            float dist = 0.0;
            float hit = 0.0;
            for (int i = 0; i < 48; i++) {
                float d = scene(ro + rd * dist);
                if (d < 0.002) { hit = 1.0; break; }
                dist += d;
                if (dist > 9.0) break;
            }
            float3 bg = mix(c0, c1, 0.25) * (1.0 - length(uv) * 0.6);
            if (hit < 0.5) return bg;
            float3 q = ro + rd * dist;
            float2 e = float2(0.002, -0.002);
            float3 n = normalize(e.xyy * scene(q + e.xyy) + e.yyx * scene(q + e.yyx) + e.yxy * scene(q + e.yxy) + e.xxx * scene(q + e.xxx));
            float3 r = reflect(rd, n);
            float fres = pow(1.0 - max(0.0, dot(-rd, n)), 3.0);
            float3 c = sky(r) * (0.55 + 0.45 * fres) + c3 * fres * 0.25;
            return c * (0.95 + kick * 0.1);
        }
        """;

    /// <summary>For effects that are smooth already (or too big to sample more than once): one sample per pixel.</summary>
    public const string SinglePostlude = """

        half4 main(float2 p) {
            float3 c = fx(p) + (hash(p + fract(t * 7.0)) - 0.5) / 255.0;
            return half4(half3(clamp(c, 0.0, 1.0)), 1.0);
        }
        """;

    /// <summary>The full source of a shader effect, with the shared uniforms, helpers and the sampling main.</summary>
    public static string Build(string effect, bool multisample = true) => Prelude + effect + (multisample ? Postlude : SinglePostlude);
}
