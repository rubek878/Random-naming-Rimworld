using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace CloneAutoNumber
{
    [StaticConstructorOnStartup]
    public static class Startup
    {
        static Startup()
        {
            new Harmony("rubek.cloneautonumber").PatchAll(typeof(Startup).Assembly);
        }
    }

    // ---------- Settings ----------

    public class CloneAutoNumberSettings : ModSettings
    {
        public const int MaxPrefixLength = 6;
        public const int MaxDigits = 5;

        public string prefix = "CT";
        public int digits = 4;
        public bool randomNumbers = false;

        // Letters and digits only, at most 6 characters. Falls back to "CT" when empty.
        public string CleanPrefix
        {
            get
            {
                StringBuilder sb = new StringBuilder();
                foreach (char c in prefix ?? "")
                {
                    if (char.IsLetterOrDigit(c) && sb.Length < MaxPrefixLength)
                    {
                        sb.Append(c);
                    }
                }
                return sb.Length == 0 ? "CT" : sb.ToString();
            }
        }

        public int CleanDigits
        {
            get { return Math.Max(1, Math.Min(MaxDigits, digits)); }
        }

        public string Format(string cleanPrefix, int number)
        {
            return cleanPrefix + "-" + number.ToString("D" + CleanDigits);
        }

        public override void ExposeData()
        {
            Scribe_Values.Look(ref prefix, "prefix", "CT");
            Scribe_Values.Look(ref digits, "digits", 4);
            Scribe_Values.Look(ref randomNumbers, "randomNumbers", false);
        }
    }

    public class CloneAutoNumberMod : Mod
    {
        public static CloneAutoNumberSettings Settings;

        public CloneAutoNumberMod(ModContentPack content) : base(content)
        {
            Settings = GetSettings<CloneAutoNumberSettings>();
        }

        public override string SettingsCategory()
        {
            return "Clone Auto Number";
        }

        public override void DoSettingsWindowContents(Rect inRect)
        {
            Listing_Standard listing = new Listing_Standard();
            listing.Begin(inRect);

            listing.Label("Prefix (letters and digits, max " + CloneAutoNumberSettings.MaxPrefixLength + " characters), e.g. CT, CG, TT:");
            string typed = listing.TextEntry(Settings.prefix ?? "");
            if (typed.Length > CloneAutoNumberSettings.MaxPrefixLength)
            {
                typed = typed.Substring(0, CloneAutoNumberSettings.MaxPrefixLength);
            }
            Settings.prefix = typed;

            listing.Gap(12f);
            float slider = listing.SliderLabeled("Number of digits: " + Settings.CleanDigits, Settings.CleanDigits, 1f, CloneAutoNumberSettings.MaxDigits);
            Settings.digits = (int)Math.Round(slider);

            listing.Gap(12f);
            listing.CheckboxLabeled("Random numbers", ref Settings.randomNumbers, "Instead of counting up (0001, 0002, ...), every clone gets a random number that is not used yet.");

            listing.Gap(12f);
            if (Settings.randomNumbers)
            {
                listing.Label("Preview: " + Settings.CleanPrefix + "-" + new string('#', Settings.CleanDigits) + " (random number)");
            }
            else
            {
                listing.Label("Preview: " + Settings.Format(Settings.CleanPrefix, 1) + ", " + Settings.Format(Settings.CleanPrefix, 2) + ", ...");
            }
            listing.Gap(6f);
            listing.Label("Each prefix has its own counter. The number is reserved when the clone is born, so changing these settings does not affect clones that are already waiting for a name.");

            listing.End();
        }
    }

    // ---------- Saved state ----------

    // Keeps one counter per prefix and the label reserved for each clone. Saved with the game.
    public class CloneNumbering : GameComponent
    {
        private Dictionary<string, int> nextByPrefix = new Dictionary<string, int>();
        private Dictionary<int, string> labels = new Dictionary<int, string>();

        public CloneNumbering(Game game)
        {
        }

        public static CloneNumbering Instance
        {
            get { return Current.Game == null ? null : Current.Game.GetComponent<CloneNumbering>(); }
        }

        public string Assign(Pawn pawn)
        {
            string existing;
            if (labels.TryGetValue(pawn.thingIDNumber, out existing))
            {
                return existing;
            }

            CloneAutoNumberSettings settings = CloneAutoNumberMod.Settings ?? new CloneAutoNumberSettings();
            string prefix = settings.CleanPrefix;
            string key = prefix.ToUpperInvariant();

            string label = null;
            if (settings.randomNumbers)
            {
                label = RandomFreeLabel(settings, prefix);
            }

            if (label == null)
            {
                int next;
                if (!nextByPrefix.TryGetValue(key, out next) || next <= 0)
                {
                    next = HighestExistingNumber(prefix) + 1;
                }
                label = settings.Format(prefix, next);
                nextByPrefix[key] = next + 1;
            }

            labels[pawn.thingIDNumber] = label;
            return label;
        }

        private static readonly System.Random Rng = new System.Random();

        // Picks a random number that no pawn and no reserved label uses yet. Returns null if the range is full.
        private string RandomFreeLabel(CloneAutoNumberSettings settings, string prefix)
        {
            int digits = settings.CleanDigits;
            int max = 1;
            for (int i = 0; i < digits; i++)
            {
                max *= 10;
            }
            max -= 1; // e.g. 9999 for 4 digits

            HashSet<string> taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string used in labels.Values)
            {
                taken.Add(used);
            }
            foreach (Pawn pawn in PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead)
            {
                NameTriple triple = pawn.Name as NameTriple;
                NameSingle single = pawn.Name as NameSingle;
                if (triple != null)
                {
                    taken.Add(triple.First);
                    taken.Add(triple.Nick);
                }
                else if (single != null)
                {
                    taken.Add(single.Name);
                }
            }

            for (int attempt = 0; attempt < 500; attempt++)
            {
                string candidate = settings.Format(prefix, Rng.Next(1, max + 1));
                if (!taken.Contains(candidate))
                {
                    return candidate;
                }
            }
            return null;
        }

        public bool TryGet(Pawn pawn, out string label)
        {
            return labels.TryGetValue(pawn.thingIDNumber, out label);
        }

        // Starts a new prefix after the highest number already used by any pawn in the world.
        private static int HighestExistingNumber(string prefix)
        {
            Regex regex = new Regex("^" + Regex.Escape(prefix) + @"-(\d+)$", RegexOptions.IgnoreCase);
            int max = 0;
            foreach (Pawn pawn in PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead)
            {
                NameTriple triple = pawn.Name as NameTriple;
                NameSingle single = pawn.Name as NameSingle;
                if (triple != null)
                {
                    max = Math.Max(max, Parse(regex, triple.First));
                    max = Math.Max(max, Parse(regex, triple.Nick));
                }
                else if (single != null)
                {
                    max = Math.Max(max, Parse(regex, single.Name));
                }
            }
            return max;
        }

        private static int Parse(Regex regex, string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return 0;
            }
            Match match = regex.Match(text.Trim());
            int value;
            if (match.Success && int.TryParse(match.Groups[1].Value, out value))
            {
                return value;
            }
            return 0;
        }

        public override void ExposeData()
        {
            Scribe_Collections.Look(ref nextByPrefix, "nextByPrefix", LookMode.Value, LookMode.Value);
            Scribe_Collections.Look(ref labels, "labels", LookMode.Value, LookMode.Value);
            if (nextByPrefix == null)
            {
                nextByPrefix = new Dictionary<string, int>();
            }
            if (labels == null)
            {
                labels = new Dictionary<int, string>();
            }
        }
    }

    // ---------- Patches ----------

    // Reserves a number for every living clone created by the Clones mod.
    [HarmonyPatch]
    public static class Patch_CloneBirth
    {
        private static MethodBase TargetMethod()
        {
            return AccessTools.Method("CloneFramework.CloneBirthUtility:ApplyBirthOutcome");
        }

        private static bool Prepare()
        {
            if (TargetMethod() == null)
            {
                if (Prefs.DevMode)
                {
                    Log.Message("[CloneAutoNumber] Clones (Continued) not found - clone naming is inactive.");
                }
                return false;
            }
            return true;
        }

        private static void Postfix(Thing __result)
        {
            try
            {
                Pawn pawn = __result as Pawn;
                if (pawn != null)
                {
                    CloneNumbering component = CloneNumbering.Instance;
                    if (component != null)
                    {
                        string label = component.Assign(pawn);
                        ApplyName(pawn, label);
                        if (Prefs.DevMode)
                        {
                            Log.Message("[CloneAutoNumber] Named new clone " + label);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error("[CloneAutoNumber] " + ex);
            }
        }

        // Names the clone right away. A single-part name means the whole name is just the label
        // (no first/nick/last name split), e.g. "CT-0007". The vanilla "Name baby" dialog starts from it.
        private static void ApplyName(Pawn pawn, string label)
        {
            pawn.Name = new NameSingle(label);
        }
    }

    // Prefills the first-name field of the vanilla "Name baby" dialog with the reserved label.
    [HarmonyPatch(typeof(PawnNamingUtility), nameof(PawnNamingUtility.NamePawnDialog))]
    public static class Patch_NameDialog
    {
        private static void Prefix(Pawn pawn, ref string initialFirstNameOverride)
        {
            try
            {
                if (pawn == null || Find.TickManager == null || pawn.babyNamingDeadline < Find.TickManager.TicksGame)
                {
                    return;
                }
                CloneNumbering component = CloneNumbering.Instance;
                string label;
                if (component != null && component.TryGet(pawn, out label))
                {
                    initialFirstNameOverride = label;
                }
            }
            catch (Exception ex)
            {
                Log.Error("[CloneAutoNumber] " + ex);
            }
        }
    }
}
