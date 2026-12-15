using System;
using System.IO;
using System.Linq;
using UnityEngine;
using ValheimHeraldryMod.Heraldry;

namespace ValheimHeraldryMod.UI
{
    /// <summary>
    ///     The small icons on the Load window's tiles (2026-12-14) and the radial menu's Heraldry page (2026-12-15).
    ///     Hippo draws them: put them in <c>Art/UI/</c> as square PNGs with a transparent background (64x64 is plenty;
    ///     the csproj embeds whichever exist): <c>Bin.png</c>, <c>Star.png</c>, and for the radial <c>RadialHeraldry.png</c>,
    ///     <c>RadialGet.png</c>, <c>RadialGetAll.png</c>, <c>RadialBlock.png</c>, <c>RadialUnblock.png</c>,
    ///     <c>RadialSave.png</c> (white on transparent, like the game's own radial icons). Until then these are drawn
    ///     here; the Heraldry entry falls back to the mod's icon. The guild-arms marker is the mod's own icon in gold,
    ///     and the missing-charge mark is always drawn here.
    /// </summary>
    internal static class UiIcons
    {
        private const int Size = 64;
        private static Sprite bin, star, guild, warning;

        public static Sprite Bin => bin != null ? bin : bin = ToSprite(FromResource("UI.Bin.png") ?? Make(DrawBin), "Bin");
        public static Sprite Star => star != null ? star : star = ToSprite(FromResource("UI.Star.png") ?? Make(DrawStar), "Star");
        public static Sprite Guild => guild != null ? guild : guild = ToSprite(GoldModIcon() ?? Make(DrawStar), "Guild");
        public static Sprite Warning => warning != null ? warning : warning = ToSprite(Make(DrawWarning), "Warning");

        // ------------------------------------------------------------------ the radial menu's Heraldry page

        public enum RadialIcon { Heraldry, Get, GetAll, Block, Unblock, Save }

        private static readonly System.Collections.Generic.Dictionary<RadialIcon, Sprite[]> radial = new System.Collections.Generic.Dictionary<RadialIcon, Sprite[]>();

        /// <summary>A radial icon; <paramref name="enabled"/> false = a faded grey copy (the radial recolours icons, so it's baked in).</summary>
        public static Sprite Radial(RadialIcon which, bool enabled = true)
        {
            if (!radial.TryGetValue(which, out var pair) || pair[0] == null)
            {
                var px = FromResource($"UI.Radial{which}.png") ?? (which == RadialIcon.Heraldry ? Shrink(FromResource("ModIcon.png"), 0.68f) : null) ?? Make(DrawRadial(which));
                var dim = new Color32[px.Length];
                for (int i = 0; i < px.Length; i++)
                {
                    var c = px[i];
                    byte g = (byte)((c.r * 30 + c.g * 59 + c.b * 11) / 100 * 0.7f);
                    dim[i] = new Color32(g, g, g, (byte)(c.a * 0.35f));
                }
                pair = new[] { ToSprite(px, "Radial" + which), ToSprite(dim, "Radial" + which + "Off") };
                radial[which] = pair;
            }
            return pair[enabled ? 0 : 1];
        }

        // ------------------------------------------------------------------ from the dll

        /// <summary>An embedded PNG (logical name ending in <paramref name="suffix"/>) scaled to 64x64; null if absent.</summary>
        private static Color32[] FromResource(string suffix, Func<Color32, Color32> recolour = null)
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
                return px;
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[Heraldry] Couldn't read the icon {suffix}: {ex.Message}");
                return null;
            }
        }

        /// <summary>The mod's icon in gold: its brightness on a gold ramp, its own transparency kept.</summary>
        private static Color32[] GoldModIcon() => FromResource("ModIcon.png", c =>
        {
            float l = (0.3f * c.r + 0.59f * c.g + 0.11f * c.b) / 255f;
            l = 0.35f + 0.65f * l; // keep dark parts gold, not black
            return new Color32((byte)(255 * l), (byte)(200 * l), (byte)(70 * l), c.a);
        });

        /// <summary>
        ///     The picture scaled down to <paramref name="fill"/> of the square, centred, with clear space round it (the
        ///     mod icon fills its square edge to edge; the radial's own icons leave a margin. Hippo, 2026-12-15: too big).
        /// </summary>
        private static Color32[] Shrink(Color32[] px, float fill)
        {
            if (px == null) return null;
            int inner = Mathf.Clamp(Mathf.RoundToInt(Size * fill), 1, Size), off = (Size - inner) / 2;
            var dst = new Color32[Size * Size];
            for (int y = 0; y < inner; y++)
            for (int x = 0; x < inner; x++)
            {
                // Box filter from the full square (premultiplied)
                int x0 = x * Size / inner, x1 = Math.Max(x0 + 1, (x + 1) * Size / inner);
                int y0 = y * Size / inner, y1 = Math.Max(y0 + 1, (y + 1) * Size / inner);
                float r = 0, g = 0, b = 0, a = 0; int n = 0;
                for (int sy = y0; sy < y1; sy++)
                for (int sx = x0; sx < x1; sx++)
                {
                    var c = px[sy * Size + sx];
                    float ca = c.a / 255f;
                    r += c.r * ca; g += c.g * ca; b += c.b * ca; a += ca; n++;
                }
                dst[(y + off) * Size + x + off] = a > 0 ? new Color32((byte)(r / a), (byte)(g / a), (byte)(b / a), (byte)(a / n * 255f)) : new Color32(0, 0, 0, 0);
            }
            return dst;
        }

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
        private static Color32[] Make(Func<float, float, Color> paint)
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
            return px;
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

        // ------------------------------------------------------------------ radial stand-ins: white with a dark rim

        private static readonly Color White = new Color(0.95f, 0.93f, 0.88f, 1f);

        private static Func<float, float, Color> DrawRadial(RadialIcon which)
        {
            Func<float, float, float, bool> shape;
            switch (which)
            {
                case RadialIcon.Get: shape = (u, v, m) => Arrow(u, v, m, 0.5f, 1f) || Tray(u, v, m); break;
                case RadialIcon.GetAll: shape = (u, v, m) => Arrow(u, v, m, 0.32f, 0.72f) || Arrow(u, v, m, 0.68f, 0.72f) || Tray(u, v, m); break;
                case RadialIcon.Block: shape = (u, v, m) => Ring(u, v, m) || Slash(u, v, m); break;
                case RadialIcon.Unblock: shape = Eye; break;
                case RadialIcon.Save: shape = ShieldPlus; break;
                default: shape = (u, v, m) => Ring(u, v, m); break;
            }
            return (u, v) => shape(u, v, 0f) ? White : shape(u, v, 0.045f) ? Outline : Clear;
        }

        /// <summary>A downward arrow centred at <paramref name="cx"/>, <paramref name="k"/> = size.</summary>
        private static bool Arrow(float u, float v, float m, float cx, float k)
        {
            float x = (u - cx) / k, y = (v - 0.12f) / k, mm = m / k;
            if (Mathf.Abs(x) <= 0.08f + mm && y >= -mm && y <= 0.42f) return true; // shaft
            float t = y - 0.36f; // head: 0.36..0.66, half-width 0.26 -> 0
            return t >= -mm && t <= 0.30f + mm && Mathf.Abs(x) <= 0.26f * (1f - t / 0.30f) + mm * 1.6f;
        }

        private static bool Tray(float u, float v, float m) => v >= 0.80f - m && v <= 0.89f + m && u >= 0.14f - m && u <= 0.86f + m;

        private static bool Ring(float u, float v, float m)
        {
            float r = Mathf.Sqrt((u - 0.5f) * (u - 0.5f) + (v - 0.5f) * (v - 0.5f));
            return r >= 0.27f - m && r <= 0.38f + m;
        }

        private static bool Slash(float u, float v, float m)
        {
            float r = Mathf.Sqrt((u - 0.5f) * (u - 0.5f) + (v - 0.5f) * (v - 0.5f));
            float d = Mathf.Abs((u - 0.5f) - (v - 0.5f)) / 1.4142f; // distance from the line top-left to bottom-right
            return d <= 0.055f + m && r <= 0.30f + m;
        }

        /// <summary>An open eye: the outline of a lens and a round pupil.</summary>
        private static bool Eye(float u, float v, float m)
        {
            float LensOut(float uu, float vv, float grow)
            {
                // Inside both circles (centres above and below the middle), radius 0.5
                float a = Mathf.Sqrt((uu - 0.5f) * (uu - 0.5f) + (vv - 0.22f) * (vv - 0.22f));
                float b = Mathf.Sqrt((uu - 0.5f) * (uu - 0.5f) + (vv - 0.78f) * (vv - 0.78f));
                return Mathf.Max(a, b) - (0.5f + grow);
            }
            bool outer = LensOut(u, v, m) <= 0f;
            bool inner = LensOut(u, v, -0.075f - m) <= 0f;
            float p = Mathf.Sqrt((u - 0.5f) * (u - 0.5f) + (v - 0.5f) * (v - 0.5f));
            return (outer && !inner) || p <= 0.12f + m;
        }

        /// <summary>A heater shield with a plus cut out of it.</summary>
        private static bool ShieldPlus(float u, float v, float m)
        {
            bool inShield = FieldRenderer.InHeater(u, v, 0.18f - m, 0.10f - m, 0.64f + 2 * m, 0.80f + 2 * m);
            if (!inShield) return false;
            if (m > 0f) return true;
            bool plus = (Mathf.Abs(u - 0.5f) <= 0.06f && Mathf.Abs(v - 0.44f) <= 0.20f) || (Mathf.Abs(v - 0.44f) <= 0.06f && Mathf.Abs(u - 0.5f) <= 0.20f);
            return !plus;
        }
    }
}
