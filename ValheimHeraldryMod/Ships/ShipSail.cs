using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Jotunn.Managers;
using UnityEngine;
using ValheimHeraldryMod.Banners;
using ValheimHeraldryMod.Rendering;

namespace ValheimHeraldryMod.Ships
{
    /// <summary>
    ///     Arms on ship sails (roadmap §A4, built 2026-12-16). Every vanilla ship (Raft, Karve, Longship, Drakkar) has one
    ///     cloth sail: a skinned mesh named <c>Karve_Sail</c> driven by MagicaCloth, its UVs a flat projection onto the
    ///     rectangle u 0.015–0.985, v 0.15–0.85 of its texture, 1.70 : 1 wide. Painting = a per-ship copy of the sail's
    ///     material with our texture (the arms drawn into that rectangle); unpainted = the vanilla material. The blazon
    ///     lives in the ship's ZDO under the banners' key; the ship's owner writes it (an RPC, so painting never takes the
    ///     ship's physics away from whoever is sailing it).
    ///     <para>
    ///         Hippo's choices (2026-12-16): the Drakkar gets a whole sail (its vanilla mesh has the lower right cut away;
    ///         see <see cref="ShipSails.PrepareDrakkar"/>); the Raft's hide keeps its ragged edges and holes; Shift+E on
    ///         the mast (E there is the game's "Hold fast"). Who may paint: ward access inside a ward; outside one, only
    ///         the ship's builder; a ship with no recorded builder can't be painted outside a ward.
    ///     </para>
    /// </summary>
    public class ShipSail : MonoBehaviour
    {
        internal const string RpcSetBlazon = "ValheimHeraldryMod_SetSailBlazon";
        /// <summary>Width over height of every vanilla sail (mesh 0.0435 x 0.0256).</summary>
        internal const float DefaultAspect = 1.70f;

        private ZNetView nview;
        private Piece piece;
        private SkinnedMeshRenderer sail;
        private Material vanilla, painted;
        private Rect frame;
        private float aspect = DefaultAspect;
        private BlazonTextureCache.Shape shape;
        private uint lastRevision = uint.MaxValue;
        private int lastGeneration = -1;
        private string cacheKey;

        internal float Aspect => aspect;
        internal bool Valid => sail != null && nview != null && nview.IsValid();

        private void Awake()
        {
            nview = GetComponent<ZNetView>();
            if (nview == null || nview.GetZDO() == null) return; // the placement ghost
            nview.Register<string>(RpcSetBlazon, RPC_SetBlazon);
        }

        private void Start()
        {
            piece = GetComponent<Piece>();
            sail = ShipSails.FindSail(gameObject);
            if (sail == null || nview == null || !nview.IsValid() || ShipSails.Headless) { enabled = false; return; }
            vanilla = sail.sharedMaterial;
            frame = ShipSails.FrameOf(sail.sharedMesh);
            var size = sail.sharedMesh.bounds.size;
            if (size.y > 1e-6f && size.z > 1e-6f) aspect = Mathf.Clamp(size.z / size.y, 0.5f, 4f);

            // The Raft's hide: its texture's alpha is the sail's outline (ragged edges, holes)
            var cut = ShipSails.CutOf(vanilla);
            shape = new BlazonTextureCache.Shape
            {
                Id = "ShipSail" + (cut != null ? "_" + cut.Name : ""),
                Arrangement = Heraldry.FieldRenderer.Arrangement.Compact,
                Frame = frame,
                Cut = cut?.Alpha, CutWidth = cut?.Width ?? 0, CutHeight = cut?.Height ?? 0,
            };
            Refresh();
            InvokeRepeating(nameof(Refresh), 1f, 1f);
        }

        private void OnDestroy()
        {
            BlazonTextureCache.Release(cacheKey);
            cacheKey = null;
            if (painted != null) Destroy(painted);
        }

        /// <summary>Repaints when the stored arms (or the pack pictures) changed; the same 1 s poll as banners.</summary>
        private void Refresh()
        {
            if (!Valid) return;
            var zdo = nview.GetZDO();
            if (zdo.DataRevision == lastRevision && lastGeneration == ChargeLibrary.Generation) return;
            lastRevision = zdo.DataRevision;
            lastGeneration = ChargeLibrary.Generation;

            string text = BlazonTextureCache.Normalise(GetText());
            if (text.Length == 0)
            {
                BlazonTextureCache.Release(cacheKey);
                cacheKey = null;
                sail.sharedMaterial = vanilla;
                return;
            }

            // The arms get the resolution across the sail's width; the texture is the whole UV square around them
            int longest = HeraldryConfig.EffectiveBannerResolution();
            int innerW = longest, innerH = Mathf.Max(16, Mathf.RoundToInt(longest / aspect));
            int width = Mathf.Clamp(Mathf.RoundToInt(innerW / Mathf.Max(0.05f, frame.width)), 16, 4096);
            int height = Mathf.Clamp(Mathf.RoundToInt(innerH / Mathf.Max(0.05f, frame.height)), 16, 4096);
            string key = BlazonTextureCache.KeyFor(shape.Id, BlazonLimits.Drawable(text), width, height);
            if (key == cacheKey) return;

            var tex = BlazonTextureCache.Acquire(text, width, height, shape, out string newKey);
            BlazonTextureCache.Release(cacheKey);
            cacheKey = newKey;
            if (painted == null)
                painted = new Material(vanilla) { name = vanilla.name + "_heraldry" };
            painted.mainTexture = tex;
            // Our texture is drawn in the mesh's own UV space (the Drakkar's material stretches and mirrors its texture)
            painted.mainTextureScale = Vector2.one;
            painted.mainTextureOffset = Vector2.zero;
            sail.sharedMaterial = painted;
        }

        // ------------------------------------------------------------ the arms

        public string GetText() => Valid ? nview.GetZDO().GetString(HeraldicBanner.BlazonZdoKey, "") : "";

        /// <summary>Asks the ship's owner to store the arms (or stores them, if that's us).</summary>
        public void SetText(string text)
        {
            if (!Valid || !CanEdit(true)) return;
            if (text != null && text.Length > HeraldicBanner.MaxBlazonLength) text = text.Substring(0, HeraldicBanner.MaxBlazonLength);
            nview.InvokeRPC(RpcSetBlazon, text ?? "");
        }

        private void RPC_SetBlazon(long sender, string text)
        {
            if (!nview.IsOwner()) return;
            if (text != null && text.Length > HeraldicBanner.MaxBlazonLength) text = text.Substring(0, HeraldicBanner.MaxBlazonLength);
            nview.GetZDO().Set(HeraldicBanner.BlazonZdoKey, text ?? "");
            Refresh();
        }

        // ------------------------------------------------------------ who may paint

        /// <summary>Inside a ward: ward access. Outside: only the ship's builder; no recorded builder = nobody.</summary>
        internal bool CanEdit(bool flash) => WhyNot(flash) == null;

        /// <summary>Null if the local player may paint this sail, else why not.</summary>
        internal string WhyNot(bool flash)
        {
            var pos = transform.position;
            if (ShipSails.InsideWard(pos))
                return PrivateArea.CheckAccess(pos, 0f, flash, false) ? null : "$piece_noaccess";
            string why = null;
            long creator = piece != null ? piece.GetCreator() : 0L;
            if (creator == 0L) why = "No one is recorded as this ship's builder, so its sail can only be painted inside a ward";
            else if (!piece.IsCreator()) why = "Only this ship's builder can paint its sail (or anyone with access, inside a ward)";
            if (why != null && flash) MessageHud.instance?.ShowMessage(MessageHud.MessageType.Center, why);
            return why;
        }

        internal string DisplayName =>
            (piece != null ? Localization.instance.Localize(piece.m_name) : "Ship") + " sail";

        /// <summary>Opens the editor on this sail; greyed out while editing is locked.</summary>
        internal bool OpenEditor()
        {
            if (!Valid || !CanEdit(true)) return false;
            UI.BlazonEditor.Open(new SailTarget(this), HeraldryConfig.EditingLocked);
            return true;
        }
    }

    /// <summary>The editor's view of a sail: one rectangle, laid out like a shield.</summary>
    internal sealed class SailTarget : UI.IBlazonTarget
    {
        private readonly ShipSail sail;
        public SailTarget(ShipSail sail) { this.sail = sail; }

        public string Title => sail.DisplayName;
        public string ApplyLabel => "Apply";
        public bool IsAlive => sail != null && sail.Valid;
        public float Aspect => sail != null ? sail.Aspect : ShipSail.DefaultAspect;
        public float[] OutlineUV => null; // the whole rectangle (the Raft's hide edges aren't shown in the preview)
        public int[] OutlineTriangles => null;
        public float HiddenTop => 0f;
        public Heraldry.FieldRenderer.Arrangement Arrangement => Heraldry.FieldRenderer.Arrangement.Compact;
        public float CentreU => -1f;
        public float CentreV => -1f;
        public IList<string> Choices => null;
        public IList<Sprite> ChoiceIcons => null;
        public int Chosen => -1;
        public string Choose(int index) => GetText();
        public IList<int> Patterns => null;
        public int Pattern => 1;
        public string ChoosePattern(int number) => GetText();
        public string Blocked => null;
        public bool CostsPaint => HeraldryConfig.PaintCostsOnBanners;
        public string GetText() => sail.GetText();

        public string Apply(string text)
        {
            sail.SetText(text);
            return null;
        }
    }

    /// <summary>Finding sails, the Drakkar's whole sail, the hide's outline, and the Shift+E on the mast.</summary>
    [HarmonyPatch]
    internal static class ShipSails
    {
        /// <summary>The mast's "Hold fast" seat; Shift+E on it paints the sail.</summary>
        private const string HoldFast = "$ship_holdfast";
        private static readonly string[] SailMeshes = { "Karve_Sail", "Drakkar_Sail" };

        internal static bool Headless => SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null;

        public static void Init()
        {
            // Every time the menu loads (the prefabs are the game's own assets, so this is idempotent)
            PrefabManager.OnVanillaPrefabsAvailable += PrepareDrakkar;
        }

        /// <summary>The ship's cloth sail: a skinned mesh named Karve_Sail with one of the game's sail meshes.</summary>
        internal static SkinnedMeshRenderer FindSail(GameObject ship) =>
            ship.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .FirstOrDefault(r => r.name == "Karve_Sail" && r.sharedMesh != null && SailMeshes.Contains(r.sharedMesh.name) && r.gameObject.activeInHierarchy)
            ?? ship.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .FirstOrDefault(r => r.name == "Karve_Sail" && r.sharedMesh != null && SailMeshes.Contains(r.sharedMesh.name));

        // ------------------------------------------------------------ the sail's place in its texture

        private static readonly Rect VanillaFrame = Rect.MinMaxRect(0.014667f, 0.152503f, 0.985333f, 0.847497f);
        private static readonly Dictionary<Mesh, Rect> frames = new Dictionary<Mesh, Rect>();

        /// <summary>The rectangle of the texture the sail's UVs cover (from the mesh; the vanilla values if it can't be read).</summary>
        internal static Rect FrameOf(Mesh mesh)
        {
            if (mesh == null) return VanillaFrame;
            if (frames.TryGetValue(mesh, out var r)) return r;
            r = VanillaFrame;
            try
            {
                var uv = mesh.uv;
                if (uv != null && uv.Length > 2)
                {
                    float u0 = uv.Min(p => p.x), u1 = uv.Max(p => p.x), v0 = uv.Min(p => p.y), v1 = uv.Max(p => p.y);
                    if (u1 - u0 > 0.05f && v1 - v0 > 0.05f) r = Rect.MinMaxRect(u0, v0, u1, v1);
                }
            }
            catch (Exception) { /* not readable: the vanilla rectangle */ }
            frames[mesh] = r;
            return r;
        }

        // ------------------------------------------------------------ textures read back from the GPU

        /// <summary>A texture's pixels, rows top to bottom (via a render texture, so unreadable textures work too).</summary>
        private static Color32[] ReadPixels(Texture tex, int w, int h)
        {
            var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var previous = RenderTexture.active;
            try
            {
                Graphics.Blit(tex, rt);
                RenderTexture.active = rt;
                var copy = new Texture2D(w, h, TextureFormat.RGBA32, false);
                copy.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                copy.Apply();
                var bottomUp = copy.GetPixels32();
                UnityEngine.Object.Destroy(copy);
                var topDown = new Color32[w * h];
                for (int y = 0; y < h; y++) Array.Copy(bottomUp, (h - 1 - y) * w, topDown, y * w, w);
                return topDown;
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(rt);
            }
        }

        internal sealed class CutOut
        {
            public string Name;
            public byte[] Alpha;
            public int Width, Height;
        }

        private static readonly Dictionary<Texture, CutOut> cuts = new Dictionary<Texture, CutOut>();

        /// <summary>
        ///     The sail texture's own outline, if it has see-through parts (the Raft's hide); null for plain cloth and
        ///     for the Drakkar's prepared texture (its tear is only for the unpainted sail).
        /// </summary>
        internal static CutOut CutOf(Material m)
        {
            var tex = m != null ? m.mainTexture : null;
            if (tex == null || tex == drakkarTexture) return null;
            if (cuts.TryGetValue(tex, out var c)) return c;
            c = null;
            try
            {
                int w = Mathf.Clamp(tex.width, 16, 1024), h = Mathf.Clamp(tex.height, 16, 1024);
                var px = InMeshSpace(m, w, h);
                var alpha = new byte[px.Length];
                int clear = 0;
                for (int i = 0; i < px.Length; i++) { alpha[i] = px[i].a; if (px[i].a < 128) clear++; }
                if (clear > 0) c = new CutOut { Name = tex.name, Alpha = alpha, Width = w, Height = h };
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[Heraldry] Couldn't read the sail texture '{tex.name}': {ex.Message}");
            }
            cuts[tex] = c;
            return c;
        }

        // ------------------------------------------------------------ the Drakkar's whole sail

        private static Texture2D drakkarTexture;

        /// <summary>
        ///     The Drakkar's sail mesh is the Karve's rectangle with the lower right cut away (same bones, bind poses, size
        ///     and UVs otherwise; its 48 vertices are a subset of the Karve's 63). So that a painted Drakkar can have a
        ///     whole sail, every Drakkar gets the Karve's mesh, and its MagicaCloth the Karve's vertex selection (which
        ///     vertices hang from the yard and which move). Unpainted Drakkars keep the vanilla look: their texture is the
        ///     vanilla one with the missing corner made see-through. Done on the prefab, before any cloth is built. If
        ///     anything here can't be read, the Drakkar is left as it is (arms then show on the torn sail).
        /// </summary>
        internal static void PrepareDrakkar()
        {
            if (Headless) return;
            try
            {
                var drakkar = PrefabManager.Instance.GetPrefab("VikingShip_Ashlands");
                var karve = PrefabManager.Instance.GetPrefab("Karve");
                if (drakkar == null || karve == null) return;
                var dSail = FindSail(drakkar);
                var kSail = FindSail(karve);
                if (dSail == null || kSail == null) return;
                if (dSail.sharedMesh == kSail.sharedMesh) return; // already done (the menu loaded again)
                if (dSail.sharedMesh.name != "Drakkar_Sail" || kSail.sharedMesh.name != "Karve_Sail") return;

                var dCloth = ClothOf(dSail);
                var kCloth = ClothOf(kSail);
                if (dCloth == null || kCloth == null) { Jotunn.Logger.LogWarning("[Heraldry] Drakkar sail: no cloth found; left as it is."); return; }

                // The unpainted look: the vanilla texture with what the old mesh didn't cover made see-through
                var oldMesh = dSail.sharedMesh;
                var material = dSail.sharedMaterial;
                if (drakkarTexture == null)
                    drakkarTexture = CutToMesh(material, oldMesh);
                if (drakkarTexture == null) return;

                // The Karve's vertex selection for the Karve's mesh (same space: both cloths' meshes sit at scale 100)
                var sel = SelectionOf(kCloth);
                if (sel == null) { Jotunn.Logger.LogWarning("[Heraldry] Drakkar sail: couldn't copy the cloth selection; left as it is."); return; }
                var clone = sel.GetType().GetMethod("Clone")?.Invoke(sel, null) ?? sel;
                if (!SetSelection(dCloth, clone)) return;
                // The cloth's saved set-up data was made for the 48-vertex mesh; left in place, MagicaCloth runs the new
                // 63-vertex mesh with it and the sail comes out torn and scrambled (2026-12-16, first test). Cleared, it
                // works the set-up out from the mesh it actually has when the ship spawns.
                if (!ClearInitData(dCloth)) { Jotunn.Logger.LogWarning("[Heraldry] Drakkar sail: couldn't clear the cloth's saved set-up; left as it is."); return; }

                var newMaterial = new Material(material)
                {
                    name = material.name + "_whole", mainTexture = drakkarTexture,
                    mainTextureScale = Vector2.one, mainTextureOffset = Vector2.zero, // baked into drakkarTexture
                };
                dSail.sharedMesh = kSail.sharedMesh;
                dSail.localBounds = kSail.localBounds;
                dSail.sharedMaterial = newMaterial;
                Jotunn.Logger.LogInfo("[Heraldry] Drakkar: whole sail mesh in place (unpainted sails look as before).");
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[Heraldry] Drakkar sail couldn't be prepared ({ex.Message}); painted Drakkars show the arms on the torn sail.");
            }
        }

        private static Component ClothOf(SkinnedMeshRenderer sail)
        {
            for (var t = sail.transform; t != null; t = t.parent)
            {
                var c = t.GetComponents<Component>().FirstOrDefault(x => x != null && x.GetType().Name == "MagicaCloth");
                if (c != null) return c;
            }
            return null;
        }

        private static object SelectionOf(Component cloth)
        {
            var sd2 = cloth.GetType().GetMethod("GetSerializeData2", BindingFlags.Public | BindingFlags.Instance)?.Invoke(cloth, null);
            return sd2?.GetType().GetField("selectionData")?.GetValue(sd2);
        }

        private static bool ClearInitData(Component cloth)
        {
            var sd2 = cloth.GetType().GetMethod("GetSerializeData2", BindingFlags.Public | BindingFlags.Instance)?.Invoke(cloth, null);
            var init = sd2?.GetType().GetField("initData")?.GetValue(sd2);
            if (init == null) return true; // nothing saved: built at runtime anyway
            var clear = init.GetType().GetMethod("Clear", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
            if (clear == null) return false;
            clear.Invoke(init, null);
            return true;
        }

        private static bool SetSelection(Component cloth, object selection)
        {
            var sd2 = cloth.GetType().GetMethod("GetSerializeData2", BindingFlags.Public | BindingFlags.Instance)?.Invoke(cloth, null);
            var field = sd2?.GetType().GetField("selectionData");
            if (field == null) return false;
            field.SetValue(sd2, selection);
            return true;
        }

        /// <summary>
        ///     The material's texture as the mesh sees it, in the mesh's own UV space (rows top to bottom): the material's
        ///     tiling and offset applied, wrapping as the texture does, bilinear. The Drakkar's material shows its texture
        ///     mirrored and stretched (scale -1, 1.27, offset 0, -0.13), which the first two tests missed (2026-12-16):
        ///     our clamped textures then showed only their left edge, and the unpainted sail its see-through border.
        /// </summary>
        private static Color32[] InMeshSpace(Material m, int w, int h)
        {
            var tex = m.mainTexture;
            int sw = tex.width, sh = tex.height;
            var src = ReadPixels(tex, sw, sh);
            Vector2 scale = m.mainTextureScale, offset = m.mainTextureOffset;
            bool repeatU = tex.wrapModeU != TextureWrapMode.Clamp, repeatV = tex.wrapModeV != TextureWrapMode.Clamp;
            var dst = new Color32[w * h];
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float u = (x + 0.5f) / w * scale.x + offset.x;
                float v = (1f - (y + 0.5f) / h) * scale.y + offset.y;
                dst[y * w + x] = Bilinear(src, sw, sh, u, v, repeatU, repeatV);
            }
            return dst;
        }

        private static Color32 Bilinear(Color32[] src, int sw, int sh, float u, float v, bool repeatU, bool repeatV)
        {
            float fx = u * sw - 0.5f, fy = (1f - v) * sh - 0.5f; // texel space, rows from the top
            int x0 = Mathf.FloorToInt(fx), y0 = Mathf.FloorToInt(fy);
            float tx = fx - x0, ty = fy - y0;
            int Wrap(int i, int n, bool repeat) => repeat ? ((i % n) + n) % n : Mathf.Clamp(i, 0, n - 1);
            int xa = Wrap(x0, sw, repeatU), xb = Wrap(x0 + 1, sw, repeatU), ya = Wrap(y0, sh, repeatV), yb = Wrap(y0 + 1, sh, repeatV);
            Color c = Color.Lerp(Color.Lerp(src[ya * sw + xa], src[ya * sw + xb], tx), Color.Lerp(src[yb * sw + xa], src[yb * sw + xb], tx), ty);
            return c;
        }

        /// <summary>
        ///     The material's texture in the mesh's UV space with everything outside the mesh's UV triangles see-through
        ///     (4 x 4 samples per pixel).
        /// </summary>
        private static Texture2D CutToMesh(Material material, Mesh mesh)
        {
            var source = material != null ? material.mainTexture : null;
            if (source == null || mesh == null) return null;
            Vector2[] uv; int[] tris;
            try { uv = mesh.uv; tris = mesh.triangles; }
            catch (Exception) { return null; }
            if (uv == null || uv.Length == 0 || tris == null || tris.Length < 3) return null;

            int w = Mathf.Clamp(Mathf.Max(source.width, 512), 16, 1024), h = Mathf.Clamp(Mathf.Max(source.height, 512), 16, 1024);
            var px = InMeshSpace(material, w, h); // top to bottom
            var cover = new float[w * h];
            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                Vector2 a = Px(uv[tris[t]]), b = Px(uv[tris[t + 1]]), c = Px(uv[tris[t + 2]]);
                int x0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x))) - 1), x1 = Mathf.Min(w - 1, Mathf.CeilToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x))) + 1);
                int y0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.y, Mathf.Min(b.y, c.y))) - 1), y1 = Mathf.Min(h - 1, Mathf.CeilToInt(Mathf.Max(a.y, Mathf.Max(b.y, c.y))) + 1);
                for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    int n = 0;
                    for (int sy = 0; sy < 4; sy++)
                    for (int sx = 0; sx < 4; sx++)
                        if (Inside(new Vector2(x + (sx + 0.5f) / 4f, y + (sy + 0.5f) / 4f), a, b, c)) n++;
                    if (n > 0) cover[y * w + x] = Mathf.Max(cover[y * w + x], n / 16f);
                }
            }
            // Triangles sharing an edge each cover part of a pixel: close the hairline gaps along inner edges
            var bottomUp = new Color32[w * h];
            int before = 0, after = 0;
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float k = cover[y * w + x];
                if (k > 0f && k < 1f && Neighbours(cover, x, y, w, h) >= 1f) k = 1f;
                var p = px[y * w + x];
                var a = (byte)(p.a * k);
                if (p.a >= 128) before++; // within the vanilla texture as the old mesh saw it
                if (a >= 128) after++;
                bottomUp[(h - 1 - y) * w + x] = new Color32(p.r, p.g, p.b, a);
            }
            Jotunn.Logger.LogInfo($"[Heraldry] Drakkar sail texture: {100f * before / (w * h):0}% opaque as the sail maps it, {100f * after / (w * h):0}% inside the old sail's shape.");
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, true) { name = source.name + "_whole", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, anisoLevel = 4 };
            tex.SetPixels32(bottomUp);
            tex.Apply(true, true);
            UnityEngine.Object.DontDestroyOnLoad(tex);
            return tex;

            Vector2 Px(Vector2 p) => new Vector2(p.x * w, (1f - p.y) * h);
        }

        private static float Neighbours(float[] cover, int x, int y, int w, int h)
        {
            // Covered on both sides (left/right or up/down) = an inner edge, not the outline
            float L = x > 0 ? cover[y * w + x - 1] : 0f, R = x < w - 1 ? cover[y * w + x + 1] : 0f;
            float U = y > 0 ? cover[(y - 1) * w + x] : 0f, D = y < h - 1 ? cover[(y + 1) * w + x] : 0f;
            return Mathf.Max(Mathf.Min(L, R), Mathf.Min(U, D));
        }

        private static bool Inside(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            float d1 = (p.x - b.x) * (a.y - b.y) - (a.x - b.x) * (p.y - b.y);
            float d2 = (p.x - c.x) * (b.y - c.y) - (b.x - c.x) * (p.y - c.y);
            float d3 = (p.x - a.x) * (c.y - a.y) - (c.x - a.x) * (p.y - a.y);
            bool neg = d1 < 0 || d2 < 0 || d3 < 0, pos = d1 > 0 || d2 > 0 || d3 > 0;
            return !(neg && pos);
        }

        // ------------------------------------------------------------ wards

        private static readonly FieldInfo AllAreas = AccessTools.Field(typeof(PrivateArea), "m_allAreas");
        private static readonly MethodInfo IsEnabled = AccessTools.Method(typeof(PrivateArea), "IsEnabled");
        private static readonly MethodInfo IsInside = AccessTools.Method(typeof(PrivateArea), "IsInside", new[] { typeof(Vector3), typeof(float) });

        /// <summary>Inside an active ward (whoever's)?</summary>
        internal static bool InsideWard(Vector3 point)
        {
            var areas = AllAreas?.GetValue(null) as List<PrivateArea>;
            if (areas == null || IsEnabled == null || IsInside == null)
                return true; // can't tell: treat as warded, so ward access decides (the vanilla rule)
            foreach (var a in areas)
                if (a != null && (bool)IsEnabled.Invoke(a, null) && (bool)IsInside.Invoke(a, new object[] { point, 0f }))
                    return true;
            return false;
        }

        // ------------------------------------------------------------ patches

        [HarmonyPatch(typeof(Ship), "Awake"), HarmonyPostfix]
        private static void AddSail(Ship __instance)
        {
            if (Headless || __instance.GetComponent<ShipSail>() != null) return;
            if (FindSail(__instance.gameObject) == null) return; // a modded ship without the game's sail
            __instance.gameObject.AddComponent<ShipSail>();
        }

        /// <summary>The ship's sail if <paramref name="go"/> is its mast's "Hold fast".</summary>
        internal static ShipSail OnMast(GameObject go)
        {
            if (go == null) return null;
            var chair = go.GetComponentInParent<Chair>();
            if (chair == null || chair.m_name != HoldFast) return null;
            return chair.GetComponentInParent<ShipSail>();
        }

        /// <summary>Shift+E (the game's alternative use) on the mast: paint the sail instead of holding fast.</summary>
        [HarmonyPatch(typeof(Player), "Interact", typeof(GameObject), typeof(bool), typeof(bool)), HarmonyPrefix]
        private static bool AltUse(GameObject __0, bool __1, bool __2) // (go, hold, alt), by position
        {
            if (!__2 || __1 || !HeraldryConfig.EditKeyIsAltUse) return true;
            var sail = OnMast(__0);
            if (sail == null) return true;
            sail.OpenEditor();
            return false;
        }

        /// <summary>From the plugin's Update: the edit key, when it isn't the game's own Shift+E.</summary>
        internal static void CheckAlternativeKey()
        {
            if (HeraldryConfig.EditKeyIsAltUse) return;
            var player = Player.m_localPlayer;
            if (player == null || UI.BlazonEditor.IsOpen || global::Console.IsVisible() || Chat.instance?.HasFocus() == true ||
                InventoryGui.IsVisible() || Menu.IsVisible() || TextInput.IsVisible()) return;
            var mod = HeraldryConfig.EditModifier;
            if (mod != KeyCode.None && !ZInput.GetKey(mod, false)) return;
            if (!ZInput.GetKeyDown(HeraldryConfig.EditKey, false)) return;
            OnMast(player.GetHoverObject())?.OpenEditor();
        }

        /// <summary>The hint under "Hold fast": the sail's arms and the key that paints them.</summary>
        [HarmonyPatch(typeof(Hud), "UpdateCrosshair"), HarmonyPostfix]
        private static void Hint(Hud __instance, Player __0)
        {
            var sail = OnMast(__0?.GetHoverObject());
            var label = __instance.m_hoverName;
            if (sail == null || label == null || string.IsNullOrEmpty(label.text) || label.text.Contains(sail.DisplayName + ":")) return;
            string arms = sail.GetText();
            string shown = string.IsNullOrEmpty(arms) ? "<i>unpainted</i>" : $"\"{TextArt.ForDisplay(Heraldry.BlazonText.Visible(arms))}\"";
            string key = HeraldryConfig.EditModifier == KeyCode.None ? HeraldryConfig.EditKey.ToString()
                : HeraldryConfig.EditModifier.ToString().Replace("Left", "").Replace("Right", "") + "+" + HeraldryConfig.EditKey;
            string why = sail.WhyNot(false);
            string action = why != null ? $"<color=#a0a0a0>{Localization.instance.Localize(why)}</color>"
                : $"[<color=yellow><b>{key}</b></color>] " + (HeraldryConfig.EditingLocked ? "View arms" : "Paint sail");
            label.text += $"\n{sail.DisplayName}: {shown}\n{action}";
        }
    }
}
