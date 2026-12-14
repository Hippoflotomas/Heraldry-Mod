using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Jotunn.Managers;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using ValheimHeraldryMod.Heraldry;
using ValheimHeraldryMod.Rendering;

namespace ValheimHeraldryMod.UI
{
    /// <summary>
    ///     Saved arms as pictures, and exporting (roadmap §A2, 2026-12-14). The editor keeps a name box and "Save as";
    ///     "Load" opens a window over it with a grid of tiles: the arms on a heater, the name above. Guild arms (from the
    ///     API's arms providers) come first with the gold mod icon and no bin or star, then the starred ones, then the
    ///     rest as saved. Click picks a tile, double-click or Load puts it in the text box (Apply still needed), the bin
    ///     asks "Sure?" until the mouse leaves the tile, and hovering shows the full name and blazon.
    /// </summary>
    internal partial class BlazonEditor
    {
        private const float SavedW = 700, SavedH = 640;
        private const int GridColumns = 4;
        private const float TileW = 150, TileH = 178, NameH = 24;
        private const int ThumbH = 140, ThumbW = 117; // a heater: height 1.2 x width
        private const float IconSize = 24;
        private const float DoubleClick = 0.4f;

        private GameObject savedLayer;
        private RectTransform savedGrid, savedViewport;
        private ScrollRect savedScroll;
        private Text savedHint, savedTip, emptyText;
        private Dropdown exportShape;
        private static int exportShapeChoice; // remembered while the game runs
        private readonly List<Tile> tiles = new List<Tile>();
        private Tile selected, hovered;
        private float lastClickTime;
        private Tile lastClicked;

        // Thumbnails: one render at a time, only for tiles in view, kept per blazon
        private static readonly Dictionary<string, Texture2D> thumbs = new Dictionary<string, Texture2D>();
        private static bool[] thumbMask;
        private Task<Rgba[]> thumbJob;
        private string thumbKey;

        private sealed class Tile
        {
            public string Name, Blazon;
            public SavedBlazons.Entry Saved; // null = guild arms
            public bool Missing;
            public GameObject Go;
            public RawImage Picture;
            public Outline Frame;
            public Image Star;
            public GameObject Bin, Sure;
            public string Key;
        }

        /// <summary>Hover and click on a tile, handed to the editor.</summary>
        private sealed class TileEvents : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, IPointerClickHandler
        {
            public System.Action Enter, Exit, Click;
            public void OnPointerEnter(PointerEventData e) => Enter?.Invoke();
            public void OnPointerExit(PointerEventData e) => Exit?.Invoke();
            public void OnPointerClick(PointerEventData e) { if (e.button == PointerEventData.InputButton.Left) Click?.Invoke(); }
        }

        public bool SavedOpen => savedLayer != null && savedLayer.activeSelf;

        // ================================================================== the editor's own rows

        /// <summary>The bottom rows of the editor: save under a name, open the Load window, export.</summary>
        private void BuildSaveAndExport()
        {
            var gui = GUIManager.Instance;
            var nameGo = gui.CreateInputField(panel.transform, new Vector2(0, 1), new Vector2(0, 1), Vector2.zero,
                InputField.ContentType.Standard, "name to save as", 16, 300, 34);
            Place(nameGo.GetComponent<RectTransform>(), RightX, SaveRowY + 2, 300, 34);
            saveName = nameGo.GetComponent<InputField>();
            saveName.characterLimit = 40;
            AddButton("Save as", RightX + 310, SaveRowY, 130, 38, SaveCurrent);
            AddButton("Load…", RightX + 450, SaveRowY, 130, 38, OpenSaved);

            AddButton("Export image", RightX, ExportRowY, 160, 38, ExportImage);
            var shapeGo = gui.CreateDropDown(panel.transform, new Vector2(0, 1), new Vector2(0, 1), Vector2.zero, DropdownFont, 170, BasicRowH);
            Place(shapeGo.GetComponent<RectTransform>(), RightX + 170, ExportRowY + 3, 170, BasicRowH);
            exportShape = shapeGo.GetComponent<Dropdown>();
            exportShape.ClearOptions();
            exportShape.AddOptions(ArmsExport.ShapeNames.ToList());
            exportShape.value = exportShapeChoice;
            exportShape.onValueChanged.AddListener(i => exportShapeChoice = i);
            AddButton("Copy text", RightX + 350, ExportRowY, 140, 38, CopyText);
        }

        private void SaveCurrent()
        {
            string blazon = StoredText();
            if (blazon.Length == 0) { status.text = "Nothing to save."; return; }
            string name = (saveName.text ?? "").Trim();
            if (name.Length == 0) name = SavedBlazons.SuggestName(BlazonText.Visible(blazon));
            bool replaced = SavedBlazons.Put(name, blazon);
            status.text = replaced ? $"Updated '{name}'." : $"Saved '{name}'.";
            saveName.text = "";
        }

        private void CopyText()
        {
            status.text = ArmsExport.CopyText(StoredText()) ? "Blazon copied to the clipboard." : "Nothing to copy.";
        }

        private void ExportImage()
        {
            string stored = StoredText();
            if (stored.Length == 0) { status.text = "Nothing to export."; return; }
            var shape = target == null ? null : new ArmsExport.Shape
            {
                Aspect = target.Aspect, UV = target.OutlineUV, Triangles = target.OutlineTriangles, HiddenTop = target.HiddenTop,
                Arrangement = target.Arrangement, CentreU = target.CentreU, CentreV = target.CentreV,
            };
            string name = (saveName.text ?? "").Trim();
            status.text = "Exporting…";
            ArmsExport.ExportImage(stored, name, (ArmsExport.ShapeKind)exportShapeChoice, shape, (path, error) =>
            {
                if (status == null) return;
                status.text = path != null
                    ? $"Saved {Path.GetFileName(path)} in Documents\\ValheimHeraldryMod\\Exports."
                    : $"<color=#f04a40>Export failed: {error}.</color>";
                if (path != null) Jotunn.Logger.LogInfo($"[Heraldry] Exported the arms to {path}");
            });
        }

        // ================================================================== the Load window

        private void BuildSavedWindow()
        {
            var gui = GUIManager.Instance;

            // A dark layer over the whole editor: the window is the only thing that takes clicks while it's open
            savedLayer = new GameObject("SavedArms", typeof(RectTransform), typeof(Image));
            savedLayer.transform.SetParent(panel.transform, false);
            var layerRt = savedLayer.GetComponent<RectTransform>();
            layerRt.anchorMin = Vector2.zero; layerRt.anchorMax = Vector2.one;
            layerRt.offsetMin = layerRt.offsetMax = Vector2.zero;
            savedLayer.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0.55f);

            var window = gui.CreateWoodpanel(savedLayer.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, SavedW, SavedH, false);
            var w = window.transform;
            Label("Saved arms", 24, 16, 400, 36, 24, gui.ValheimOrange, w);

            var scroll = gui.CreateScrollView(w, false, true, 8f, 4f, ColorBlock.defaultColorBlock, new Color(0, 0, 0, 0.3f), SavedW - 40, SavedH - 140);
            Place(scroll.GetComponent<RectTransform>(), 20, 60, SavedW - 40, SavedH - 140);
            savedScroll = scroll.GetComponentInChildren<ScrollRect>();
            savedViewport = savedScroll.viewport;
            savedGrid = scroll.transform.Find("Scroll View/Viewport/Content") as RectTransform;
            var oldLayout = savedGrid.GetComponent<VerticalLayoutGroup>();
            if (oldLayout != null) DestroyImmediate(oldLayout);
            var grid = savedGrid.gameObject.AddComponent<GridLayoutGroup>();
            grid.cellSize = new Vector2(TileW, TileH);
            grid.spacing = new Vector2(10, 10);
            grid.padding = new RectOffset(10, 10, 10, 10);
            grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            grid.constraintCount = GridColumns;
            grid.childAlignment = TextAnchor.UpperLeft;
            var fitter = savedGrid.GetComponent<ContentSizeFitter>() ?? savedGrid.gameObject.AddComponent<ContentSizeFitter>();
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            emptyText = Label("Nothing saved yet. Type a name under the blazon and press Save as.", 40, 80, SavedW - 80, 60, 17, Beige, w);
            emptyText.alignment = TextAnchor.UpperLeft;

            AddButton("Load", 20, SavedH - 66, 150, 40, LoadSelected, w);
            AddButton("Cancel", 180, SavedH - 66, 150, 40, CloseSaved, w);
            savedHint = Label("", 345, SavedH - 58, SavedW - 365, 28, 15, Beige, w);
            savedHint.supportRichText = true;

            // Full name and blazon on hover, last so it draws over the tiles
            var tipGo = new GameObject("SavedTip", typeof(RectTransform), typeof(Image));
            tipGo.transform.SetParent(savedLayer.transform, false);
            tipGo.GetComponent<Image>().color = new Color(0.08f, 0.06f, 0.05f, 0.95f);
            tipGo.GetComponent<Image>().raycastTarget = false;
            var tipText = new GameObject("Text", typeof(RectTransform), typeof(Text));
            tipText.transform.SetParent(tipGo.transform, false);
            savedTip = tipText.GetComponent<Text>();
            gui.ApplyTextStyle(savedTip, gui.AveriaSerifBold, Color.white, 15, false);
            savedTip.raycastTarget = false;
            savedTip.supportRichText = true;
            savedTip.horizontalOverflow = HorizontalWrapMode.Wrap;
            savedTip.verticalOverflow = VerticalWrapMode.Overflow;
            savedTip.alignment = TextAnchor.UpperLeft;
            tipGo.SetActive(false);

            savedLayer.SetActive(false);
        }

        private void OpenSaved()
        {
            if (savedLayer == null) BuildSavedWindow();
            choiceList.SetActive(false);
            tooltip.transform.parent.gameObject.SetActive(false);
            savedLayer.SetActive(true);
            savedLayer.transform.SetAsLastSibling();
            savedHint.text = readOnly ? Locked : "Double-click a tile to load it.";
            if (thumbs.Count > 300) ClearThumbs();
            FillSaved();
            savedScroll.verticalNormalizedPosition = 1f;
        }

        private void CloseSaved()
        {
            if (savedLayer == null) return;
            savedLayer.SetActive(false);
            savedTip.transform.parent.gameObject.SetActive(false);
            hovered = selected = lastClicked = null;
        }

        /// <summary>(Re)builds the tiles: guild arms, then the starred, then the rest in saved order.</summary>
        private void FillSaved()
        {
            foreach (Transform child in savedGrid) { child.gameObject.SetActive(false); Destroy(child.gameObject); } // out of the layout now
            tiles.Clear();
            hovered = selected = lastClicked = null;
            savedTip.transform.parent.gameObject.SetActive(false);

            foreach (var kv in Api.ApiRegistry.SuggestedArms())
                AddTile(new Tile { Name = kv.Key, Blazon = kv.Value });
            foreach (var e in SavedBlazons.All.Where(e => e.favourite))
                AddTile(new Tile { Name = e.name, Blazon = e.blazon, Saved = e });
            foreach (var e in SavedBlazons.All.Where(e => !e.favourite))
                AddTile(new Tile { Name = e.name, Blazon = e.blazon, Saved = e });
            emptyText.gameObject.SetActive(tiles.Count == 0);
        }

        private void AddTile(Tile t)
        {
            var gui = GUIManager.Instance;
            t.Missing = HasMissingCharges(t.Blazon);
            t.Key = ThumbKey(t.Blazon);

            t.Go = new GameObject("Tile", typeof(RectTransform), typeof(Image), typeof(Outline));
            t.Go.transform.SetParent(savedGrid, false);
            t.Go.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0.35f);
            t.Frame = t.Go.GetComponent<Outline>();
            t.Frame.effectDistance = new Vector2(1.5f, -1.5f);
            var tr = t.Go.transform;

            var name = Label(Shorten(t.Name ?? "", 17), 4, 3, TileW - 8, NameH, 14, t.Saved == null ? new Color(1f, 0.8f, 0.25f) : Color.white, tr);
            name.alignment = TextAnchor.MiddleCenter;

            var pic = new GameObject("Arms", typeof(RectTransform), typeof(RawImage));
            pic.transform.SetParent(tr, false);
            t.Picture = pic.GetComponent<RawImage>();
            t.Picture.raycastTarget = false;
            Place(t.Picture.rectTransform, (TileW - ThumbW) / 2f, NameH + 6, ThumbW, ThumbH);
            if (thumbs.TryGetValue(t.Key, out var tex) && tex != null) t.Picture.texture = tex;
            else t.Picture.color = new Color(1, 1, 1, 0); // nothing until it's drawn

            if (t.Saved == null)
            {
                var mark = Icon(tr, 4, NameH + 4, IconSize);
                mark.sprite = UiIcons.Guild;
            }
            else
            {
                var starGo = new GameObject("Star", typeof(RectTransform), typeof(Image), typeof(Button));
                starGo.transform.SetParent(tr, false);
                Place(starGo.GetComponent<RectTransform>(), TileW - IconSize - 4, NameH + 4, IconSize, IconSize);
                t.Star = starGo.GetComponent<Image>();
                t.Star.sprite = UiIcons.Star;
                t.Star.preserveAspect = true;
                var starButton = starGo.GetComponent<Button>();
                starButton.transition = Selectable.Transition.None;
                starButton.onClick.AddListener(() => ToggleFavourite(t));

                t.Bin = new GameObject("Bin", typeof(RectTransform), typeof(Image), typeof(Button));
                t.Bin.transform.SetParent(tr, false);
                Place(t.Bin.GetComponent<RectTransform>(), TileW - IconSize - 4, TileH - IconSize - 4, IconSize, IconSize);
                var binImage = t.Bin.GetComponent<Image>();
                binImage.sprite = UiIcons.Bin;
                binImage.preserveAspect = true;
                var binButton = t.Bin.GetComponent<Button>();
                binButton.transition = Selectable.Transition.None;
                binButton.onClick.AddListener(() => { t.Bin.SetActive(false); t.Sure.SetActive(true); });

                t.Sure = gui.CreateButton("Sure?", tr, new Vector2(0, 1), new Vector2(0, 1), Vector2.zero, 70, 28);
                Place(t.Sure.GetComponent<RectTransform>(), TileW - 74, TileH - 32, 70, 28);
                var sureText = t.Sure.GetComponentInChildren<Text>();
                sureText.fontSize = 14;
                sureText.color = new Color(1f, 0.45f, 0.4f);
                t.Sure.GetComponent<Button>().onClick.AddListener(() => DeleteSaved(t));
                t.Sure.SetActive(false);
            }

            if (t.Missing)
            {
                var warn = Icon(tr, 4, TileH - IconSize, 20);
                warn.sprite = UiIcons.Warning;
            }

            var events = t.Go.AddComponent<TileEvents>();
            events.Enter = () => { hovered = t; ShowTileState(t); };
            events.Exit = () =>
            {
                if (hovered == t) hovered = null;
                if (t.Sure != null && t.Sure.activeSelf) { t.Sure.SetActive(false); t.Bin.SetActive(true); } // moved off: no delete
                ShowTileState(t);
            };
            events.Click = () => ClickTile(t);

            tiles.Add(t);
            ShowTileState(t);
        }

        /// <summary>The frame (picked = orange), the star (gold when starred, dim on hover otherwise) and the bin (on hover).</summary>
        private void ShowTileState(Tile t)
        {
            bool over = hovered == t, picked = selected == t;
            t.Frame.effectColor = picked ? GUIManager.Instance.ValheimOrange : over ? new Color(0.85f, 0.73f, 0.53f, 0.9f) : new Color(0.85f, 0.73f, 0.53f, 0.35f);
            t.Frame.effectDistance = picked ? new Vector2(3f, -3f) : new Vector2(1.5f, -1.5f);
            if (t.Saved == null) return;
            bool starred = t.Saved.favourite;
            t.Star.gameObject.SetActive(starred || over);
            t.Star.color = starred ? Color.white : new Color(0.55f, 0.55f, 0.55f, 0.6f);
            if (!t.Sure.activeSelf) t.Bin.SetActive(over || picked);
        }

        private void ClickTile(Tile t)
        {
            float now = Time.unscaledTime;
            bool twice = lastClicked == t && now - lastClickTime < DoubleClick;
            lastClicked = t;
            lastClickTime = now;
            var old = selected;
            selected = t;
            if (old != null && old != t) ShowTileState(old);
            ShowTileState(t);
            if (twice) LoadTile(t);
        }

        private void LoadSelected()
        {
            if (selected == null) { savedHint.text = "Pick a tile first."; return; }
            LoadTile(selected);
        }

        private void LoadTile(Tile t)
        {
            if (readOnly) { savedHint.text = Locked; return; }
            CloseSaved();
            if (basicMode) SetMode(false, true); // saved arms go to the text box; basic can't show them
            Load(t.Blazon); // into the box; Apply still needed
            status.text = $"Loaded '{t.Name}'. Apply to paint it.";
        }

        private void ToggleFavourite(Tile t)
        {
            SavedBlazons.SetFavourite(t.Saved, !t.Saved.favourite);
            float scroll = savedScroll.verticalNormalizedPosition;
            FillSaved(); // starred ones move up
            savedScroll.verticalNormalizedPosition = scroll;
        }

        private void DeleteSaved(Tile t)
        {
            SavedBlazons.Remove(t.Saved);
            savedHint.text = $"Deleted '{t.Name}'.";
            float scroll = savedScroll.verticalNormalizedPosition;
            FillSaved();
            savedScroll.verticalNormalizedPosition = scroll;
        }

        /// <summary>Per frame while the window is open: Escape, Enter, the hover text and the next thumbnail.</summary>
        private void UpdateSaved()
        {
            if (ZInput.GetKeyDown(KeyCode.Escape, false)) { CloseSaved(); return; }
            if (ZInput.GetKeyDown(KeyCode.Return, false) || ZInput.GetKeyDown(KeyCode.KeypadEnter, false)) { LoadSelected(); return; }
            UpdateSavedTip();
            UpdateThumbs();
        }

        private void UpdateSavedTip()
        {
            var tipBox = savedTip.transform.parent.gameObject;
            if (hovered == null) { tipBox.SetActive(false); return; }
            string blazon = TextArt.ForDisplay(BlazonText.Visible(hovered.Blazon));
            string text = $"<color=#ffbf40>{hovered.Name}</color>" + (hovered.Saved == null ? "  <color=#a0a0a0>(guild arms)</color>" : "") + "\n" + blazon;
            if (hovered.Missing) text += "\n<color=#ffcc40>Some charge pictures aren't on this computer.</color>";
            savedTip.text = text;
            const float width = 380;
            var trt = savedTip.rectTransform;
            trt.anchorMin = trt.anchorMax = new Vector2(0f, 1f);
            trt.pivot = new Vector2(0f, 1f);
            trt.sizeDelta = new Vector2(width, 10);
            trt.anchoredPosition = new Vector2(8, -5);
            float height = savedTip.preferredHeight + 10;
            trt.sizeDelta = new Vector2(width, height);
            tipBox.SetActive(true);
            tipBox.transform.SetAsLastSibling();

            var canvas = savedTip.canvas;
            Camera cam = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
            var layerRt = savedLayer.GetComponent<RectTransform>();
            RectTransformUtility.ScreenPointToLocalPointInRectangle(layerRt, ZInput.pointerPosition, cam, out var local);
            var tipRt = tipBox.GetComponent<RectTransform>();
            tipRt.anchorMin = tipRt.anchorMax = new Vector2(0.5f, 0.5f);
            tipRt.pivot = new Vector2(0f, 1f);
            tipRt.sizeDelta = new Vector2(width + 16, height + 10);
            // Below right of the mouse, kept inside the editor
            var half = layerRt.rect.size / 2f;
            float x = Mathf.Min(local.x + 16, half.x - width - 24);
            float y = Mathf.Max(local.y - 20, -half.y + height + 18);
            tipRt.anchoredPosition = new Vector2(x, y);
        }

        // ------------------------------------------------------------------ thumbnails

        private static string ThumbKey(string blazon) =>
            blazon.IndexOf('[') >= 0 ? blazon + "|" + ChargeLibrary.Generation : blazon; // pack charges: redraw when packs change

        private static bool HasMissingCharges(string blazon)
        {
            if (blazon.IndexOf('[') < 0) return false;
            var lib = ChargeLibrary.Instance;
            return BlazonParser.Parse(blazon).AllCharges().Any(c => c.PackName != null && (c.Hash == null || !lib.Has(c.Hash)));
        }

        private void UpdateThumbs()
        {
            if (thumbJob != null)
            {
                if (!thumbJob.IsCompleted) return;
                FinishThumb();
            }
            // The first tile in view without its picture
            var view = WorldRect(savedViewport);
            foreach (var t in tiles)
            {
                if (t.Picture.texture != null) continue;
                if (thumbs.TryGetValue(t.Key, out var cached) && cached != null) { Show(t, cached); continue; }
                if (!WorldRect(t.Go.GetComponent<RectTransform>()).Overlaps(view)) continue;
                var b = BlazonParser.Parse(t.Blazon);
                IconArt.EnsureFor(b); // pictures are read here, on the main thread
                if (thumbMask == null) thumbMask = FieldRenderer.HeaterMask(ThumbW, ThumbH);
                var mask = thumbMask;
                thumbKey = t.Key;
                thumbJob = Task.Run(() => FieldRenderer.Render(b, ThumbW, ThumbH, mask, FieldRenderer.Arrangement.Compact));
                return;
            }
        }

        private void FinishThumb()
        {
            var job = thumbJob;
            thumbJob = null;
            if (job.IsFaulted) { Jotunn.Logger.LogWarning($"[Heraldry] Couldn't draw a saved arms picture: {job.Exception?.InnerException?.Message}"); return; }
            var src = job.Result;
            var dst = new Color32[ThumbW * ThumbH];
            for (int y = 0; y < ThumbH; y++)
            {
                int s = y * ThumbW, d = (ThumbH - 1 - y) * ThumbW;
                for (int x = 0; x < ThumbW; x++)
                {
                    var c = src[s + x];
                    dst[d + x] = new Color32(c.R, c.G, c.B, thumbMask[s + x] ? c.A : (byte)0);
                }
            }
            var tex = new Texture2D(ThumbW, ThumbH, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "Heraldry_SavedThumb" };
            tex.SetPixels32(dst);
            tex.Apply(false, true);
            DontDestroyOnLoad(tex);
            if (thumbs.TryGetValue(thumbKey, out var old) && old != null && old != tex) Destroy(old);
            thumbs[thumbKey] = tex;
            // The tile may be gone (rebuilt) by now: give the picture to whichever tile shows these arms
            foreach (var t in tiles)
                if (t.Key == thumbKey && t.Picture != null) Show(t, tex);
        }

        private static void Show(Tile t, Texture2D tex)
        {
            t.Picture.texture = tex;
            t.Picture.color = Color.white;
        }

        private static void ClearThumbs()
        {
            foreach (var tex in thumbs.Values) if (tex != null) Destroy(tex);
            thumbs.Clear();
        }

        private static Rect WorldRect(RectTransform rt)
        {
            var c = new Vector3[4];
            rt.GetWorldCorners(c);
            return new Rect(c[0].x, c[0].y, c[2].x - c[0].x, c[2].y - c[0].y);
        }
    }
}
