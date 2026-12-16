using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using UnityEngine;
using ValheimHeraldryMod.Heraldry;

namespace ValheimHeraldryMod.Rendering
{
    /// <summary>
    ///     One texture per distinct (shape, size, blazon), shared by every banner showing it and destroyed when
    ///     the last one lets go. Banners must pair every Acquire with a Release (on text change and on destroy),
    ///     or textures leak across zone loads.
    ///     Parsing happens at once; the pixels are drawn on a worker thread and uploaded in <see cref="Pump"/>,
    ///     so writing on a banner never stalls the game. Until then the texture shows the field's first tincture.
    /// </summary>
    internal static class BlazonTextureCache
    {
        public sealed class Shape
        {
            public string Id;
            public float[] UV;
            public int[] Triangles;
            /// <summary>Fraction of the height, from the top, that can't be seen (behind the beam).</summary>
            public float HiddenTop;
            /// <summary>How plain charges use the surface: banners Spread, shields Compact.</summary>
            public FieldRenderer.Arrangement Arrangement = FieldRenderer.Arrangement.Spread;
            /// <summary>The field's centre as fractions from the top left; -1 = the middle.</summary>
            public float CentreU = -1f, CentreV = -1f;

            /// <summary>
            ///     Ship sails (2026-12-16): the arms fill only this part of the texture (texture UV, V up: the sail mesh's
            ///     UV rectangle). The texture is the whole UV square at the requested size; the arms are drawn into the
            ///     frame at its share of that size, and the space around it repeats the frame's edge. Null = the whole
            ///     texture, as before. <see cref="UV"/> and <see cref="Triangles"/> are then in frame space (0..1).
            /// </summary>
            public Rect? Frame;
            /// <summary>
            ///     Optional cut-out over the whole texture (alpha, rows top to bottom, <see cref="CutWidth"/> x
            ///     <see cref="CutHeight"/>): cloth only where it's at least half opaque, the layout keeps inside it,
            ///     and everything else is see-through. For the Raft's hide sail, whose ragged edges and holes are in
            ///     its texture.
            /// </summary>
            public byte[] Cut;
            public int CutWidth, CutHeight;
        }

        private sealed class Entry
        {
            public Texture2D Texture;
            public int Users;
            public Task<Rgba[]> Job;
            public int Width, Height;
        }

        private static readonly Dictionary<string, Entry> Entries = new Dictionary<string, Entry>();
        private static readonly List<Entry> Pending = new List<Entry>();
        private static readonly Regex Spaces = new Regex(@"\s+");
        internal static readonly Color32 Linen = new Color32(214, 204, 178, 255);

        /// <summary>Case and spacing don't change the arms, so they don't get their own texture.</summary>
        public static string Normalise(string text) =>
            string.IsNullOrWhiteSpace(text) ? "" : Spaces.Replace(text.Trim(), " ").ToLowerInvariant();

        public static int Count => Entries.Count;

        /// <summary>
        ///     Blazons with pack charges ("[wolf]") also key on the pack generation, so they redraw when packs arrive,
        ///     change or go away; everything else is unaffected.
        /// </summary>
        public static string KeyFor(string shapeId, string normalisedText, int width, int height) =>
            $"{shapeId}|{width}x{height}|{normalisedText}" +
            (normalisedText.IndexOf('[') >= 0 ? "|packs" + ChargeLibrary.Generation : "");

        public static Texture2D Acquire(string normalisedText, int width, int height, Shape shape, out string key)
        {
            normalisedText = BlazonLimits.Drawable(normalisedText);
            key = KeyFor(shape?.Id ?? "", normalisedText, width, height);
            if (!Entries.TryGetValue(key, out var entry))
            {
                var tex = new Texture2D(width, height, TextureFormat.RGBA32, true)
                {
                    name = "Heraldry_" + key,
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Trilinear,
                    anisoLevel = 4,
                };
                entry = new Entry { Texture = tex, Width = width, Height = height };
                Entries[key] = entry;

                if (normalisedText.Length == 0)
                {
                    Fill(tex, Linen, true); // unpainted cloth
                }
                else
                {
                    var blazon = BlazonParser.Parse(normalisedText);
                    IconArt.EnsureFor(blazon); // game icons are read on this (main) thread before the worker runs
                    Fill(tex, PreviewColour(blazon), false);
                    float[] uv = shape?.UV;
                    int[] tris = shape?.Triangles;
                    float hidden = shape?.HiddenTop ?? 0f;
                    var arrangement = shape?.Arrangement ?? FieldRenderer.Arrangement.Spread;
                    float cu = shape?.CentreU ?? -1f, cv = shape?.CentreV ?? -1f;
                    var frame = shape?.Frame;
                    byte[] cut = shape?.Cut;
                    int cutW = shape?.CutWidth ?? 0, cutH = shape?.CutHeight ?? 0;
                    entry.Job = Task.Run(() =>
                    {
                        if (frame == null && cut == null)
                        {
                            var mask = OutlineMask.FromTriangles(uv, tris, width, height, hidden);
                            return FieldRenderer.Render(blazon, width, height, mask, arrangement, cu, cv);
                        }
                        return RenderFramed(blazon, width, height, frame ?? new Rect(0f, 0f, 1f, 1f), uv, tris, hidden, cut, cutW, cutH, arrangement, cu, cv);
                    });
                    Pending.Add(entry);
                }
            }
            entry.Users++;
            return entry.Texture;
        }

        /// <summary>
        ///     The arms drawn into <paramref name="frame"/> of a <paramref name="width"/> x <paramref name="height"/>
        ///     texture (see <see cref="Shape.Frame"/>), cut by <paramref name="cut"/> when given. Worker thread.
        /// </summary>
        private static Rgba[] RenderFramed(Blazon blazon, int width, int height, Rect frame, float[] uv, int[] tris, float hidden,
            byte[] cut, int cutW, int cutH, FieldRenderer.Arrangement arrangement, float cu, float cv)
        {
            int fx0 = Mathf.Clamp(Mathf.RoundToInt(frame.xMin * width), 0, width - 1);
            int fx1 = Mathf.Clamp(Mathf.RoundToInt(frame.xMax * width), fx0 + 1, width);
            int fy0 = Mathf.Clamp(Mathf.RoundToInt((1f - frame.yMax) * height), 0, height - 1); // rows from the top
            int fy1 = Mathf.Clamp(Mathf.RoundToInt((1f - frame.yMin) * height), fy0 + 1, height);
            int iw = fx1 - fx0, ih = fy1 - fy0;

            var mask = OutlineMask.FromTriangles(uv, tris, iw, ih, hidden);
            if (cut != null && cutW > 0 && cutH > 0)
            {
                if (mask == null) { mask = new bool[iw * ih]; for (int i = 0; i < mask.Length; i++) mask[i] = true; }
                for (int y = 0; y < ih; y++)
                {
                    int cy = Math.Min(cutH - 1, (int)((fy0 + y + 0.5f) / height * cutH));
                    for (int x = 0; x < iw; x++)
                    {
                        int cx = Math.Min(cutW - 1, (int)((fx0 + x + 0.5f) / width * cutW));
                        if (cut[cy * cutW + cx] < 128) mask[y * iw + x] = false;
                    }
                }
            }
            var inner = FieldRenderer.Render(blazon, iw, ih, mask, arrangement, cu, cv);
            if (mask != null)
                for (int i = 0; i < inner.Length; i++)
                    if (!mask[i]) inner[i] = new Rgba(inner[i].R, inner[i].G, inner[i].B, 0);

            // Into the whole texture; outside the frame repeats its edge (nothing of the sail shows there anyway)
            var px = new Rgba[width * height];
            for (int y = 0; y < height; y++)
            {
                int sy = Math.Min(ih - 1, Math.Max(0, y - fy0));
                for (int x = 0; x < width; x++)
                {
                    int sx = Math.Min(iw - 1, Math.Max(0, x - fx0));
                    px[y * width + x] = inner[sy * iw + sx];
                }
            }
            return px;
        }

        public static void Release(string key)
        {
            if (key == null || !Entries.TryGetValue(key, out var entry))
                return;
            if (--entry.Users > 0)
                return;
            UnityEngine.Object.Destroy(entry.Texture);
            entry.Texture = null;  // a job still running will see this and drop its result
            Entries.Remove(key);
        }

        /// <summary>Main thread, once per frame: upload finished renders.</summary>
        public static void Pump()
        {
            for (int i = Pending.Count - 1; i >= 0; i--)
            {
                var e = Pending[i];
                if (!e.Job.IsCompleted) continue;
                Pending.RemoveAt(i);
                if (e.Texture == null) continue; // released while rendering
                if (e.Job.IsFaulted)
                {
                    Jotunn.Logger.LogError($"[Heraldry] Rendering '{e.Texture.name}' failed: {e.Job.Exception?.GetBaseException()}");
                    continue;
                }

                // The renderer's rows run top to bottom; Unity's run bottom to top.
                var src = e.Job.Result;
                int w = e.Width, h = e.Height;
                var dst = new Color32[w * h];
                for (int y = 0; y < h; y++)
                {
                    int s = y * w, d = (h - 1 - y) * w;
                    for (int x = 0; x < w; x++)
                    {
                        var c = src[s + x];
                        dst[d + x] = new Color32(c.R, c.G, c.B, c.A); // gaps in tattered cloth are see-through
                    }
                }
                e.Texture.SetPixels32(dst);
                e.Texture.Apply(true, true); // mipmaps, then drop the CPU copy
            }
        }

        private static Color32 PreviewColour(Blazon b)
        {
            var t = b.Field != null && b.Field.Tinctures.Count > 0 ? b.Field.Tinctures[0] : null;
            if (t == null) return new Color32(255, 0, 255, 255);
            if (t.Kind == TinctureKind.Hex || t.Kind == TinctureKind.Tartan || t.Kind == TinctureKind.Fretty || t.Kind == TinctureKind.Seme) return new Color32(t.Hex.R, t.Hex.G, t.Hex.B, 255);
            return Lexicon.Palette.TryGetValue(t.Name, out var c) ? new Color32(c.R, c.G, c.B, 255) : Linen;
        }

        private static void Fill(Texture2D tex, Color32 c, bool final)
        {
            var px = new Color32[tex.width * tex.height];
            for (int i = 0; i < px.Length; i++) px[i] = c;
            tex.SetPixels32(px);
            tex.Apply(true, final);
        }
    }
}
