using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using ValheimHeraldryMod.Heraldry;
using ValheimHeraldryMod.Rendering;

namespace ValheimHeraldryMod.UI
{
    /// <summary>
    ///     Exporting arms (roadmap §A2, 2026-12-14): a PNG in <c>Documents\ValheimHeraldryMod\Exports</c>, transparent
    ///     outside the shape, or the blazon's visible text on the clipboard. Used by the editor's buttons and the
    ///     <c>heraldry_export</c> console command.
    /// </summary>
    internal static class ArmsExport
    {
        public enum ShapeKind { Own, Heater, Rectangle }

        public static readonly string[] ShapeNames = { "Own shape", "Heater", "Rectangle" };

        /// <summary>The thing's own shape, as the editor and the banners know it.</summary>
        public sealed class Shape
        {
            public float Aspect = 1f / FieldRenderer.HeaterRatio; // width over height
            public float[] UV;
            public int[] Triangles;
            public float HiddenTop;
            public FieldRenderer.Arrangement Arrangement = FieldRenderer.Arrangement.Compact;
            public float CentreU = -1f, CentreV = -1f;
        }

        public static string Folder => Path.Combine(ChargeLibrary.Root, "Exports");

        /// <summary>The blazon's visible text (pack charges stay [name]) on the clipboard; false if there's nothing.</summary>
        public static bool CopyText(string stored)
        {
            string text = BlazonText.Visible(stored ?? "").Trim();
            if (text.Length == 0) return false;
            GUIUtility.systemCopyBuffer = text;
            return true;
        }

        /// <summary>
        ///     Renders the arms on a worker thread and writes the PNG; <paramref name="done"/> gets the file's path, or
        ///     null and why not, on the main thread. The longer side is this computer's banner resolution (the server's
        ///     maximum unless the client asks for less).
        /// </summary>
        public static void ExportImage(string stored, string name, ShapeKind kind, Shape own, Action<string, string> done)
        {
            string text = (stored ?? "").Trim();
            if (BlazonText.Visible(text).Trim().Length == 0) { done(null, "nothing to export"); return; }
            var blazon = BlazonParser.Parse(text);
            IconArt.EnsureFor(blazon); // pictures and lettering are read on this (the main) thread

            if (own == null)
            {
                own = new Shape();
                if (kind == ShapeKind.Own) kind = ShapeKind.Heater; // no shape known (the console on a shield): a heater
            }
            float aspect = kind == ShapeKind.Heater ? 1f / FieldRenderer.HeaterRatio : Mathf.Clamp(own.Aspect, 0.15f, 4f);
            int longest = Mathf.Clamp(HeraldryConfig.EffectiveBannerResolution(), 64, 4096);
            int h = aspect <= 1f ? longest : Mathf.Max(16, Mathf.RoundToInt(longest / aspect));
            int w = aspect <= 1f ? Mathf.Max(16, Mathf.RoundToInt(longest * aspect)) : longest;

            bool[] mask = null;
            var arrangement = own.Arrangement;
            float cu = own.CentreU, cv = own.CentreV;
            switch (kind)
            {
                case ShapeKind.Heater:
                    mask = FieldRenderer.HeaterMask(w, h);
                    arrangement = FieldRenderer.Arrangement.Compact;
                    cu = cv = -1f;
                    break;
                case ShapeKind.Own:
                    if (own.UV != null && own.Triangles != null)
                        mask = OutlineMask.FromTriangles(own.UV, own.Triangles, w, h, own.HiddenTop);
                    break;
            }

            string path = Path.Combine(Folder, $"{FileName(name, text)}_{DateTime.Now:yyyy-MM-dd_HHmmss}.png");
            var job = Task.Run(() =>
            {
                var px = FieldRenderer.Render(blazon, w, h, mask, arrangement, cu, cv);
                if (mask != null)
                    for (int i = 0; i < px.Length; i++)
                        if (!mask[i]) px[i] = new Rgba(0, 0, 0, 0);
                var bytes = MiniPng.Encode(px, w, h);
                Directory.CreateDirectory(Folder);
                File.WriteAllBytes(path, bytes);
                return path;
            });
            ExportRunner.Watch(job, done);
        }

        /// <summary>A file name from the given name or the arms' first words: letters, digits, spaces, '-' and '_' only.</summary>
        private static string FileName(string name, string stored)
        {
            if (string.IsNullOrWhiteSpace(name)) name = SavedBlazons.SuggestName(BlazonText.Visible(stored));
            var sb = new StringBuilder();
            foreach (char c in name.Trim())
                sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : c == ' ' ? '_' : '\0');
            string s = sb.ToString().Replace("\0", "");
            while (s.Contains("__")) s = s.Replace("__", "_");
            s = s.Trim('_');
            if (s.Length > 40) s = s.Substring(0, 40);
            return s.Length == 0 ? "arms" : s;
        }

        /// <summary>Hands finished exports back on the main thread.</summary>
        private sealed class ExportRunner : MonoBehaviour
        {
            private static ExportRunner instance;
            private readonly List<KeyValuePair<Task<string>, Action<string, string>>> jobs = new List<KeyValuePair<Task<string>, Action<string, string>>>();

            public static void Watch(Task<string> job, Action<string, string> done)
            {
                if (instance == null)
                {
                    var go = new GameObject("HeraldryExport");
                    DontDestroyOnLoad(go);
                    instance = go.AddComponent<ExportRunner>();
                }
                instance.jobs.Add(new KeyValuePair<Task<string>, Action<string, string>>(job, done));
            }

            private void Update()
            {
                for (int i = jobs.Count - 1; i >= 0; i--)
                {
                    var job = jobs[i].Key;
                    if (!job.IsCompleted) continue;
                    var done = jobs[i].Value;
                    jobs.RemoveAt(i);
                    string error = job.IsFaulted ? job.Exception?.InnerExceptions.FirstOrDefault()?.Message ?? "failed" : null;
                    if (error != null) Jotunn.Logger.LogWarning($"[Heraldry] Export failed: {error}");
                    try { done?.Invoke(error == null ? job.Result : null, error); }
                    catch (Exception ex) { Jotunn.Logger.LogWarning($"[Heraldry] After an export: {ex.Message}"); }
                }
            }
        }
    }
}
