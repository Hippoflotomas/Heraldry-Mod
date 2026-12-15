using System.Collections.Generic;
using System.Linq;
using ValheimHeraldryMod.Heraldry;
using Target = ValheimHeraldryMod.Rendering.ChargeCommands.Target;

namespace ValheimHeraldryMod.Rendering
{
    /// <summary>
    ///     What players do with other people's charge pictures, shared by the console commands and the radial menu
    ///     (roadmap §A1, 2026-12-15): fetch, fetch everything waiting, block, unblock. Each action returns the message
    ///     to show; the console prints it, the radial shows it on screen.
    /// </summary>
    internal static class ChargeActions
    {
        private static ChargeLibrary Lib => ChargeLibrary.Instance;

        /// <summary>Every picture charge in these blazons, once each (semé and inescutcheon charges too).</summary>
        public static List<Target> ChargesOf(IEnumerable<string> blazons)
        {
            var result = new List<Target>();
            foreach (var text in blazons)
            {
                if (string.IsNullOrEmpty(text)) continue;
                foreach (var c in BlazonParser.Parse(text).AllCharges())
                    if (c.Hash != null && result.All(t => t.Fingerprint != c.Hash))
                        result.Add(new Target { Fingerprint = c.Hash, Name = c.PackName });
            }
            return result;
        }

        // ------------------------------------------------------------------ what can be done

        /// <summary>Not on this computer, not blocked by you, not banned on the server.</summary>
        public static List<Target> Fetchable(IEnumerable<Target> targets) =>
            targets.Where(t => !Lib.Has(t.Fingerprint) && !Lib.IsBlocked(t.Fingerprint) && !Lib.IsBlacklisted(t.Fingerprint)).ToList();

        /// <summary>Not blocked yet (your own pictures and ones banned on the server left out: nothing to block).</summary>
        public static List<Target> Blockable(IEnumerable<Target> targets) =>
            targets.Where(t => !Lib.IsBlocked(t.Fingerprint) && !Lib.IsBlacklisted(t.Fingerprint) && !IsOwn(t.Fingerprint)).ToList();

        public static List<Target> Unblockable(IEnumerable<Target> targets) => targets.Where(t => Lib.IsBlocked(t.Fingerprint)).ToList();

        /// <summary>Everything met and waiting (= heraldry_pending).</summary>
        public static List<ChargeLibrary.Waiting> Waiting() => Lib.Pending.Where(p => !Lib.Has(p.Fingerprint)).ToList();

        private static bool IsOwn(string fp) => Lib.Index.Get(fp)?.Source == ChargeSource.Own;

        public static string Label(Target t) => "[" + (string.IsNullOrEmpty(t.Name) ? t.Fingerprint.Substring(0, System.Math.Min(8, t.Fingerprint.Length)) : t.Name) + "]";

        private static string Labels(IEnumerable<Target> targets)
        {
            var list = targets.Select(Label).ToList();
            return list.Count <= 3 ? string.Join(", ", list) : string.Join(", ", list.Take(3)) + $" and {list.Count - 3} more";
        }

        // ------------------------------------------------------------------ doing it

        /// <summary>Fetch these (blocked ones are named and skipped).</summary>
        public static string Get(IList<Target> targets)
        {
            var notes = new List<string>();
            var blockedOnes = targets.Where(t => Lib.IsBlocked(t.Fingerprint)).ToList();
            if (blockedOnes.Count > 0) notes.Add($"{Labels(blockedOnes)} {(blockedOnes.Count == 1 ? "is" : "are")} blocked by you; unblock first.");
            var fps = targets.Where(t => !Lib.Has(t.Fingerprint) && !Lib.IsBlocked(t.Fingerprint)).Select(t => t.Fingerprint).ToList();
            if (fps.Count == 0)
                notes.Add(blockedOnes.Count == 0 ? "Nothing to fetch: you have them already." : "Nothing else to fetch.");
            else
            {
                int n = ChargeSync.Request(fps);
                notes.Add(n > 0 ? $"Asking for {n} charge picture(s)..." : "Already being fetched, or not in a game.");
            }
            return string.Join(" ", notes);
        }

        /// <summary>Fetch everything waiting (= heraldry_get all).</summary>
        public static string GetAll()
        {
            var fps = Waiting().Select(p => p.Fingerprint).ToList();
            if (fps.Count == 0) return "Nothing to fetch: no charge pictures waiting.";
            int n = ChargeSync.Request(fps);
            return n > 0 ? $"Asking for {n} charge picture(s)..." : "Already being fetched, or not in a game.";
        }

        public static string Block(IList<Target> targets)
        {
            foreach (var t in targets) Lib.Block(t.Fingerprint, t.Name);
            return targets.Count == 0 ? "Nothing to block." : $"Blocked {Labels(targets)}: shown as the placeholder roundel for you.";
        }

        public static string Unblock(IList<Target> targets)
        {
            var done = targets.Where(t => Lib.Unblock(t.Fingerprint)).ToList();
            return done.Count == 0 ? "Nothing to unblock." : $"Unblocked {Labels(done)}.";
        }
    }
}
