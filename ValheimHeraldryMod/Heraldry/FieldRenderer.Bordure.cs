using System;
using System.Collections.Generic;

namespace ValheimHeraldryMod.Heraldry
{
    /// <summary>
    ///     Lines on a bordure (engrailed, indented, wavy, embattled…) laid out along the edge (2026-12-14, roadmap §A6).
    ///     The bordure's own width still comes from the distance to the edge; what changes is the position along the
    ///     edge that the line pattern is drawn at:
    ///     <list type="bullet">
    ///         <item>The outline is traced into a path and its corners found (a rectangle's four, a banner's shoulders
    ///         and point). Each side gets a whole number of repeats, stretched a little to fit, so every corner turns
    ///         the same way (Hippo, 2026-12-14). Sides shorter than half a repeat run plain.</item>
    ///         <item>Each pixel takes the position of its nearest point on the path, so the pattern stays square to its
    ///         side and meets its neighbour along the corner's mitre.</item>
    ///         <item>A shape with no corners (a round shield) keeps the old radial layout (decided 2026-11-30), with a
    ///         whole number of repeats round the circle so the pattern's start and end meet.</item>
    ///     </list>
    /// </summary>
    public sealed partial class FieldRenderer
    {
        /// <summary>Position along the edge for the bordure's line, per pixel; NaN = a side too short for a repeat (plain).</summary>
        private float[] bordureS;
        /// <summary>No corners found (a round shield): the radial position, scaled to whole repeats round.</summary>
        private bool bordureRadial;
        private float bordureRadialScale;

        /// <summary>A turn sharper than this (degrees) over a short stretch of the edge is a corner.</summary>
        private const float CornerAngle = 35f;

        /// <summary>The repeat length of a line, in pixels (as <see cref="Disp"/> draws it).</summary>
        private float Period(LineKind kind)
        {
            switch (kind)
            {
                case LineKind.Engrailed: case LineKind.Invected: case LineKind.Indented: return unit / 8f;
                case LineKind.Dancetty: case LineKind.Wavy: return unit / 3f;
                case LineKind.Nebuly: return unit / 4f;
                case LineKind.Embattled: return unit / 6f;
            }
            return 0f;
        }

        /// <summary>Position along the edge at a pixel for the bordure's line; NaN means no line there.</summary>
        private float BordureS(float x, float y)
        {
            if (bordureRadial)
                return (float)Math.Atan2(y - h * 0.5f, x - w * 0.5f) * bordureRadialScale;
            if (bordureS == null)
                return (float)Math.Atan2(y - h * 0.5f, x - w * 0.5f) * (w + h) * 0.32f; // the old layout (fallback)
            int ix = Math.Min(w - 1, Math.Max(0, (int)x)), iy = Math.Min(h - 1, Math.Max(0, (int)y));
            return bordureS[iy * w + ix];
        }

        /// <summary>Lays out the bordure's line along the edge; nothing to do for a plain bordure.</summary>
        private void LayOutBordureLine(Ordinary bordure)
        {
            if (bordure.Line == LineKind.Straight) return;
            float period = Period(bordure.Line);
            if (period <= 0) return;

            var path = TraceOutline();
            if (path == null || path.Count < 16) return; // keeps the old radial layout
            int n = path.Count;
            var corners = FindCorners(path);
            if (corners.Count == 0)
            {
                // Round: the old radial layout, with a whole number of repeats round the circle
                float k = (w + h) * 0.32f;
                int reps = Math.Max(1, (int)Math.Round(2 * Math.PI * k / period));
                bordureRadial = true;
                bordureRadialScale = (float)(reps * period / (2 * Math.PI));
                return;
            }

            // Arc length along the path, and each side's whole number of repeats
            var arc = new float[n + 1];
            for (int i = 1; i <= n; i++) arc[i] = arc[i - 1] + Dist(path[i - 1], path[i % n]);
            var sAt = new float[n];
            for (int c = 0; c < corners.Count; c++)
            {
                int a = corners[c], b = corners[(c + 1) % corners.Count];
                int len = (b - a + n) % n;
                if (len == 0) len = n; // one corner only: the whole loop is one side
                float sideLength = 0;
                for (int j = 0; j < len; j++) sideLength += Dist(path[(a + j) % n], path[(a + j + 1) % n]);
                bool plain = sideLength < period * 0.5f;
                int reps = Math.Max(1, (int)Math.Round(sideLength / period));
                float scale = sideLength > 0 ? reps * period / sideLength : 1f;
                float along = 0;
                for (int j = 0; j < len; j++)
                {
                    int i = (a + j) % n;
                    sAt[i] = plain ? float.NaN : along * scale;
                    along += Dist(path[i], path[(i + 1) % n]);
                }
            }

            // Every pixel takes the position of its nearest point on the path (a nearest-point sweep, like the
            // distance transform, carrying which path point is nearest)
            var nearest = new int[w * h];
            for (int i = 0; i < nearest.Length; i++) nearest[i] = -1;
            for (int i = 0; i < n; i++)
            {
                int px = Math.Min(w - 1, Math.Max(0, (int)path[i].X)), py = Math.Min(h - 1, Math.Max(0, (int)path[i].Y));
                int at = py * w + px;
                if (nearest[at] < 0 || D2(path[i], px, py) < D2(path[nearest[at]], px, py)) nearest[at] = i;
            }
            Sweep(nearest, path, true);
            Sweep(nearest, path, false);
            bordureS = new float[w * h];
            for (int i = 0; i < bordureS.Length; i++) bordureS[i] = nearest[i] >= 0 ? sAt[nearest[i]] : float.NaN;
        }

        private struct P2
        {
            public float X, Y;
            public P2(float x, float y) { X = x; Y = y; }
        }

        private static float Dist(P2 a, P2 b) => (float)Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
        private static float D2(P2 p, float x, float y) => (p.X - x - 0.5f) * (p.X - x - 0.5f) + (p.Y - y - 0.5f) * (p.Y - y - 0.5f);

        /// <summary>One pass of the nearest-point sweep: forward (top left to bottom right) or back.</summary>
        private void Sweep(int[] nearest, List<P2> path, bool forward)
        {
            int[] dx = forward ? new[] { -1, -1, 0, 1 } : new[] { 1, 1, 0, -1 };
            int[] dy = forward ? new[] { 0, -1, -1, -1 } : new[] { 0, 1, 1, 1 };
            for (int yy = 0; yy < h; yy++)
            {
                int y = forward ? yy : h - 1 - yy;
                for (int xx = 0; xx < w; xx++)
                {
                    int x = forward ? xx : w - 1 - xx;
                    int at = y * w + x;
                    int best = nearest[at];
                    float bestD = best >= 0 ? D2(path[best], x, y) : float.MaxValue;
                    for (int k = 0; k < 4; k++)
                    {
                        int nx = x + dx[k], ny = y + dy[k];
                        if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                        int cand = nearest[ny * w + nx];
                        if (cand < 0 || cand == best) continue;
                        float d = D2(path[cand], x, y);
                        if (d < bestD) { best = cand; bestD = d; }
                    }
                    nearest[at] = best;
                }
            }
        }

        /// <summary>
        ///     The edge of the cloth as a closed path of points about a pixel apart, clockwise from the top: the exact
        ///     rectangle when there's no outline, else found by casting rays out from the middle (every shape the mod
        ///     paints is visible from its middle). Null if it can't be traced.
        /// </summary>
        private List<P2> TraceOutline()
        {
            var raw = new List<P2>();
            if (outline == null)
            {
                raw.Add(new P2(0, 0)); raw.Add(new P2(w, 0)); raw.Add(new P2(w, h)); raw.Add(new P2(0, h));
            }
            else
            {
                float cx = w * 0.5f, cy = h * 0.5f;
                if (!Cloth(cx, cy)) return null;
                int rays = Math.Max(720, (int)((w + h) * 2));
                float far = (float)Math.Sqrt((double)w * w + (double)h * h);
                for (int i = 0; i < rays; i++)
                {
                    double a = 2 * Math.PI * i / rays; // 0 = up, clockwise
                    float dx = (float)Math.Sin(a), dy = -(float)Math.Cos(a);
                    float t = 0, step = 0.5f;
                    while (t < far && Cloth(cx + dx * (t + step), cy + dy * (t + step))) t += step;
                    raw.Add(new P2(cx + dx * t, cy + dy * t));
                }
                // A mask's slanted edges are pixel staircases: smooth them out, or the steps count as edge length
                // and the pattern runs too fine there. Scaled with the size, so small images keep their corners.
                int radius = Math.Max(1, Math.Min(6, (int)(unit * 0.012f)));
                for (int pass = 0; pass < 2; pass++) raw = Smooth(raw, radius);
            }
            // Resample evenly, about one point per pixel of edge
            var path = new List<P2>();
            for (int i = 0; i < raw.Count; i++)
            {
                P2 a = raw[i], b = raw[(i + 1) % raw.Count];
                float len = Dist(a, b);
                int steps = Math.Max(1, (int)Math.Ceiling(len));
                for (int j = 0; j < steps; j++)
                {
                    float f = j / (float)steps;
                    path.Add(new P2(a.X + (b.X - a.X) * f, a.Y + (b.Y - a.Y) * f));
                }
            }
            return path;
        }

        /// <summary>A closed path averaged over 2 * radius + 1 neighbouring points.</summary>
        private static List<P2> Smooth(List<P2> pts, int radius)
        {
            int n = pts.Count;
            var result = new List<P2>(n);
            for (int i = 0; i < n; i++)
            {
                float sx = 0, sy = 0;
                for (int j = -radius; j <= radius; j++)
                {
                    var p = pts[(i + j + n) % n];
                    sx += p.X; sy += p.Y;
                }
                result.Add(new P2(sx / (2 * radius + 1), sy / (2 * radius + 1)));
            }
            return result;
        }

        /// <summary>
        ///     The corners of a closed path: where it turns more than <see cref="CornerAngle"/> over a short stretch
        ///     (long enough to ignore pixel steps), one point per corner, at its sharpest. Empty for a round shape.
        /// </summary>
        private List<int> FindCorners(List<P2> path)
        {
            int n = path.Count;
            int k = Math.Max(3, (int)(unit * 0.025f));
            var turn = new float[n];
            for (int i = 0; i < n; i++)
            {
                P2 a = path[(i - k + n) % n], b = path[i], c = path[(i + k) % n];
                double a1 = Math.Atan2(b.Y - a.Y, b.X - a.X), a2 = Math.Atan2(c.Y - b.Y, c.X - b.X);
                double d = Math.Abs(a2 - a1);
                if (d > Math.PI) d = 2 * Math.PI - d;
                turn[i] = (float)(d * 180 / Math.PI);
            }
            var corners = new List<int>();
            // Start the scan where it isn't turning, so a corner isn't split across the start of the loop
            int start = 0;
            for (int i = 0; i < n; i++) if (turn[i] < CornerAngle) { start = i; break; }
            int best = -1;
            for (int j = 1; j <= n; j++)
            {
                int i = (start + j) % n;
                if (turn[i] >= CornerAngle)
                {
                    if (best < 0 || turn[i] > turn[best]) best = i;
                }
                else if (best >= 0)
                {
                    corners.Add(best);
                    best = -1;
                }
            }
            if (best >= 0) corners.Add(best);
            corners.Sort();
            return corners;
        }
    }
}
