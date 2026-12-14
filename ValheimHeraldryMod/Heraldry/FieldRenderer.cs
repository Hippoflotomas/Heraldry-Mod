using System;
using System.Collections.Generic;

namespace ValheimHeraldryMod.Heraldry
{
    /// <summary>
    ///     Draws the field and ordinaries of a parsed blazon into an RGBA pixel array (rows top to bottom).
    ///     Geometry follows the "fill the banner" decision: positions and directions come from the banner's own
    ///     rectangle (a bend runs corner to corner), while widths and line patterns use one pixel scale (based on
    ///     the narrow side) so bands look even and wavy/engrailed edges aren't stretched.
    ///     Pure and deterministic: same text and size give the same pixels on every client.
    /// </summary>
    public sealed partial class FieldRenderer
    {
        // ---- Tunable proportions (fractions of the narrow side unless noted) ----
        public const float BandWidth = 0.25f;       // pale, fess, bend, cross, saltire, chevron, pall
        public const float DiminutiveWidth = 0.13f; // bars, pallets, bendlets, chevronels, plurals
        public const float ChiefDepth = 0.25f;      // fraction of the HEIGHT
        public const float BordureWidth = 0.10f;
        public const float ChevronApex = 0.35f;     // fraction of the height
        // Sub-ordinaries (2026-12-14), fractions of the narrow side
        public const float CantonSize = 1f / 3f;    // a square in dexter chief
        public const float QuarterSize = 0.5f;
        public const float InescutcheonWidth = 0.36f; // a heater shield 1.2 times as tall as wide, at the fess point
        public const float HeaterRatio = 1.2f;
        public const float LabelSpan = 0.64f;       // a couped label: its bar, centred
        public const float LabelBar = 0.05f, LabelPoint = 0.11f, LabelTop = 0.07f;
        /// <summary>A mark of cadency ("a crescent for difference"): half its size, fraction of the narrow side.</summary>
        public const float CadencySize = 0.055f;
        /// <summary>
        ///     Tartan threads across the narrow side. Like the furs, a tartan is sized to the object it's on, so a
        ///     typical sett (about 300 threads) shows about one and a half repeats across a banner's width.
        /// </summary>
        public const float TartanThreadsAcross = 450f;
        private const int Samples = 3;              // 3x3 supersampling at edges only

        private static readonly Rgba Magenta = new Rgba(255, 0, 255);
        private static readonly Rgba Black = new Rgba(0, 0, 0);

        private readonly Blazon blazon;
        private readonly int w, h;
        private readonly float unit; // narrow side, in pixels
        /// <summary>
        ///     Height of the field's body: down to the shoulders where a pointed or swallowtailed bottom starts
        ///     (the full height for a plain rectangle). Centre, diagonals and divisions are laid out on this body,
        ///     so a bend ends at the shoulder instead of running into a corner the point has cut away.
        /// </summary>
        private readonly float fh;
        private readonly float diag; // length of the body's corner-to-corner diagonal

        /// <summary>Optional mask of the cloth's real outline (true = cloth), rows top to bottom.</summary>
        private readonly bool[] outline;
        private readonly Arrangement arrangement;
        private float[] edgeDistance; // distance to the outline edge, for bordures

        /// <summary>
        ///     <paramref name="outline"/> is the banner's real cloth shape (e.g. the pointed bottom of the vanilla
        ///     banner) at the same size; null means the whole rectangle.
        ///     <paramref name="arrangement"/>: how charges without a placement use the surface (banners: Spread).
        /// </summary>
        /// <param name="centreU">
        ///     Where the field's centre (fess point) lies, as fractions of the width and height from the top left;
        ///     negative = the middle of the field (2026-10-14: lopsided shapes such as the serpent scale, and the
        ///     ValheimHeraldryMod_CentrePoint tag on modders' faces). Partition lines, ordinaries and charges at the
        ///     fess point meet there.
        /// </param>
        public static Rgba[] Render(Blazon blazon, int width, int height, bool[] outline = null,
            Arrangement arrangement = Arrangement.Spread, float centreU = -1f, float centreV = -1f)
        {
            // Rows hidden at the top (behind the beam, empty in the outline): lay the arms out on the visible part
            // only, so a chief or bordure starts where the cloth can be seen, then carry the top row up into them.
            int hidden = HiddenRows(outline, width, height);
            if (hidden == 0)
                return new FieldRenderer(blazon, width, height, outline, arrangement, centreU, centreV).Run();
            int vh = height - hidden;
            var visibleOutline = new bool[width * vh];
            Array.Copy(outline, hidden * width, visibleOutline, 0, visibleOutline.Length);
            float cv = centreV < 0 ? centreV : (centreV * height - hidden) / vh;
            var visible = new FieldRenderer(blazon, width, vh, visibleOutline, arrangement, centreU, cv).Run();
            var px = new Rgba[width * height];
            for (int y = 0; y < hidden; y++) Array.Copy(visible, 0, px, y * width, width);
            Array.Copy(visible, 0, px, hidden * width, visible.Length);
            return px;
        }

        /// <summary>Leading rows with (almost) no cloth in the outline; 0 if there's no outline.</summary>
        private static int HiddenRows(bool[] outline, int w, int h)
        {
            if (outline == null || outline.Length != w * h) return 0;
            for (int y = 0; y < h / 3; y++)
            {
                int covered = 0;
                for (int x = 0; x < w; x++) if (outline[y * w + x]) covered++;
                if (covered > w * 0.02f) return y;
            }
            return 0;
        }

        private FieldRenderer(Blazon b, int width, int height, bool[] outline, Arrangement arrangement, float centreU, float centreV)
        {
            this.arrangement = arrangement;
            blazon = b;
            w = width;
            h = height;
            this.outline = outline != null && outline.Length == width * height ? outline : null;
            unit = Math.Min(width, height);
            fh = BodyHeight();
            diag = (float)Math.Sqrt((double)width * width + (double)fh * fh);
            // The centre: given, or the middle of the body. Kept well inside the field so the warp stays sane.
            cxp = centreU >= 0 ? Math.Max(0.15f, Math.Min(0.85f, centreU)) * w : w * 0.5f;
            cyp = centreV >= 0 ? Math.Max(0.15f, Math.Min(0.85f, centreV)) * h : fh * 0.5f;
        }

        /// <summary>The field's centre in pixels (the fess point).</summary>
        private readonly float cxp, cyp;

        /// <summary>
        ///     From the real field to the standard one whose centre is the middle: piecewise linear on each side of
        ///     the centre point, so lines drawn through the middle of the standard field pass through the centre
        ///     point. Identity when the centre is the middle.
        /// </summary>
        private float WX(float x) => x < cxp ? x * (w * 0.5f) / cxp : w * 0.5f + (x - cxp) * (w * 0.5f) / Math.Max(1f, w - cxp);
        private float WY(float y) => y < cyp ? y * (fh * 0.5f) / cyp : fh * 0.5f + (y - cyp) * (fh * 0.5f) / Math.Max(1f, fh - cyp);

        private Rgba[] Run()
        {
            var px = new Rgba[w * h];
            if (blazon == null || blazon.Field == null || blazon.Field.Tinctures.Count == 0)
            {
                // Nothing drawable: the magenta-and-black "missing" quarters
                for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    px[y * w + x] = (x < w / 2) == (y < h / 2) ? Magenta : Black;
                return px;
            }

            foreach (var o in blazon.Ordinaries)
                if (o.Kind == OrdinaryKind.Bordure)
                {
                    edgeDistance = DistanceToEdge();
                    LayOutBordureLine(o); // a lined bordure's pattern runs along the edge (2026-12-14)
                    break;
                }
            foreach (var o in blazon.Ordinaries)
                if (o.Arms != null && o.SitsOnTop) DrawInnerArms(o);
            LayoutCharges();

            // Pass 1: one sample per pixel centre
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                px[y * w + x] = Sample(x + 0.5f, y + 0.5f);

            // A tartan differs from pixel to pixel everywhere, and it's already filtered: find the edges on a copy
            // with every tartan drawn flat, so only real edges (ordinaries, charges) are supersampled
            var edges = px;
            if (tartans.Count > 0)
            {
                edges = new Rgba[w * h];
                flatTartans = true;
                for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    edges[y * w + x] = Sample(x + 0.5f, y + 0.5f);
                flatTartans = false;
            }

            // Pass 2: supersample only where a neighbour differs (edges); flat areas stay as they are
            var result = (Rgba[])px.Clone();
            float step = 1f / Samples;
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var c0 = edges[y * w + x];
                if ((x == 0 || Same(c0, edges[y * w + x - 1])) && (x == w - 1 || Same(c0, edges[y * w + x + 1])) &&
                    (y == 0 || Same(c0, edges[(y - 1) * w + x])) && (y == h - 1 || Same(c0, edges[(y + 1) * w + x])))
                    continue;
                int r = 0, g = 0, b = 0;
                for (int sy = 0; sy < Samples; sy++)
                for (int sx = 0; sx < Samples; sx++)
                {
                    var c = Sample(x + (sx + 0.5f) * step, y + (sy + 0.5f) * step);
                    r += c.R; g += c.G; b += c.B;
                }
                int n = Samples * Samples;
                result[y * w + x] = new Rgba((byte)(r / n), (byte)(g / n), (byte)(b / n));
            }
            if (blazon.Tattered > 0) Tatter(result);
            return result;
        }

        /// <summary>First row (from the top, below a third of the height) where the cloth stops filling the width.</summary>
        private float BodyHeight()
        {
            if (outline == null) return h;
            // A tabard panel: its sides wander a little with the body, but it's all field
            if (arrangement == Arrangement.Chest) return h;
            // A round or already-narrowing shape (a round shield) has no straight body to lay out on: use it all
            int third = 0;
            for (int x = 0; x < w; x++) if (outline[(h / 3) * w + x]) third++;
            if (third < w * 0.98f) return h;
            for (int y = h / 3; y < h; y++)
            {
                int covered = 0;
                for (int x = 0; x < w; x++) if (outline[y * w + x]) covered++;
                if (covered < w * 0.98f)
                {
                    // A shield that tapers for most of its height (a heater) is laid out on all of it, like real
                    // heraldry; only a long straight body (a banner, a tower shield) ends at its shoulders
                    if (arrangement == Arrangement.Compact && y < h * 0.6f) return h;
                    return y;
                }
            }
            return h;
        }

        private static bool Same(Rgba a, Rgba b) => a.R == b.R && a.G == b.G && a.B == b.B;

        private Rgba Sample(float x, float y)
        {
            var field = blazon.Field;
            int region = FieldRegion(field, x, y);
            Rgba c = Colour(field.Tinctures[Math.Min(region, field.Tinctures.Count - 1)], x, y);

            // Ordinaries, then a canton or inescutcheon on top of them, then the charges on the field, then anything
            // laid "over all" (a label is always), then marks of cadency over everything
            foreach (var o in blazon.Ordinaries)
                if (!o.OverAll && !o.SitsOnTop) c = Ordinary(o, c, region, x, y);
            foreach (var o in blazon.Ordinaries)
                if (!o.OverAll && o.SitsOnTop) c = Ordinary(o, c, region, x, y);
            if (fieldCharges.Count > 0) c = DrawCharges(fieldCharges, c, region, x, y);
            foreach (var o in blazon.Ordinaries)
                if (o.OverAll) c = Ordinary(o, c, region, x, y);
            if (cadency.Count > 0) c = DrawCharges(cadency, c, region, x, y);
            return c;
        }

        /// <summary>One ordinary over what's beneath it: its band, its words, the charges on it.</summary>
        private Rgba Ordinary(Ordinary o, Rgba c, int region, float x, float y)
        {
            if (o.Tincture == null) return c;
            if (o.Arms != null && inescutcheons.TryGetValue(o, out var arms))
            {
                // An inescutcheon with arms of its own: those arms, drawn into its heater shape
                if (InsideOrdinary(o, x, y, 0)) c = arms.At(x, y);
                if (onCharges.TryGetValue(o, out var onArms)) c = DrawCharges(onArms, c, region, x, y);
                return c;
            }
            c = o.Style.IsPlain
                ? (InsideOrdinary(o, x, y, 0) ? Tinct(o.Tincture, region, x, y) : c)
                : DrawOrdinary(o, c, region, x, y);
            if (o.Inscription != null && InsideOrdinary(o, x, y, 0)) c = OrdinaryText(o, c, region, x, y);
            if (onCharges.TryGetValue(o, out var on)) c = DrawCharges(on, c, region, x, y);
            return c;
        }

        // ================================================================== field

        /// <summary>0 = first tincture, 1 = second.</summary>
        private int FieldRegion(Field f, float x, float y)
        {
            if (f.Tinctures.Count < 2) return 0;
            var line = f.Line;
            // Stripes and checks keep the real grid; partitions (and gyrons) meet at the centre point
            if (f.Partition != PartitionKind.None || f.Variation == VariationKind.Gyronny) { x = WX(x); y = WY(y); }

            switch (f.Partition)
            {
                case PartitionKind.Pale:
                    return x - w * 0.5f - Disp(line, y) < 0 ? 0 : 1;
                case PartitionKind.Fess:
                    return y - fh * 0.5f - Disp(line, x) < 0 ? 0 : 1;
                case PartitionKind.Bend:
                {
                    // Line dexter chief (0,0) to sinister base (w,h); first tincture above (towards sinister chief)
                    float d = (x * fh - y * w) / diag, s = (x * w + y * fh) / diag;
                    return d - Disp(line, s) > 0 ? 0 : 1;
                }
                case PartitionKind.BendSinister:
                {
                    float xm = w - x;
                    float d = (xm * fh - y * w) / diag, s = (xm * w + y * fh) / diag;
                    return d - Disp(line, s) > 0 ? 0 : 1;
                }
                case PartitionKind.Chevron:
                    return ChevronSide(x, y, 0f, line) < 0 ? 0 : 1;
                case PartitionKind.Saltire:
                {
                    float d1 = (x * fh - y * w) / diag, s1 = (x * w + y * fh) / diag;
                    float xm = w - x;
                    float d2 = (xm * fh - y * w) / diag, s2 = (xm * w + y * fh) / diag;
                    bool a = d1 - Disp(line, s1) > 0, b = d2 - Disp(line, s2) > 0;
                    return a == b ? 0 : 1; // chief and base vs the flanks
                }
                case PartitionKind.Quarterly:
                {
                    bool left = x - w * 0.5f - Disp(line, y) < 0;
                    bool top = y - fh * 0.5f - Disp(line, x) < 0;
                    return left == top ? 0 : 1; // 1st and 4th quarters take the first tincture
                }
            }

            int n = Math.Max(2, f.Count);
            switch (f.Variation)
            {
                case VariationKind.Paly:
                    return Parity((x - Disp(line, y)) / (w / (float)n));
                case VariationKind.Barry:
                    return Parity((y - Disp(line, x)) / (fh / (float)n));
                case VariationKind.Bendy:
                case VariationKind.BendySinister:
                {
                    float xx = f.Variation == VariationKind.Bendy ? x : w - x;
                    // Stripes parallel to the corner-to-corner bend, counted from sinister chief
                    float q = (xx * fh - y * w) / diag, s = (xx * w + y * fh) / diag;
                    float half = w * fh / diag;
                    return Parity((half - q + Disp(line, s)) / (2 * half / n));
                }
                case VariationKind.Chequy:
                {
                    float cell = w / 6f;
                    return (Floor(x / cell) + Floor(y / cell)) & 1;
                }
                case VariationKind.Lozengy:
                {
                    float lw = w / 4f, lh = lw * 1.5f;
                    float u = x / lw + y / lh, v = x / lw - y / lh;
                    return (Floor(u) + Floor(v)) & 1;
                }
                case VariationKind.Gyronny:
                {
                    // Angle in the banner's own (stretched) square, so 8 gyrons meet the corners
                    double ux = x / w - 0.5, uy = -(y / fh - 0.5);
                    double phi = Math.Atan2(uy, ux) - Math.PI / 2; // 0 = straight up, counting towards dexter
                    if (phi < 0) phi += 2 * Math.PI;
                    int k = (int)(phi / (2 * Math.PI / n));
                    return k & 1;
                }
            }
            return 0;
        }

        // ================================================================== ordinaries

        /// <param name="grow">
        ///     Pixels to widen the ordinary by (fimbriation), or narrow it by when negative (the inside of a voided one).
        /// </param>
        private bool InsideOrdinary(Ordinary o, float x, float y, float grow)
        {
            float full = BandWidth * unit * 0.5f;          // half widths
            float dim = DiminutiveWidth * unit * 0.5f;
            float hw0 = o.Diminutive ? dim : full;
            float hw = hw0 + grow;
            int n = Math.Max(1, o.Count);
            var line = o.Line;
            // Sub-ordinaries have their own boxes, not stretched by the centre point
            switch (o.Kind)
            {
                case OrdinaryKind.Canton:
                case OrdinaryKind.Quarter:
                {
                    CantonBox(o, out float x0, out float y0, out float side);
                    float lx = o.Sinister ? w - x : x;
                    if (lx > x0 + side + grow + Disp(line, y) || y > y0 + side + grow + Disp(line, lx)) return false;
                    // Out to the rim of the cloth, except where a bordure or chief bounds it (a voided one keeps a rim)
                    bool bordure = Has(OrdinaryKind.Bordure), chief = Has(OrdinaryKind.Chief);
                    if ((bordure || grow < 0) && lx <= x0 - grow) return false;
                    if ((bordure || chief || grow < 0) && y <= y0 - grow) return false;
                    return true;
                }
                case OrdinaryKind.Inescutcheon:
                {
                    InescutcheonBox(out float x0, out float y0, out float iw, out float ih);
                    return InHeater(x, y, x0 - grow, y0 - grow, iw + 2 * grow, ih + 2 * grow);
                }
                case OrdinaryKind.Label:
                    return InLabel(o, x, y, grow);
            }
            // Ordinaries through the middle go through the centre point; a chief and a bordure follow the edges
            if (o.Kind != OrdinaryKind.Chief && o.Kind != OrdinaryKind.Bordure) { x = WX(x); y = WY(y); }

            switch (o.Kind)
            {
                case OrdinaryKind.Chief:
                {
                    float edge = ChiefDepth * fh;
                    return y < edge + grow + Disp(line, x) && (grow >= 0 || (y > -grow && x > -grow && x < w + grow));
                }
                case OrdinaryKind.Fess:
                    for (int i = 0; i < n; i++)
                    {
                        float cy = n == 1 ? fh * 0.5f : fh * (i + 1f) / (n + 1f);
                        // Embattled fesses and bars are crenellated on the upper edge only
                        if (Band(y - cy, x, hw, line == LineKind.Embattled ? LineKind.Straight : line, line)) return true;
                    }
                    return false;
                case OrdinaryKind.Pale:
                    for (int i = 0; i < n; i++)
                    {
                        float cx = n == 1 ? w * 0.5f : w * (i + 1f) / (n + 1f);
                        if (Band(x - cx, y, hw, line, line)) return true;
                    }
                    return false;
                case OrdinaryKind.Bend:
                case OrdinaryKind.BendSinister:
                {
                    float xx = o.Kind == OrdinaryKind.Bend ? x : w - x;
                    float d = (xx * fh - y * w) / diag, s = (xx * w + y * fh) / diag;
                    for (int i = 0; i < n; i++)
                    {
                        float offset = (i - (n - 1) * 0.5f) * hw0 * 4.2f;
                        if (Band(d - offset, s, hw, line, line)) return true;
                    }
                    return false;
                }
                case OrdinaryKind.Cross:
                    return Band(x - w * 0.5f, y, hw, line, line) || Band(y - fh * 0.5f, x, hw, line, line);
                case OrdinaryKind.Saltire:
                {
                    float d1 = (x * fh - y * w) / diag, s1 = (x * w + y * fh) / diag;
                    float xm = w - x;
                    float d2 = (xm * fh - y * w) / diag, s2 = (xm * w + y * fh) / diag;
                    return Band(d1, s1, hw, line, line) || Band(d2, s2, hw, line, line);
                }
                case OrdinaryKind.Chevron:
                    for (int i = 0; i < n; i++)
                    {
                        float shift = n == 1 ? 0 : (i - (n - 1) * 0.5f) * ChevronVerticalStep(hw0 * 3.2f);
                        float d = ChevronSide(x, y, shift, LineKind.Straight);
                        if (Band(d, ChevronS(x, y), hw, line, line)) return true;
                    }
                    return false;
                case OrdinaryKind.Pile:
                    for (int i = 0; i < n; i++)
                    {
                        float top = w * (i + 1f) / (n + 1f);
                        float halfTop = n == 1 ? w * 0.3f : w * 0.45f / n;
                        float tipX = w * 0.5f + (top - w * 0.5f) * 0.3f, tipY = h * 0.88f;
                        if (InWedge(x, y, top - halfTop, top + halfTop, tipX, tipY, line, grow)) return true;
                    }
                    return false;
                case OrdinaryKind.Bordure:
                {
                    float bw = BordureWidth * unit;
                    int ix = Math.Min(w - 1, Math.Max(0, (int)x)), iy = Math.Min(h - 1, Math.Max(0, (int)y));
                    float m = edgeDistance[iy * w + ix];
                    // Position along the edge (FieldRenderer.Bordure); NaN on a side too short for a repeat: plain
                    float s = line == LineKind.Straight ? 0f : BordureS(x, y);
                    float disp = float.IsNaN(s) ? 0f : Disp(line, s);
                    return m < bw + grow - disp && (grow >= 0 || m > -grow);
                }
                case OrdinaryKind.Pall:
                {
                    float cx = w * 0.5f, cy = fh * 0.42f;
                    return Segment(x, y, cx, cy, 0, 0, hw, line) || Segment(x, y, cx, cy, w, 0, hw, line) ||
                           (y >= cy && Band(x - cx, y, hw, line, line));
                }
            }
            return false;
        }

        // ================================================================== sub-ordinaries (2026-12-14)

        /// <summary>A chief or bordure the canton sits below or inside (not one laid over all).</summary>
        private bool Has(OrdinaryKind kind)
        {
            foreach (var o in blazon.Ordinaries)
                if (o.Kind == kind && !o.OverAll && o.Tincture != null) return true;
            return false;
        }

        /// <summary>
        ///     A canton's (or quarter's) square, measured from the dexter side (mirrored for sinister): it starts below a
        ///     chief and inside a bordure, which both stay on top of it. Sized from the narrow side, so it stays square
        ///     on a tall banner.
        /// </summary>
        private void CantonBox(Ordinary o, out float x0, out float y0, out float side)
        {
            float inset = Has(OrdinaryKind.Bordure) ? BordureWidth * unit : 0f;
            float corner = Corner(o.Sinister) + inset;
            x0 = corner;
            y0 = Has(OrdinaryKind.Chief) ? Math.Max(corner, ChiefDepth * fh) : corner;
            side = (o.Kind == OrdinaryKind.Quarter ? QuarterSize : CantonSize) * unit;
        }

        private float cornerDexter = -1f, cornerSinister = -1f;

        /// <summary>
        ///     How far in along the diagonal the cloth starts at a top corner: 0 on a rectangle, more on a round or
        ///     rounded shield, so a canton sits on the shield instead of mostly off it.
        /// </summary>
        private float Corner(bool sinister)
        {
            float cached = sinister ? cornerSinister : cornerDexter;
            if (cached >= 0) return cached;
            float t = 0f, limit = Math.Min(w, fh) * 0.45f;
            while (t < limit && !Cloth(sinister ? w - 1 - t : t, t)) t += 1f;
            if (t >= limit) t = 0f;
            if (sinister) cornerSinister = t; else cornerDexter = t;
            return t;
        }

        /// <summary>The inescutcheon's box: a heater shield on the fess point.</summary>
        private void InescutcheonBox(out float x0, out float y0, out float iw, out float ih)
        {
            iw = InescutcheonWidth * unit;
            ih = Math.Min(iw * HeaterRatio, fh * 0.6f);
            x0 = cxp - iw * 0.5f;
            y0 = cyp - ih * 0.5f;
        }

        /// <summary>Straight sides to this fraction of the height, then arcs meeting in a point.</summary>
        private const float HeaterStraight = 0.4f;

        /// <summary>
        ///     Inside a heater shield in the box (x0, y0, w, h): a flat top, straight sides, then two arcs that leave the
        ///     sides tangentially and meet in the point at the bottom.
        /// </summary>
        internal static bool InHeater(float x, float y, float x0, float y0, float bw, float bh)
        {
            if (bw <= 0 || bh <= 0) return false;
            float u = x - x0, v = y - y0;
            if (u < 0 || u > bw || v < 0 || v > bh) return false;
            float k = HeaterStraight * bh;
            if (v <= k) return true;
            float l = bh - k;
            float r = (bw * bw * 0.25f + l * l) / bw; // the arc through the side's foot and the point
            float cx = u < bw * 0.5f ? r : bw - r;
            float dx = u - cx, dy = v - k;
            return dx * dx + dy * dy <= r * r;
        }

        /// <summary>An outline mask of a heater shield filling a w x h image (rows top to bottom).</summary>
        public static bool[] HeaterMask(int width, int height)
        {
            var mask = new bool[width * height];
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                mask[y * width + x] = InHeater(x + 0.5f, y + 0.5f, 0, 0, width, height);
            return mask;
        }

        /// <summary>An inescutcheon's own arms, drawn once at its size and looked up per sample.</summary>
        private sealed class InnerArms
        {
            public Rgba[] Px;
            public int W, H;
            public float X0, Y0, Scale; // pixels of the inner image per pixel of the field

            public Rgba At(float x, float y)
            {
                int ix = (int)((x - X0) * Scale), iy = (int)((y - Y0) * Scale);
                ix = Math.Max(0, Math.Min(W - 1, ix));
                iy = Math.Max(0, Math.Min(H - 1, iy));
                return Px[iy * W + ix];
            }
        }

        private readonly Dictionary<Ordinary, InnerArms> inescutcheons = new Dictionary<Ordinary, InnerArms>();

        /// <summary>
        ///     Arms of their own on a small field: an inescutcheon's (heater-shaped, charges laid out as on a shield), or
        ///     whatever ordinary sits on a canton or quarter ("a canton argent charged with a cross gules").
        /// </summary>
        private void DrawInnerArms(Ordinary o)
        {
            float x0, y0, iw, ih;
            bool heater = o.Kind == OrdinaryKind.Inescutcheon;
            if (heater) InescutcheonBox(out x0, out y0, out iw, out ih);
            else
            {
                CantonBox(o, out x0, out y0, out iw);
                ih = iw;
                if (o.Sinister) x0 = w - x0 - iw;
            }
            // Drawn at least at the size it shows, and never tiny, so its details hold up when the field is small
            float scale = Math.Max(1f, 96f / Math.Max(1f, iw));
            int pw = Math.Max(8, (int)Math.Ceiling(iw * scale)), ph = Math.Max(8, (int)Math.Ceiling(ih * scale));
            var px = Render(o.Arms, pw, ph, heater ? HeaterMask(pw, ph) : null, Arrangement.Compact);
            inescutcheons[o] = new InnerArms { Px = px, W = pw, H = ph, X0 = x0, Y0 = y0, Scale = pw / Math.Max(1f, iw) };
        }

        /// <summary>
        ///     A label: a couped bar across the chief with its points hanging from it, each widening a little towards
        ///     its foot. Laid over everything (it is a mark of difference).
        /// </summary>
        private bool InLabel(Ordinary o, float x, float y, float grow)
        {
            float top = LabelTopY();
            float span = LabelSpan * unit, x0 = cxp - span * 0.5f, x1 = cxp + span * 0.5f;
            float bar = LabelBar * unit, point = LabelPoint * unit;
            if (y < top - grow || y > top + bar + point + grow || x < x0 - grow || x > x1 + grow) return false;
            if (y <= top + bar + grow) return true; // the bar
            int n = Math.Max(3, Math.Min(5, o.Points));
            float seg = span / n;
            float t = Math.Max(0f, Math.Min(1f, (y - top - bar) / point));
            float half = seg * (0.22f + 0.1f * t) + grow; // a little wider at the foot
            int i = Math.Max(0, Math.Min(n - 1, (int)((x - x0) / seg)));
            float centre = x0 + (i + 0.5f) * seg;
            return Math.Abs(x - centre) < half;
        }

        private float labelTop = -1f;

        /// <summary>
        ///     Where a label's bar starts: a little below the top, inside a bordure, and low enough that the cloth is
        ///     as wide as the label there (a round shield's rim would otherwise cut its ends off).
        /// </summary>
        private float LabelTopY()
        {
            if (labelTop >= 0) return labelTop;
            float inset = Has(OrdinaryKind.Bordure) ? BordureWidth * unit : 0f;
            float half = LabelSpan * unit * 0.5f + inset + 0.02f * unit;
            float y = 0f;
            while (y < fh * 0.4f && !(Cloth(cxp - half, y) && Cloth(cxp + half, y))) y += 1f;
            if (y >= fh * 0.4f) y = 0f;
            labelTop = Math.Max(y + 0.02f * unit, inset + LabelTop * unit);
            return labelTop;
        }

        /// <summary>A straight band: d = signed distance from its centre line, s = position along it.</summary>
        private bool Band(float d, float s, float halfWidth, LineKind lower, LineKind upper)
        {
            // Wavy, nebuly and dancetty bands keep their width: both edges move together.
            if (lower == upper && IsShifted(lower))
            {
                float dd = d - Disp(lower, s);
                return dd < halfWidth && dd > -halfWidth;
            }
            // Engrailed, invected, indented, embattled: each edge is pushed outward on its own.
            return d < halfWidth + Disp(lower, s) && d > -halfWidth - Disp(upper, s);
        }

        private static bool IsShifted(LineKind k) => k == LineKind.Wavy || k == LineKind.Nebuly || k == LineKind.Dancetty;

        private bool Segment(float x, float y, float ax, float ay, float bx, float by, float halfWidth, LineKind line)
        {
            float dx = bx - ax, dy = by - ay, len = (float)Math.Sqrt(dx * dx + dy * dy);
            dx /= len; dy /= len;
            float s = (x - ax) * dx + (y - ay) * dy;
            if (s < 0 || s > len) return false;
            float d = -(x - ax) * dy + (y - ay) * dx;
            return Band(d, s, halfWidth, line, line);
        }

        /// <summary>Signed distance from the chevron line (positive below it); legs run from the apex to the lower corners.</summary>
        private float ChevronSide(float x, float y, float shift, LineKind line)
        {
            float ax = w * 0.5f, ay = ChevronApex * fh + shift;
            float bx = x < ax ? 0 : w, by = fh + shift;
            float dx = bx - ax, dy = by - ay, len = (float)Math.Sqrt(dx * dx + dy * dy);
            float nx = -dy / len, ny = dx / len;
            if (ny < 0) { nx = -nx; ny = -ny; } // the normal that points down
            float d = (x - ax) * nx + (y - ay) * ny;
            return d - Disp(line, ChevronS(x, y));
        }

        /// <summary>Distance along a chevron leg from the apex, so line patterns follow the leg.</summary>
        private float ChevronS(float x, float y)
        {
            float ax = w * 0.5f, ay = ChevronApex * fh;
            float dx = ax, dy = fh - ay, len = (float)Math.Sqrt(dx * dx + dy * dy);
            return (Math.Abs(x - ax) * dx + (y - ay) * dy) / len;
        }

        /// <summary>How far the apex must move vertically for chevrons to sit a given distance apart.</summary>
        private float ChevronVerticalStep(float perpendicular)
        {
            float dx = w * 0.5f, dy = fh - ChevronApex * fh;
            float ny = dx / (float)Math.Sqrt(dx * dx + dy * dy);
            return perpendicular / Math.Max(0.2f, ny);
        }

        private bool InWedge(float x, float y, float x0, float x1, float tipX, float tipY, LineKind line, float grow)
        {
            if (y < (grow < 0 ? -grow : 0) || y > tipY + grow * 2.5f) return false;
            float t = y / tipY;
            float left = x0 + (tipX - x0) * t, right = x1 + (tipX - x1) * t;
            float d = Math.Min(x - left, right - x) * 0.96f; // ~perpendicular distance to the slanted sides
            return d + grow > -Disp(line, y);
        }

        /// <summary>
        ///     Distance (pixels) from each pixel to the nearest edge of the cloth: the outline mask if there is one,
        ///     else the rectangle. Two-pass chamfer transform; close enough for a bordure.
        /// </summary>
        private float[] DistanceToEdge()
        {
            const float Inf = 1e9f, A = 1f, D = 1.4142f;
            var dist = new float[w * h];
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                bool inside = outline == null || outline[y * w + x];
                // pixels outside the cloth, and the image border, are distance 0
                dist[y * w + x] = !inside ? 0 : Math.Min(Math.Min(x + 0.5f, w - x - 0.5f), Math.Min(y + 0.5f, h - y - 0.5f));
                if (inside && outline != null) dist[y * w + x] = Math.Min(dist[y * w + x], Inf);
            }
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float v = dist[y * w + x];
                if (x > 0) v = Math.Min(v, dist[y * w + x - 1] + A);
                if (y > 0)
                {
                    v = Math.Min(v, dist[(y - 1) * w + x] + A);
                    if (x > 0) v = Math.Min(v, dist[(y - 1) * w + x - 1] + D);
                    if (x < w - 1) v = Math.Min(v, dist[(y - 1) * w + x + 1] + D);
                }
                dist[y * w + x] = v;
            }
            for (int y = h - 1; y >= 0; y--)
            for (int x = w - 1; x >= 0; x--)
            {
                float v = dist[y * w + x];
                if (x < w - 1) v = Math.Min(v, dist[y * w + x + 1] + A);
                if (y < h - 1)
                {
                    v = Math.Min(v, dist[(y + 1) * w + x] + A);
                    if (x < w - 1) v = Math.Min(v, dist[(y + 1) * w + x + 1] + D);
                    if (x > 0) v = Math.Min(v, dist[(y + 1) * w + x - 1] + D);
                }
                dist[y * w + x] = v;
            }
            return dist;
        }

        // ================================================================== lines of partition

        /// <summary>
        ///     Outward displacement of an edge at position s along it, in pixels. Periods and depths are fixed
        ///     fractions of the narrow side, so a wavy line looks the same on any banner shape.
        /// </summary>
        private float Disp(LineKind kind, float s)
        {
            switch (kind)
            {
                case LineKind.Engrailed:
                {
                    float p = unit / 8f, a = p * 0.32f;
                    return a * (0.5f - Semicircle(Frac(s / p)));
                }
                case LineKind.Invected:
                {
                    float p = unit / 8f, a = p * 0.32f;
                    return -a * (0.5f - Semicircle(Frac(s / p)));
                }
                case LineKind.Indented:
                {
                    float p = unit / 8f, a = p * 0.55f;
                    return a * (Math.Abs(2 * Frac(s / p) - 1) - 0.5f);
                }
                case LineKind.Dancetty:
                {
                    float p = unit / 3f, a = p * 0.45f;
                    return a * (Math.Abs(2 * Frac(s / p) - 1) - 0.5f);
                }
                case LineKind.Wavy:
                {
                    float p = unit / 3f, a = p * 0.22f;
                    return a * 0.5f * (float)Math.Sin(2 * Math.PI * s / p);
                }
                case LineKind.Nebuly:
                {
                    // Approximation: asymmetric lobes. True nebuly overhangs, which this can't do yet.
                    float p = unit / 4f, a = p * 0.45f;
                    double th = 2 * Math.PI * s / p;
                    return a * 0.5f * (float)Math.Sin(th + 1.1 * Math.Sin(th));
                }
                case LineKind.Embattled:
                {
                    float p = unit / 6f, a = p * 0.45f;
                    return Frac(s / p) < 0.5f ? a * 0.5f : -a * 0.5f;
                }
            }
            return 0f;
        }

        private static float Semicircle(float f)
        {
            float t = 2 * f - 1;
            return (float)Math.Sqrt(Math.Max(0f, 1 - t * t));
        }

        private static float Frac(float v) => v - (float)Math.Floor(v);
        private static int Floor(float v) => (int)Math.Floor(v);
        private static int Parity(float v) => Floor(v) & 1;

        // ================================================================== tinctures and furs

        private Rgba Colour(Tincture t, float x, float y)
        {
            if (t == null) return Magenta;
            if (t.Kind == TinctureKind.Hex) return t.Hex;
            if (t.Kind == TinctureKind.Fur) return Fur(t.Name, x, y);
            if (t.Kind == TinctureKind.Tartan) return TartanAt(t.Sett, x, y);
            if (t.Kind == TinctureKind.Fretty) return Fretty(t, x, y);
            if (t.Kind == TinctureKind.Seme) return Seme(t, x, y);
            return Lexicon.Palette.TryGetValue(t.Name, out var c) ? c : Magenta;
        }

        /// <summary>Each tartan drawn once over the whole image, centred on the fess point, then looked up per sample.</summary>
        private readonly Dictionary<Sett, Rgba[]> tartans = new Dictionary<Sett, Rgba[]>();

        /// <summary>While finding edges: every tartan as its flat average colour.</summary>
        private bool flatTartans;

        private Rgba TartanAt(Sett sett, float x, float y)
        {
            if (sett == null || sett.Threads == null || sett.Threads.Length == 0) return Magenta;
            if (flatTartans) return sett.Average;
            if (!tartans.TryGetValue(sett, out var img))
            {
                img = Tartan.Draw(sett, w, h, cxp, cyp, unit / TartanThreadsAcross);
                tartans[sett] = img;
            }
            int ix = Math.Max(0, Math.Min(w - 1, (int)x)), iy = Math.Max(0, Math.Min(h - 1, (int)y));
            return img[iy * w + ix];
        }

        /// <summary>Trellis spacing: parallel bands per narrow side, on a whole field and on an ordinary or charge.</summary>
        public const float FrettyPieces = 4f, FrettedPieces = 9f;

        /// <summary>
        ///     Fretty: bendlets and bendlets sinister interlaced, centred on the fess point. At each crossing one band
        ///     goes over (alternating like a weave) and the other stops just short of it, so the base shows in a thin
        ///     gap; band edges are darkened a little so the trellis reads on any tincture.
        /// </summary>
        private Rgba Fretty(Tincture t, float x, float y)
        {
            float s = unit / (t.Fine ? FrettedPieces : FrettyPieces);
            float hw = s * 0.1f, gap = s * 0.045f, edge = Math.Max(0.8f, s * 0.025f);
            float dx = x - cxp, dy = y - cyp;
            float fa = (dx + dy) * 0.70710678f / s, fb = (dx - dy) * 0.70710678f / s;
            int ka = Floor(fa + 0.5f), kb = Floor(fb + 0.5f);
            float da = Math.Abs(fa - ka) * s, db = Math.Abs(fb - kb) * s;
            bool inA = da < hw, inB = db < hw;
            if (!inA && !inB) return Colour(t.Base, x, y);
            bool aOver = ((ka + kb) & 1) == 0;
            float d; // distance to the edge of the band shown here
            if (inA && inB) d = hw - (aOver ? da : db);
            else if (inA)
            {
                if (!aOver && db < hw + gap) return Colour(t.Base, x, y); // under the B band: the gap
                d = hw - da;
            }
            else
            {
                if (aOver && da < hw + gap) return Colour(t.Base, x, y);
                d = hw - db;
            }
            var c = Colour(t.Fret, x, y);
            return d < edge ? Mix(c, Black, 0.35f) : c;
        }

        /// <summary>Semé spacing: lattice cells per narrow side, on a whole field and on an ordinary or charge.</summary>
        public const float SemePieces = 4.5f, SemedPieces = 9f;

        /// <summary>The picture each semé charge uses (looked up once, not per sample).</summary>
        private readonly Dictionary<Charge, ChargeArt> semeArt = new Dictionary<Charge, ChargeArt>();

        /// <summary>
        ///     Semé (2026-12-14): the base strewn with small copies of a charge in a staggered lattice (a quincunx),
        ///     centred on the fess point and cut by whatever edge it meets, like a fur. Deterministic: position only.
        /// </summary>
        private Rgba Seme(Tincture t, float x, float y)
        {
            var under = Colour(t.Base, x, y);
            var ch = t.SemeOf;
            if (ch == null) return under;
            float p = unit / (t.Fine ? SemedPieces : SemePieces);
            float dx = (x - cxp) / p, dy = (y - cyp) / p;
            // Two square lattices, one offset by half a cell: the nearer point of each
            float ax = (float)Math.Round(dx), ay = (float)Math.Round(dy);
            float bx = Floor(dx) + 0.5f, by = Floor(dy) + 0.5f;
            float da = (dx - ax) * (dx - ax) + (dy - ay) * (dy - ay), db = (dx - bx) * (dx - bx) + (dy - by) * (dy - by);
            float px = da <= db ? ax : bx, py = da <= db ? ay : by;
            if (!semeArt.TryGetValue(ch, out var art))
                semeArt[ch] = art = ch.ArtKey != null ? ChargeArtLibrary.Get(ch.ArtKey) : null;
            var placed = new Placed
            {
                C = ch, X = cxp + px * p, Y = cyp + py * p, R = p * 0.21f, Art = art,
                Fallback = !ch.Drawable || ((ch.ArtKey != null || ch.PackName != null) && art == null),
            };
            return DrawOne(placed, under, 0, x, y);
        }

        private Rgba Fur(string name, float x, float y)
        {
            Rgba P(string n) => Lexicon.Palette[n];
            switch (name)
            {
                case "ermine": return ErmineSpot(x, y) ? P("sable") : P("argent");
                case "ermines": return ErmineSpot(x, y) ? P("argent") : P("sable");
                case "erminois": return ErmineSpot(x, y) ? P("sable") : P("or");
                case "pean": return ErmineSpot(x, y) ? P("or") : P("sable");
                case "vair": return VairBell(x, y, false) ? P("azure") : P("argent");
                case "counter-vair": return VairBell(x, y, true) ? P("azure") : P("argent");
                case "potent": return Potent(x, y, false) ? P("azure") : P("argent");
                case "counter-potent": return Potent(x, y, true) ? P("azure") : P("argent");
            }
            return Magenta;
        }

        /// <summary>Ermine spots in a staggered grid: a tapering tail under three dots.</summary>
        private bool ErmineSpot(float x, float y)
        {
            float cw = unit / 4f, ch = cw * 1.15f;
            int row = Floor(y / ch);
            float ox = (row & 1) == 1 ? cw * 0.5f : 0f;
            float lx = Frac((x + ox) / cw) * cw - cw * 0.5f;
            float ly = Frac(y / ch) * ch - ch * 0.5f;
            float r = cw * 0.11f;

            // three dots
            if (Dot(lx, ly, 0, -r * 3.0f, r * 0.75f) || Dot(lx, ly, -r * 1.5f, -r * 2.1f, r * 0.75f) || Dot(lx, ly, r * 1.5f, -r * 2.1f, r * 0.75f))
                return true;
            // tail: widens downward from just under the dots, with a split foot
            if (ly > -r * 1.4f && ly < r * 2.8f)
            {
                float t = (ly + r * 1.4f) / (r * 4.2f);
                float half = r * (0.35f + 1.25f * t);
                if (Math.Abs(lx) < half)
                {
                    // two notches in the foot make the three points
                    if (t > 0.75f && Math.Abs(Math.Abs(lx) - half * 0.5f) < r * 0.25f * (t - 0.75f) / 0.25f * 1.4f) return false;
                    return true;
                }
            }
            return false;
        }

        private static bool Dot(float x, float y, float cx, float cy, float r) => (x - cx) * (x - cx) + (y - cy) * (y - cy) < r * r;

        /// <summary>Vair: rows of bell shapes, azure pointing up interlocked with argent pointing down.</summary>
        private bool VairBell(float x, float y, bool counter)
        {
            float cw = unit / 4f, ch = cw * 0.8f;
            int row = Floor(y / ch);
            float t = Frac(y / ch);
            bool flip = counter && (row & 1) == 1;
            float ox = (!counter && (row & 1) == 1) ? cw * 0.5f : 0f;
            if (flip) t = 1 - t;
            float lx = Frac((x + ox) / cw) - 0.5f; // -0.5..0.5 across one bell
            // half width of the bell at height t (0 = top of row, 1 = bottom)
            float hw = t < 0.35f ? 0.18f : t < 0.55f ? 0.18f + (t - 0.35f) / 0.2f * 0.14f : t < 0.7f ? 0.32f + (t - 0.55f) / 0.15f * 0.18f : 0.5f;
            return Math.Abs(lx) < hw;
        }

        /// <summary>
        ///     Potent: in each row an azure T (bar 3/4 wide on top, stem 1/4 below) interlocks with an argent
        ///     inverted T of the same shape. Rows are offset by half a cell; counter-potent mirrors alternate rows.
        /// </summary>
        private bool Potent(float x, float y, bool counter)
        {
            float cw = unit / 4f, ch = cw * 0.6f;
            int row = Floor(y / ch);
            float t = Frac(y / ch);
            bool odd = (row & 1) == 1;
            float ox = (!counter && odd) ? cw * 0.5f : 0f;
            if (counter && odd) t = 1 - t;
            float lx = Math.Abs(Frac((x + ox) / cw) - 0.5f); // 0 at the centre of the azure T
            return t < 0.5f ? lx < 0.375f : lx < 0.125f;
        }
    }
}
