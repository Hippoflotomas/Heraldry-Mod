using System;
using System.IO;
using System.Linq;
using UnityEngine;
using ValheimHeraldryMod.Heraldry;

namespace ValheimHeraldryMod.UI
{
    /// <summary>
    ///     The small icons on the Load window's tiles (2026-12-14). Hippo draws the bin and the star: put them at
    ///     <c>Art/UI/Bin.png</c> and <c>Art/UI/Star.png</c> (square, 64x64, transparent background; the csproj embeds
    ///     them when they exist). Until then these are drawn here. The guild-arms marker is the mod's own icon in gold,
    ///     and the missing-charge mark is always drawn here.
    /// </summary>
    internal static class UiIcons
    {
        private const int Size = 64;
        private static Sprite bin, star, guild, warning;

        public static Sprite Bin => bin != null ? bin : bin = FromResource("UI.Bin.png") ?? Make(DrawBin);
        public static Sprite Star => star != null ? star : star = FromResource("UI.Star.png") ?? Make(DrawStar);
        public static Sprite Guild => guild != null ? guild : guild = GoldModIcon() ?? Make(DrawStar);
        public static Sprite Warning => warning != null ? warning : warning = Make(DrawWarning);

        // ------------------------------------------------------------------ from the dll

        /// <summary>An embedded PNG (logical name ending in <paramref name="suffix"/>) scaled to 64x64; null if absent.</summary>
        private static Sprite FromResource(string suffix, Func<Color32, Color32> recolour = null)
        {
            try
            {
                var assembly = typeof(UiIcons).Assembly;
                string res = assembly.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
                if (res == null) return null;
                byte[] bytes;
                using (var stream = assembly.GetManifestResourceStream(res))
                using (var memory = new MemoryStream())
                {
                    stream.CopyTo(memory);
                    bytes = memory.ToArray();
                }
                var src = MiniPng.Decode(bytes, 1024, out int w, out int h); // rows top to bottom
                var px = BoxFilter(src, w, h, Size);
                if (recolour != null)
                    for (int i = 0; i < px.Length; i++) px[i] = recolour(px[i]);
                return ToSprite(px, suffix);
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[Heraldry] Couldn't read the icon {suffix}: {ex.Message}");
                return null;
            }
        }

        /// <summary>The mod's icon in gold: its brightness on a gold ramp, its own transparency kept.</summary>
        private static Sprite GoldModIcon() => FromResource("ModIcon.png", c =>
        {
            float l = (0.3f * c.r + 0.59f * c.g + 0.11f * c.b) / 255f;
            l = 0.35f + 0.65f * l; // keep dark parts gold, not black
            return new Color32((byte)(255 * l), (byte)(200 * l), (byte)(70 * l), c.a);
        });

        /// <summary>Box filter to size x size (premultiplied), flipped to rows bottom to top for a Texture2D.</summary>
        private static Color32[] BoxFilter(Rgba[] src, int w, int h, int size)
        {
            var dst = new Color32[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                int x0 = x * w / size, x1 = Math.Max(x0 + 1, (x + 1) * w / size);
                int y0 = y * h / size, y1 = Math.Max(y0 + 1, (y + 1) * h / size);
                float r = 0, g = 0, b = 0, a = 0; int n = 0;
                for (int sy = y0; sy < y1; sy++)
                for (int sx = x0; sx < x1; sx++)
                {
                    var p = src[sy * w + sx];
                    float pa = p.A / 255f;
                    r += p.R * pa; g += p.G * pa; b += p.B * pa; a += pa; n++;
                }
                dst[(size - 1 - y) * size + x] = a > 0
                    ? new Color32((byte)(r / a), (byte)(g / a), (byte)(b / a), (byte)(a / n * 255f))
                    : new Color32(0, 0, 0, 0);
            }
            return dst;
        }

        private static Sprite ToSprite(Color32[] px, string name)
        {
            var tex = new Texture2D(Size, Size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "Heraldry_" + name };
            tex.SetPixels32(px);
            tex.Apply(false, true);
            UnityEngine.Object.DontDestroyOnLoad(tex);
            var sprite = Sprite.Create(tex, new Rect(0, 0, Size, Size), new Vector2(0.5f, 0.5f), 100f);
            sprite.name = "Heraldry_" + name;
            return sprite;
        }

        // ------------------------------------------------------------------ stand-ins, drawn here

        /// <summary>
        ///     Draws with 4x4 supersampling: <paramref name="paint"/> gets a point in 0..1 (y down) and returns its colour
        ///     (alpha 0 = nothing there).
        /// </summary>
        private static Sprite Make(Func<float, float, Color> paint)
        {
            var px = new Color32[Size * Size];
            for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                float r = 0, g = 0, b = 0, a = 0;
                for (int sy = 0; sy < 4; sy++)
                for (int sx = 0; sx < 4; sx++)
                {
                    var c = paint((x + (sx + 0.5f) / 4f) / Size, (y + (sy + 0.5f) / 4f) / Size);
                    r += c.r * c.a; g += c.g * c.a; b += c.b * c.a; a += c.a;
                }
                px[(Size - 1 - y) * Size + x] = a > 0 ? (Color32)new Color(r / a, g / a, b / a, a / 16f) : new Color32(0, 0, 0, 0);
            }
            return ToSprite(px, paint.Method.Name);
        }

        private static readonly Color Clear = new Color(0, 0, 0, 0);
        private static readonly Color Outline = new Color(0.08f, 0.05f, 0.03f, 1f);

        /// <summary>A five-pointed star: gold with a dark rim.</summary>
        private static Color DrawStar(float u, float v)
        {
            float d = StarDistance(u - 0.5f, v - 0.53f);
            if (d > 0.46f) return Clear;
            return d > 0.38f ? Outline : new Color(1f, 0.80f, 0.25f, 1f);
        }

        /// <summary>A star's "radius" at this point: 1 on the outline of a star of outer radius 1 (scaled to 0.5).</summary>
        private static float StarDistance(float x, float y)
        {
            float angle = Mathf.Atan2(x, -y); // 0 = straight up
            float r = Mathf.Sqrt(x * x + y * y);
            // Distance of the outline from the centre at this angle: between the points' radius and the notches'
            float sector = Mathf.PI * 2f / 5f;
            float a = Mathf.Repeat(angle + sector / 2f, sector) - sector / 2f; // -36..36 degrees, 0 at a point
            const float outer = 0.5f, inner = 0.2f;
            // The edge from a point (angle 0, outer) to a notch (angle 36, inner), in polar form
            float px = 0f, py = outer;
            float nx = inner * Mathf.Sin(sector / 2f), ny = inner * Mathf.Cos(sector / 2f);
            float dirx = Mathf.Sin(Mathf.Abs(a)), diry = Mathf.Cos(Mathf.Abs(a));
            // Ray from the centre along dir meets the edge p→n at t: solve t·dir = p + s·(n − p)
            float ex = nx - px, ey = ny - py;
            float det = dirx * -ey - diry * -ex;
            float t = (px * -ey - py * -ex) / det;
            return r / t * 0.5f;
        }

        /// <summary>A red bin: lid with a handle, tapered body with three slots, all with a dark rim.</summary>
        private static Color DrawBin(float u, float v)
        {
            var red = new Color(0.86f, 0.18f, 0.14f, 1f);
            bool InLid(float m) => v >= 0.20f - m && v <= 0.29f + m && u >= 0.16f - m && u <= 0.84f + m;
            bool InHandle(float m) => v >= 0.11f - m && v <= 0.20f + m && u >= 0.38f - m && u <= 0.62f + m;
            bool InBody(float m)
            {
                if (v < 0.33f - m || v > 0.90f + m) return false;
                float half = Mathf.Lerp(0.29f, 0.23f, (v - 0.33f) / 0.57f) + m; // narrower at the bottom
                return Mathf.Abs(u - 0.5f) <= half;
            }
            const float rim = 0.05f;
            bool solid = InLid(0) || InHandle(0) || InBody(0);
            if (solid)
            {
                bool slot = v > 0.42f && v < 0.82f && (Mathf.Abs(u - 0.38f) < 0.03f || Mathf.Abs(u - 0.5f) < 0.03f || Mathf.Abs(u - 0.62f) < 0.03f);
                bool hole = InHandle(0) && !InLid(0) && v > 0.15f && u > 0.44f && u < 0.56f;
                if (hole) return Clear;
                return slot ? Outline : red;
            }
            return InLid(rim) || InHandle(rim) || InBody(rim) ? Outline : Clear;
        }

        /// <summary>A yellow warning triangle with a dark "!".</summary>
        private static Color DrawWarning(float u, float v)
        {
            // Triangle: apex (0.5, 0.08), base from (0.06, 0.9) to (0.94, 0.9)
            float Edge(float m)
            {
                if (v > 0.9f + m) return -1f;
                float half = (v - 0.08f) / 0.82f * 0.44f + m * 1.2f;
                return half - Mathf.Abs(u - 0.5f);
            }
            if (Edge(0.05f) < 0) return Clear;
            if (Edge(0f) < 0) return Outline;
            bool bar = Mathf.Abs(u - 0.5f) < 0.055f && v > 0.34f && v < 0.66f;
            bool dot = (u - 0.5f) * (u - 0.5f) + (v - 0.77f) * (v - 0.77f) < 0.06f * 0.06f;
            return bar || dot ? Outline : new Color(1f, 0.80f, 0.20f, 1f);
        }
    }
}
