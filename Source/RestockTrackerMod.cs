using System;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace RestockTracker
{
    public enum NotifyMode { Letter, Alert, Off }

    public class RestockTrackerSettings : ModSettings
    {
        public NotifyMode mode = NotifyMode.Letter;

        public override void ExposeData()
        {
            Scribe_Values.Look(ref mode, "mode", NotifyMode.Letter);
        }
    }

    public class RestockTrackerMod : Mod
    {
        public static RestockTrackerSettings Settings;

        public RestockTrackerMod(ModContentPack content) : base(content)
        {
            Settings = GetSettings<RestockTrackerSettings>();
            new Harmony("zirize.RestockTracker").PatchAll();
        }

        public override string SettingsCategory() => "Restock Tracker";

        public override void DoSettingsWindowContents(Rect inRect)
        {
            var l = new Listing_Standard();
            l.Begin(inRect);
            l.Label("RestockTracker_NotifyMode".Translate());
            foreach (NotifyMode m in Enum.GetValues(typeof(NotifyMode)))
                if (l.RadioButton(("RestockTracker_Mode_" + m).Translate(), Settings.mode == m, 12f))
                    Settings.mode = m;
            l.End();
        }
    }

    // One settlement whose trade window the player has opened.
    public class Entry
    {
        public Settlement settlement;
        public bool restocked;   // stock expired since the last visit (vanilla RestockedSinceLastVisit)
        public int ticks;        // restocked: ticks since the restock; otherwise ticks until it
        public float distance;   // approx. tiles from the player's map; -1 when unknown (other layer, no home)
    }

    // Reads only the state vanilla already saves in Settlement_TraderTracker; this mod stores nothing.
    public static class Tracker
    {
        private static readonly AccessTools.FieldRef<Settlement_TraderTracker, int> LastGeneration =
            AccessTools.FieldRefAccess<Settlement_TraderTracker, int>("lastStockGenerationTicks");

        // Protected virtual; called through the virtual slot so subclasses' periods count.
        private static readonly Func<Settlement_TraderTracker, int> RegenerateDays =
            AccessTools.MethodDelegate<Func<Settlement_TraderTracker, int>>(
                AccessTools.PropertyGetter(typeof(Settlement_TraderTracker), "RegenerateStockEveryDays"));

        // Tick at which TraderTrackerTick drops the stock. lastStockGenerationTicks is not
        // reset when the stock is dropped, so this also dates a restock already done.
        public static int RestockTick(Settlement_TraderTracker t) =>
            LastGeneration(t) + RegenerateDays(t) * GenDate.TicksPerDay;

        public static bool Tracked(Settlement s) =>
            s.trader != null && s.Faction != null && !s.Faction.IsPlayer && s.EverVisited;

        public static bool AlertWorthy(Settlement s) =>
            Tracked(s) && s.RestockedSinceLastVisit && !s.Faction.HostileTo(Faction.OfPlayer);

        public static List<Entry> Collect()
        {
            var list = new List<Entry>();
            int now = Find.TickManager.TicksGame;
            PlanetTile home = HomeTile();
            foreach (Settlement s in Find.WorldObjects.Settlements)
            {
                if (!Tracked(s)) continue;
                int due = RestockTick(s.trader);
                var e = new Entry { settlement = s, restocked = s.RestockedSinceLastVisit };
                e.ticks = Math.Max(0, e.restocked ? now - due : due - now);
                e.distance = Distance(home, s.Tile);
                list.Add(e);
            }
            // Restocked first (most recent first), then by time left.
            list.Sort((a, b) => a.restocked != b.restocked ? (a.restocked ? -1 : 1) : a.ticks.CompareTo(b.ticks));
            return list;
        }

        // The map a console call would be made from; null without a home map.
        public static Map HomeMap()
        {
            Map map = Find.CurrentMap;
            return map != null && map.IsPlayerHome ? map : Find.AnyPlayerHomeMap;
        }

        private static PlanetTile HomeTile() => HomeMap()?.Tile ?? PlanetTile.Invalid;

        private static float Distance(PlanetTile from, PlanetTile to)
        {
            if (!from.Valid || !to.Valid || from.Layer != to.Layer) return -1f;
            return Find.WorldGrid.ApproxDistanceInTiles(from, to);
        }
    }

    // Persistent alert listing restocked, non-hostile settlements; clicking cycles through them on the world map.
    public class Alert_SettlementsRestocked : Alert
    {
        private readonly List<GlobalTargetInfo> targets = new List<GlobalTargetInfo>();
        private readonly List<Settlement> found = new List<Settlement>();

        public Alert_SettlementsRestocked()
        {
            defaultPriority = AlertPriority.Medium;
        }

        private void Refresh()
        {
            found.Clear();
            targets.Clear();
            if (RestockTrackerMod.Settings.mode != NotifyMode.Alert) return;
            foreach (Settlement s in Find.WorldObjects.Settlements)
            {
                if (!Tracker.AlertWorthy(s)) continue;
                found.Add(s);
                targets.Add(s);
            }
        }

        public override AlertReport GetReport()
        {
            Refresh();
            return found.Count == 0 ? AlertReport.Inactive : AlertReport.CulpritsAre(targets);
        }

        public override string GetLabel() => "RestockTracker_AlertLabel".Translate(found.Count);

        public override TaggedString GetExplanation()
        {
            var sb = new StringBuilder();
            sb.AppendLine("RestockTracker_AlertDesc".Translate());
            sb.AppendLine();
            foreach (Settlement s in found)
                sb.AppendLine("  - " + s.LabelCap + " (" + s.Faction.Name + ")");
            return sb.ToString().TrimEnd();
        }
    }

    // Letter mode: same hook as Restock Notification, but the letter names the faction too.
    [HarmonyPatch(typeof(Settlement_TraderTracker), nameof(Settlement_TraderTracker.TryDestroyStock))]
    internal static class Patch_TryDestroyStock
    {
        private static void Prefix(Settlement_TraderTracker __instance)
        {
            if (RestockTrackerMod.Settings.mode != NotifyMode.Letter) return;
            if (__instance.GetDirectlyHeldThings() == null) return;   // no stock to drop
            Settlement s = __instance.settlement;
            if (s == null || s.Faction == null || s.Faction.IsPlayer) return;
            if (Find.TickManager.TicksGame <= Tracker.RestockTick(__instance)) return;   // dropped for another reason
            Find.LetterStack.ReceiveLetter(
                "RestockTracker_LetterLabel".Translate(s.LabelCap),
                "RestockTracker_LetterText".Translate(s.LabelCap, s.Faction.Name),
                LetterDefOf.NeutralEvent, new LookTargets(s), s.Faction);
        }
    }

    // Console calls for traders: the request ticks vanilla saves in Faction, under the same
    // conditions as FactionDialogMaker.
    public static class ConsoleCalls
    {
        // Literals inside FactionDialogMaker.RequestTraderOption / RequestOrbitalTraderOption.
        private const int CaravanCooldown = 240000;
        private const int OrbitalCooldown = 900000;

        public static int CaravanReadyTick(Faction f) => f.lastTraderRequestTick + CaravanCooldown;
        public static int OrbitalReadyTick(Faction f) => f.lastOrbitalTraderRequestTick + OrbitalCooldown;

        // Factions that offer such calls at all, now or once they are allies.
        public static bool Listed(Faction f) =>
            !f.IsPlayer && !f.Hidden && !f.temporary && !f.defeated && !f.def.permanentEnemy &&
            (f.def.canRequestTraders || f.def.canRequestOrbitalTrader);

        public static bool Ally(Faction f) => f.PlayerRelationKind == FactionRelationKind.Ally;

        // Vanilla checks the arrival temperature for caravans only.
        public static bool BadTemperature(Faction f, Map home) => home != null &&
            !f.def.allowedArrivalTemperatureRange.ExpandedBy(-4f).Includes(home.mapTemperature.SeasonalTemp);

        // Called before, and the wait is over: what the alert lists. A faction never called is not news.
        public static bool CaravanAgain(Faction f, Map home) =>
            f.def.canRequestTraders && f.lastTraderRequestTick >= 0 &&
            CaravanReadyTick(f) <= Find.TickManager.TicksGame && !BadTemperature(f, home);

        public static bool OrbitalAgain(Faction f) =>
            f.def.canRequestOrbitalTrader && f.lastOrbitalTraderRequestTick >= 0 &&
            OrbitalReadyTick(f) <= Find.TickManager.TicksGame;
    }

    // Alert mode: allies that can be called again; stays until they are. Clicking opens the console calls view.
    public class Alert_ConsoleCallsReady : Alert
    {
        private readonly List<string> lines = new List<string>();

        public Alert_ConsoleCallsReady()
        {
            defaultPriority = AlertPriority.Medium;
        }

        public override AlertReport GetReport()
        {
            lines.Clear();
            if (RestockTrackerMod.Settings.mode != NotifyMode.Alert) return false;
            Map home = Tracker.HomeMap();
            if (home == null) return false;   // vanilla offers the call only on a home map
            foreach (Faction f in Find.FactionManager.AllFactionsListForReading)
            {
                if (!ConsoleCalls.Listed(f) || !ConsoleCalls.Ally(f)) continue;
                if (ConsoleCalls.CaravanAgain(f, home)) lines.Add(f.Name + ": " + "RestockTracker_ColCaravan".Translate());
                if (ConsoleCalls.OrbitalAgain(f)) lines.Add(f.Name + ": " + "RestockTracker_ColOrbital".Translate());
            }
            return lines.Count > 0;
        }

        public override string GetLabel() => "RestockTracker_CallAlertLabel".Translate(lines.Count);

        public override TaggedString GetExplanation() =>
            "RestockTracker_CallAlertDesc".Translate() + "\n\n  - " + string.Join("\n  - ", lines);

        protected override void OnClick() => FactionsTabView.OpenCalls();
    }

    // Letter mode: sent on the one tick the wait ends, so nothing has to be remembered or saved.
    [HarmonyPatch(typeof(FactionManager), nameof(FactionManager.FactionManagerTick))]
    internal static class Patch_FactionManagerTick
    {
        private static void Postfix(FactionManager __instance)
        {
            if (RestockTrackerMod.Settings.mode != NotifyMode.Letter) return;
            int now = Find.TickManager.TicksGame;
            List<Faction> all = __instance.AllFactionsListForReading;
            for (int i = 0; i < all.Count; i++)
            {
                Faction f = all[i];
                if (ConsoleCalls.CaravanReadyTick(f) == now && f.def.canRequestTraders)
                    Send(f, "RestockTracker_ColCaravan", ConsoleCalls.BadTemperature(f, Tracker.HomeMap()));
                if (ConsoleCalls.OrbitalReadyTick(f) == now && f.def.canRequestOrbitalTrader)
                    Send(f, "RestockTracker_ColOrbital", false);
            }
        }

        private static void Send(Faction f, string kindKey, bool badTemperature)
        {
            if (!ConsoleCalls.Listed(f) || !ConsoleCalls.Ally(f)) return;   // cannot be called anyway
            TaggedString text = "RestockTracker_CallLetterText".Translate(f.Name, kindKey.Translate());
            if (badTemperature) text += "\n\n" + "RestockTracker_CallLetterCold".Translate();
            Find.LetterStack.ReceiveLetter("RestockTracker_CallLetterLabel".Translate(f.Name, kindKey.Translate()),
                text, LetterDefOf.NeutralEvent, LookTargets.Invalid, f);
        }
    }

    [HarmonyPatch(typeof(MainTabWindow_Factions), nameof(MainTabWindow_Factions.DoWindowContents))]
    internal static class Patch_FactionsTab
    {
        private static bool Prefix(Rect __0) => FactionsTabView.Draw(__0);
    }

    // Buttons above the vanilla faction list; the second and third swap the list for a table.
    internal static class FactionsTabView
    {
        private const float RowHeight = 30f;
        private enum View { Factions, Trade, Calls }
        private static View current;
        private static Vector2 scroll;

        public static void OpenCalls()
        {
            current = View.Calls;
            Find.MainTabsRoot.SetCurrentTab(MainButtonDefOf.Factions);
        }

        // Returns true to let vanilla draw the faction list.
        public static bool Draw(Rect rect)
        {
            List<Entry> entries = Tracker.Collect();
            int restocked = 0;
            foreach (Entry e in entries) if (e.restocked) restocked++;

            Text.Font = GameFont.Small;
            var b1 = new Rect(rect.x, rect.y, 150f, 32f);
            var b2 = new Rect(b1.xMax + 6f, rect.y, 240f, 32f);
            var b3 = new Rect(b2.xMax + 6f, rect.y, 180f, 32f);
            if (Widgets.ButtonText(b1, "RestockTracker_ViewFactions".Translate())) current = View.Factions;
            if (Widgets.ButtonText(b2, "RestockTracker_ViewTrade".Translate(restocked, entries.Count))) current = View.Trade;
            if (Widgets.ButtonText(b3, "RestockTracker_ViewCalls".Translate())) current = View.Calls;
            Widgets.DrawHighlightSelected(current == View.Trade ? b2 : current == View.Calls ? b3 : b1);
            if (current == View.Factions) return true;

            var body = new Rect(rect.x, rect.y + 50f, rect.width, rect.height - 50f);
            if (current == View.Trade) DrawTable(body, entries);
            else ConsoleCallsView.Draw(body);
            return false;
        }

        private static void DrawTable(Rect rect, List<Entry> entries)
        {
            if (entries.Count == 0)
            {
                Widgets.Label(rect, "RestockTracker_Empty".Translate());
                return;
            }
            float w = rect.width - 16f - 34f;
            float xName = 34f, xFaction = xName + w * 0.30f, xStatus = xFaction + w * 0.32f, xDist = xStatus + w * 0.24f;

            GUI.color = Color.gray;
            var header = new Rect(rect.x, rect.y, rect.width, 24f);
            Widgets.Label(new Rect(header.x + xName, header.y, xFaction - xName, 24f), "RestockTracker_ColSettlement".Translate());
            Widgets.Label(new Rect(header.x + xFaction, header.y, xStatus - xFaction, 24f), "RestockTracker_ColFaction".Translate());
            Widgets.Label(new Rect(header.x + xStatus, header.y, xDist - xStatus, 24f), "RestockTracker_ColStatus".Translate());
            Widgets.Label(new Rect(header.x + xDist, header.y, rect.width - xDist, 24f), "RestockTracker_ColDistance".Translate());
            GUI.color = Color.white;

            var outRect = new Rect(rect.x, rect.y + 26f, rect.width, rect.height - 26f);
            var view = new Rect(0f, 0f, rect.width - 16f, entries.Count * RowHeight);
            Widgets.BeginScrollView(outRect, ref scroll, view);
            Text.Anchor = TextAnchor.MiddleLeft;
            for (int i = 0; i < entries.Count; i++)
            {
                Entry e = entries[i];
                Settlement s = e.settlement;
                var row = new Rect(0f, i * RowHeight, view.width, RowHeight);
                if (i % 2 == 1) Widgets.DrawLightHighlight(row);
                Widgets.DrawHighlightIfMouseover(row);

                FactionUIUtility.DrawFactionIconWithTooltip(new Rect(row.x + 4f, row.y + 3f, 24f, 24f), s.Faction);
                Widgets.Label(new Rect(row.x + xName, row.y, xFaction - xName - 4f, RowHeight), s.LabelCap);

                GUI.color = s.Faction.PlayerRelationKind.GetColor();
                Widgets.Label(new Rect(row.x + xFaction, row.y, xStatus - xFaction - 4f, RowHeight), s.Faction.Name);

                string status;
                if (e.restocked)
                {
                    GUI.color = new Color(0.5f, 1f, 0.5f);
                    status = "RestockTracker_Restocked".Translate();
                }
                else
                {
                    GUI.color = Color.white;
                    status = e.ticks.ToStringTicksToDays();
                }
                Widgets.Label(new Rect(row.x + xStatus, row.y, xDist - xStatus - 4f, RowHeight), status);

                GUI.color = Color.white;
                string dist = e.distance < 0f ? "-" : (string)"RestockTracker_Tiles".Translate(Mathf.RoundToInt(e.distance));
                Widgets.Label(new Rect(row.x + xDist, row.y, view.width - xDist, RowHeight), dist);

                TooltipHandler.TipRegion(row, "RestockTracker_RowTip".Translate());
                if (Widgets.ButtonInvisible(row))
                {
                    Find.MainTabsRoot.EscapeCurrentTab(false);
                    CameraJumper.TryJumpAndSelect(s);
                }
            }
            Text.Anchor = TextAnchor.UpperLeft;
            Widgets.EndScrollView();
        }
    }

    // When each faction can be asked again, over the comms console, for a caravan or an orbital trader.
    internal static class ConsoleCallsView
    {
        private const float RowHeight = 30f;
        private static Vector2 scroll;

        private static List<Faction> Callable()
        {
            var allies = new List<Faction>();
            var others = new List<Faction>();
            foreach (Faction f in Find.FactionManager.AllFactionsVisibleInViewOrder)
            {
                if (!ConsoleCalls.Listed(f)) continue;
                (ConsoleCalls.Ally(f) ? allies : others).Add(f);
            }
            allies.AddRange(others);
            return allies;
        }

        public static void Draw(Rect rect)
        {
            List<Faction> factions = Callable();
            if (factions.Count == 0)
            {
                Widgets.Label(rect, "RestockTracker_CallsEmpty".Translate());
                return;
            }
            bool orbital = factions.Exists(f => f.def.canRequestOrbitalTrader);
            Map home = Tracker.HomeMap();
            float w = rect.width - 16f - 34f;
            float xName = 34f, xRelation = xName + w * 0.28f, xCaravan = xRelation + w * 0.12f, xOrbital = xCaravan + w * 0.30f;
            float caravanWidth = (orbital ? xOrbital : rect.width - 16f) - xCaravan - 4f;

            GUI.color = Color.gray;
            Widgets.Label(new Rect(rect.x + xName, rect.y, xRelation - xName, 24f), "RestockTracker_ColFaction".Translate());
            Widgets.Label(new Rect(rect.x + xRelation, rect.y, xCaravan - xRelation, 24f), "RestockTracker_ColRelation".Translate());
            Widgets.Label(new Rect(rect.x + xCaravan, rect.y, caravanWidth, 24f), "RestockTracker_ColCaravan".Translate());
            if (orbital)
                Widgets.Label(new Rect(rect.x + xOrbital, rect.y, rect.width - xOrbital, 24f), "RestockTracker_ColOrbital".Translate());
            GUI.color = Color.white;

            var outRect = new Rect(rect.x, rect.y + 26f, rect.width, rect.height - 26f);
            var view = new Rect(0f, 0f, rect.width - 16f, factions.Count * RowHeight);
            Widgets.BeginScrollView(outRect, ref scroll, view);
            Text.Anchor = TextAnchor.MiddleLeft;
            for (int i = 0; i < factions.Count; i++)
            {
                Faction f = factions[i];
                var row = new Rect(0f, i * RowHeight, view.width, RowHeight);
                if (i % 2 == 1) Widgets.DrawLightHighlight(row);
                Widgets.DrawHighlightIfMouseover(row);

                FactionUIUtility.DrawFactionIconWithTooltip(new Rect(row.x + 4f, row.y + 3f, 24f, 24f), f);
                Widgets.Label(new Rect(xName, row.y, xRelation - xName - 4f, RowHeight), f.Name);
                GUI.color = f.PlayerRelationKind.GetColor();
                Widgets.Label(new Rect(xRelation, row.y, xCaravan - xRelation - 4f, RowHeight), f.PlayerRelationKind.GetLabelCap());

                DrawStatus(new Rect(xCaravan, row.y, caravanWidth, RowHeight), f,
                    f.def.canRequestTraders, ConsoleCalls.CaravanReadyTick(f), ConsoleCalls.BadTemperature(f, home));
                if (orbital)
                    DrawStatus(new Rect(xOrbital, row.y, view.width - xOrbital, RowHeight), f,
                        f.def.canRequestOrbitalTrader, ConsoleCalls.OrbitalReadyTick(f), false);
            }
            GUI.color = Color.white;
            Text.Anchor = TextAnchor.UpperLeft;
            Widgets.EndScrollView();
        }

        // A running cooldown comes first, so the days left show even when something else also blocks the call.
        private static void DrawStatus(Rect rect, Faction f, bool offered, int readyTick, bool badTemperature)
        {
            int left = readyTick - Find.TickManager.TicksGame;
            string text;
            GUI.color = Color.gray;
            if (!offered) text = "-";
            else if (left > 0)
            {
                GUI.color = Color.white;
                text = left.ToStringTicksToDays();
            }
            else if (!ConsoleCalls.Ally(f)) text = "MustBeAlly".Translate().CapitalizeFirst();
            else if (badTemperature) text = "BadTemperature".Translate().CapitalizeFirst();
            else
            {
                GUI.color = new Color(0.5f, 1f, 0.5f);
                text = "RestockTracker_CallReady".Translate();
            }
            Widgets.Label(rect, text);
            GUI.color = Color.white;
        }
    }
}
