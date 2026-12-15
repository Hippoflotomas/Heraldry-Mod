using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using Valheim.UI;
using ValheimHeraldryMod.Heraldry;
using ValheimHeraldryMod.Rendering;
using Target = ValheimHeraldryMod.Rendering.ChargeCommands.Target;

namespace ValheimHeraldryMod.UI
{
    /// <summary>
    ///     The "Heraldry" page of the game's radial menu (roadmap §A1, built 2026-12-15), so controller players can
    ///     handle other people's charge pictures without the console: Get, Get all (N), Block, Unblock, and Save arms.
    ///     <para>
    ///         How the 1.0 radial works (from the game's code): <c>ValheimRadialConfig.InitRadialConfig</c> fills a list
    ///         of elements and hands it to <c>RadialBase.ConstructRadial</c>. A prefix on that call adds our group as a
    ///         9th entry at the end of the top ring, built like the game's own groups (a <c>GroupElement</c> with our
    ///         <c>IRadialConfig</c>). Our action entries are also made from the group prefab so they never become the
    ///         ring's "last used" entry (any other element type does), and their icons are baked faded when they can't
    ///         be used, because the game recolours a group's icon when it's selected. An entry whose Interact returns
    ///         false closes the whole menu, so a greyed one returns true and does nothing (the page just refreshes).
    ///     </para>
    ///     <para>
    ///         The page reads what you're looking at when it opens (the camera doesn't turn while the radial is open),
    ///         or else your own shield, the same as the console commands. Several pictures on one thing: Get, Block and
    ///         Unblock open one more page listing them by name with "All" first. Results show on screen.
    ///     </para>
    /// </summary>
    [HarmonyPatch]
    internal static class HeraldryRadial
    {
        private const string Marker = "HeraldryRadialGroup";
        private static MainPage main;
        private static ListPage list;
        private static bool loggedLayout;

        // What the page was opened on
        private static List<KeyValuePair<int, string>> arms = new List<KeyValuePair<int, string>>();
        private static string what = "nothing";

        [HarmonyPatch(typeof(RadialBase), nameof(RadialBase.ConstructRadial)), HarmonyPrefix]
        private static void AddHeraldryGroup(RadialBase __instance, List<RadialMenuElement> elements)
        {
            try
            {
                if (elements == null || !(__instance.CurrentConfig is ValheimRadialConfig) || Player.m_localPlayer == null) return;
                if (elements.Any(e => e != null && e.name == Marker)) return;
                if (!loggedLayout)
                {
                    loggedLayout = true;
                    var range = RadialData.SO?.MaxElementsRange;
                    Jotunn.Logger.LogDebug($"[Heraldry] Radial: adding Heraldry as entry {elements.Count + 1}; ring sizes {(range == null ? "?" : string.Join(", ", range))}.");
                }
                if (main == null)
                {
                    main = ScriptableObject.CreateInstance<MainPage>();
                    main.hideFlags = HideFlags.HideAndDontSave;
                }
                var group = UnityEngine.Object.Instantiate(RadialData.SO.GroupElement);
                group.name = Marker;
                group.Init(main, __instance.CurrentConfig, __instance);
                elements.Add(group);
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[Heraldry] Couldn't add Heraldry to the radial menu: {ex.Message}");
            }
        }

        // ================================================================== the pages

        private sealed class MainPage : ScriptableObject, IRadialConfig
        {
            public string LocalizedName => "Heraldry";
            public Sprite Sprite => UiIcons.Radial(UiIcons.RadialIcon.Heraldry);
            public void InitRadialConfig(RadialBase radial) => BuildMain(radial, this);
        }

        /// <summary>One more level: the pictures on the thing, "All" first.</summary>
        private sealed class ListPage : ScriptableObject, IRadialConfig
        {
            public string Title = "";
            public UiIcons.RadialIcon Icon;
            public List<Target> Targets = new List<Target>();
            public Func<IList<Target>, string> Act;
            public string LocalizedName => Title;
            public Sprite Sprite => UiIcons.Radial(Icon);
            public void InitRadialConfig(RadialBase radial) => BuildList(radial, this);
        }

        private static void BuildMain(RadialBase radial, MainPage page)
        {
            var elements = new List<RadialMenuElement>();
            try
            {
                arms = ChargeCommands.LookedAtAll(out what);
                var here = ChargeActions.ChargesOf(arms.Select(kv => kv.Value));
                string noneHere = arms.Count == 0 ? "Look at a banner, a shield or a player first"
                    : here.Count == 0 ? $"No charge pictures on {what}" : null;

                elements.Add(Several(radial, page, "Get", UiIcons.RadialIcon.Get, ChargeActions.Fetchable(here), ChargeActions.Get,
                    noneHere ?? $"Nothing to fetch on {what}"));

                int waiting = ChargeActions.Waiting().Count;
                elements.Add(Entry(radial, $"Get all ({waiting})", waiting > 0 ? "Every charge picture waiting" : "No charge pictures waiting",
                    UiIcons.RadialIcon.GetAll, waiting > 0, ChargeActions.GetAll));

                elements.Add(Several(radial, page, "Block", UiIcons.RadialIcon.Block, ChargeActions.Blockable(here), ChargeActions.Block,
                    noneHere ?? $"Nothing to block on {what}"));
                elements.Add(Several(radial, page, "Unblock", UiIcons.RadialIcon.Unblock, ChargeActions.Unblockable(here), ChargeActions.Unblock,
                    noneHere ?? $"Nothing blocked on {what}"));

                var saving = arms;
                string savingWhat = what;
                elements.Add(Entry(radial, "Save arms", arms.Count > 0 ? $"Save the arms of {what}" : "Look at a banner, a shield or a player first",
                    UiIcons.RadialIcon.Save, arms.Count > 0, () => SaveArms(saving, savingWhat)));
            }
            catch (Exception ex)
            {
                Jotunn.Logger.LogWarning($"[Heraldry] The radial's Heraldry page failed: {ex}");
            }
            radial.ConstructRadial(elements);
        }

        private static void BuildList(RadialBase radial, ListPage page)
        {
            var elements = new List<RadialMenuElement>();
            var all = page.Targets.ToList();
            var act = page.Act;
            elements.Add(Entry(radial, $"All ({all.Count})", page.Title + " every picture on " + what, page.Icon, true, () => act(all)));
            foreach (var t in all)
            {
                var one = new List<Target> { t };
                elements.Add(Entry(radial, ChargeActions.Label(t), page.Title + " this picture", page.Icon, true, () => act(one)));
            }
            radial.ConstructRadial(elements);
        }

        // ================================================================== entries

        /// <summary>
        ///     An action on some pictures: none = greyed; one = does it; several = opens the list page.
        /// </summary>
        private static RadialMenuElement Several(RadialBase radial, MainPage page, string verb, UiIcons.RadialIcon icon, List<Target> targets,
            Func<IList<Target>, string> act, string whyNot)
        {
            if (targets.Count == 0) return Entry(radial, verb, whyNot, icon, false, null);
            if (targets.Count == 1)
                return Entry(radial, verb, $"{ChargeActions.Label(targets[0])} on {what}", icon, true, () => act(targets));

            var e = Make(radial, verb, $"{targets.Count} pictures on {what}", icon, true);
            e.Interact = () =>
            {
                if (list == null)
                {
                    list = ScriptableObject.CreateInstance<ListPage>();
                    list.hideFlags = HideFlags.HideAndDontSave;
                }
                list.Title = verb;
                list.Icon = icon;
                list.Targets = targets;
                list.Act = act;
                radial.QueuedOpen(list, page); // Back returns to the Heraldry page
                return true;
            };
            e.CloseOnInteract = () => false;
            return e;
        }

        /// <summary>An entry that does something and closes the menu, or a greyed one that does nothing.</summary>
        private static RadialMenuElement Entry(RadialBase radial, string name, string subTitle, UiIcons.RadialIcon icon, bool enabled, Func<string> act)
        {
            var e = Make(radial, name, subTitle, icon, enabled);
            if (enabled)
            {
                e.Interact = () =>
                {
                    string message;
                    try { message = act(); }
                    catch (Exception ex)
                    {
                        Jotunn.Logger.LogWarning($"[Heraldry] Radial '{name}' failed: {ex}");
                        message = "That didn't work; see the log.";
                    }
                    Show(message);
                    return true;
                };
                e.CloseOnInteract = () => true;
            }
            else
            {
                e.Interact = () => true; // false would close the whole menu
                e.CloseOnInteract = () => false;
            }
            return e;
        }

        private static RadialMenuElement Make(RadialBase radial, string name, string subTitle, UiIcons.RadialIcon icon, bool enabled)
        {
            // The group prefab: never becomes the ring's "last used" entry
            GroupElement e = UnityEngine.Object.Instantiate(RadialData.SO.GroupElement);
            e.name = "HeraldryRadial_" + name;
            SetName.Invoke(e, new object[] { name });
            SetSubTitle.Invoke(e, new object[] { subTitle ?? "" });
            SetDescription.Invoke(e, new object[] { "" });
            var sprite = UiIcons.Radial(icon, enabled);
            e.Icon.gameObject.SetActive(sprite != null);
            e.Icon.sprite = sprite;
            return e;
        }

        // The element's name and texts have protected setters
        private static readonly System.Reflection.MethodInfo SetName = AccessTools.PropertySetter(typeof(RadialMenuElement), "Name");
        private static readonly System.Reflection.MethodInfo SetSubTitle = AccessTools.PropertySetter(typeof(RadialMenuElement), "SubTitle");
        private static readonly System.Reflection.MethodInfo SetDescription = AccessTools.PropertySetter(typeof(RadialMenuElement), "Description");

        private static void Show(string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            Jotunn.Logger.LogInfo("[Heraldry] " + message);
            global::Console.instance?.Print("[Heraldry] " + message);
            MessageHud.instance?.ShowMessage(MessageHud.MessageType.Center, message);
        }

        // ================================================================== Save arms

        /// <summary>
        ///     Saves each pattern's arms to the saved list (what the editor's Load window shows), named like the editor
        ///     does (the first words of the blazon), with a number added if that name is taken by other arms.
        /// </summary>
        private static string SaveArms(List<KeyValuePair<int, string>> patterns, string from)
        {
            var saved = new List<string>();
            var already = new List<string>();
            foreach (var kv in patterns)
            {
                string stored = kv.Value;
                var same = SavedBlazons.All.FirstOrDefault(e => e.blazon == stored);
                if (same != null) { already.Add(same.name); continue; }
                string baseName = SavedBlazons.SuggestName(BlazonText.Visible(stored));
                if (baseName.Length == 0) baseName = "Arms";
                string name = baseName;
                for (int n = 2; SavedBlazons.All.Any(e => e.name == name); n++)
                {
                    string suffix = " " + n;
                    name = (baseName.Length + suffix.Length > 40 ? baseName.Substring(0, 40 - suffix.Length) : baseName) + suffix;
                }
                SavedBlazons.Put(name, stored);
                saved.Add(name);
            }
            string Quote(IEnumerable<string> names) => string.Join(", ", names.Select(n => "'" + n + "'"));
            if (saved.Count == 0) return already.Count > 0 ? $"Already saved as {Quote(already)}." : "No arms to save.";
            return $"Saved the arms of {from} as {Quote(saved)}." + (already.Count > 0 ? $" Already saved: {Quote(already)}." : "");
        }
    }
}
