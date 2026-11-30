using System;
using System.Collections.Generic;
using HarmonyLib;
using TMPro;
using UBOAT.Game.Scene.Characters;
using UBOAT.Game.Scene.Characters.Actions;
using CrewActivator = UBOAT.Game.Scene.Characters.Activators.Activator;
using UBOAT.Game.Scene.Items;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ScopeTdcControls
{
    /// <summary>
    /// Torpedo tube actions on the tube indicator:
    ///  - right-click a tube: a small menu with (only what can be done right now; selecting a
    ///    tube is a left click, or the firing selector)
    ///      Flood / Drain (whichever applies, as a double-click does; drain only with the outer door shut),
    ///      Open / Shut outer door (flooded tubes, TubeDoors.cs),
    ///      Launch (flooded tubes): pulls the tube's own launch lever in the torpedo room;
    ///      Maintain torpedo (when the game's own "warm up the torpedo" order can be given):
    ///        queued for the crew as the game's order buttons do, so a free torpedoman takes it;
    ///      Escalate maintenance (ordered, no one on it, a capable crewman asleep): the most rested
    ///        sleeper the game would let do it gets the order directly, as when you order a
    ///        selected crewman, and wakes to do it;
    ///  - Ctrl+click a tube: Launch straight away.
    /// The lever (TorpedoLauncherLaunchLever.Launch) fires that tube on its tube group's set gyro
    /// angle, with the torpedo depth and speed set, exactly as when the lever is pulled in the
    /// torpedo room; it doesn't go through the bridge firing circuit. Same checks as the game's
    /// lever: the tube flooded and its breech door shut; and here also its outer door fully open.
    /// </summary>
    public partial class GyroCounterUI
    {
        const float MenuW = 132f;

        RectTransform tubeMenu, tubeMenuBlocker;
        TubeDot tubeMenuDot;
        TextMeshProUGUI tubeMenuTitle, tubeMenuNone;
        MenuItem menuFlood, menuDoor, menuLaunch, menuMaintain, menuEscalate;
        readonly List<MenuItem> menuItems = new List<MenuItem>();

        // the menu's own colours: slate blue, the launch button red
        const float MenuBtnH = 22f, MenuBtnGap = 4f, MenuPad = 6f, MenuTitleH = 18f;
        static readonly Color MenuBack = new Color(0.10f, 0.12f, 0.15f, 0.96f);
        static readonly Color MenuEdge = new Color(0.36f, 0.44f, 0.52f, 1f);
        static readonly Color MenuTitleInk = new Color(0.72f, 0.82f, 0.92f, 1f);
        static readonly Color MenuBtnIdle = new Color(0.20f, 0.26f, 0.33f, 1f);
        static readonly Color MenuBtnHover = new Color(0.28f, 0.40f, 0.53f, 1f);
        static readonly Color MenuFireIdle = new Color(0.46f, 0.15f, 0.13f, 1f);
        static readonly Color MenuFireHover = new Color(0.64f, 0.20f, 0.17f, 1f);
        readonly Dictionary<ExtendedTorpedoLauncher, TorpedoLauncherLaunchLever> tubeLevers = new Dictionary<ExtendedTorpedoLauncher, TorpedoLauncherLaunchLever>();

        sealed class MenuItem
        {
            public RectTransform Rect;
            public Image Bg;
            public TextMeshProUGUI Label;
            public bool Hover;
            public bool Enabled;        // shown (only what can be done right now is offered)
            public bool Fire;           // the launch button: red
        }

        // ------------------------------------------------------------------ actions

        static bool CanFlood(ExtendedTorpedoLauncher l)
        {
            if (l == null) return false;
            if (TubeDoors.WetEmpty(l)) return TubeDoors.CanDrainEmpty(l); // fired: drain once the door is shut
            if (!TubeHasTorpedo(l) || TubeBusy(l.CurrentState)) return false;
            var s = l.CurrentState;
            if (s != TorpedoLauncher.State.Loaded && s != TorpedoLauncher.State.Flooded && s != TorpedoLauncher.State.Flooding) return false;
            bool flooding = !(!l.IsFlooded && l.FloodingProgress == 0f);
            if (!flooding && l.Group != null && l.Group.HasDisableFlag((DeviceDisableFlag)1)) return false; // tube group damaged
            if (flooding && !TubeDoors.DoorShut(l)) return false; // no draining with the outer door open
            return true;
        }

        static bool WillDrain(ExtendedTorpedoLauncher l)
        {
            return l != null && (l.IsFlooded || l.FloodingProgress > 0f || TubeDoors.WetEmpty(l));
        }

        bool CanLaunch(ExtendedTorpedoLauncher l)
        {
            // the game's own lever check (UseTorpedoLauncherLaunchLever.GetState): flooded, breech door shut
            // and here: the outer door fully open
            return l != null && l.CurrentState == TorpedoLauncher.State.Flooded && l.Torpedo != null // a fired tube is flooded too, with nothing in it
                   && !l.HatchOpened && TubeDoors.DoorReady(l) && LeverOf(l) != null;
        }

        /// <summary>The tube's own launch lever in the torpedo room (looked up once per tube).</summary>
        TorpedoLauncherLaunchLever LeverOf(ExtendedTorpedoLauncher l)
        {
            if (l == null) return null;
            TorpedoLauncherLaunchLever lever;
            if (tubeLevers.TryGetValue(l, out lever) && lever != null) return lever;
            lever = null;
            try
            {
                foreach (var lv in Resources.FindObjectsOfTypeAll<TorpedoLauncherLaunchLever>())
                {
                    if (lv == null || !lv.gameObject.scene.IsValid()) continue;
                    if (ReferenceEquals(lv.Launcher, l)) { lever = lv; break; }
                }
            }
            catch (Exception e) { Debug.LogWarning(ScopeTdcControlsMod.Tag + " tube launch lever lookup: " + e.Message); }
            if (lever == null && GyroConfig.DebugLog) Debug.Log(ScopeTdcControlsMod.Tag + " no launch lever found for tube '" + l.name + "'");
            tubeLevers[l] = lever;
            return lever;
        }

        /// <summary>Pull the tube's own launch lever, as in the torpedo room.</summary>
        void LaunchTube(TubeDot dot)
        {
            var l = dot != null ? dot.Launcher : null;
            if (!CanLaunch(l)) return;
            try
            {
                SayLaunchOrder();
                LeverOf(l).Launch();
                if (GyroConfig.DebugLog) Debug.Log(ScopeTdcControlsMod.Tag + " tube " + dot.Number + " launched with its own lever");
            }
            catch (Exception e) { Debug.LogException(e); }
        }

        /// <summary>
        /// The commander's "Los!" ("LOS" line, English "Launch!"), as the game's own fire sequence
        /// calls it (PlayerShip.LaunchAllTorpedoesInternal); the tube's lever launches silently.
        /// </summary>
        static void SayLaunchOrder()
        {
            try
            {
                var crew = Get<PlayerCrew>();
                var co = crew != null ? crew.CommandingOfficer : null;
                if (co != null) co.Say("LOS");
            }
            catch (Exception e) { if (GyroConfig.DebugLog) Debug.Log(ScopeTdcControlsMod.Tag + " launch callout: " + e.Message); }
        }

        // ------------------------------------------------------------------ torpedo maintenance

        // The game's torpedo maintenance is its "warm up the torpedo" crew action
        // (WarmUpTorpedoAction, on the torpedo's own activator): it can be ordered once the
        // torpedo's maintenance has run 20 % of its time (or it was never done), with the tube
        // loaded and not flooded. Done, it lowers the torpedo's dud chance for a while.
        const float MaintainFrom = 0.2f;   // WarmUpTorpedoAction.GetState: MaintenanceCooldownProgress > 0.2

        static StoredTorpedo TubeTorpedo(ExtendedTorpedoLauncher l)
        {
            var t = l != null ? l.Torpedo as StoredTorpedo : null;
            return t != null && !(t is StoredMinePacket) ? t : null;
        }

        // the maintenance orders given from the menu, per tube (followed until done)
        static readonly Dictionary<ExtendedTorpedoLauncher, CharacterAction> maintOrders = new Dictionary<ExtendedTorpedoLauncher, CharacterAction>();

        enum MaintPhase { None, Waiting, OnTheWay, Working }

        /// <summary>
        /// Where a maintenance of this tube's torpedo stands: none; ordered with no one on it yet;
        /// a crewman assigned and on his way; or at work (step: the game's warm-up stage, 1-3).
        /// The order is the menu's own (kept), or one a crewman is carrying out (each crewman's
        /// current action: the crew also start it by themselves), or one waiting in the crew's queue.
        /// </summary>
        static MaintPhase MaintenanceState(ExtendedTorpedoLauncher l, out string crewman, out int step)
        {
            crewman = null;
            step = 0;
            var t = TubeTorpedo(l);
            if (t == null) return MaintPhase.None;
            bool working = l.CurrentState == TorpedoLauncher.State.Preheating;
            var act = t.GetComponent<CrewActivator>();
            CharacterAction order = null;
            PlayableCharacter who = null;
            if (act != null)
            {
                CharacterAction mine;
                if (maintOrders.TryGetValue(l, out mine))
                {
                    if (mine != null && ReferenceEquals(mine.Activator, act) && (int)mine.Stage != 3) order = mine; // not Completed
                    else maintOrders.Remove(l);
                }
                var crew = Get<PlayerCrew>();
                if (crew != null)
                {
                    var people = crew.Characters;
                    if (people != null)
                        foreach (var c in people)
                        {
                            if (c == null) continue;
                            var a = c.Action;
                            if (a is WarmUpTorpedoAction && ReferenceEquals(a.Activator, act)) { who = c; order = order ?? a; break; }
                        }
                    if (order == null && crew.GlobalActionQueue != null && crew.GlobalActionQueue.Actions != null)
                        foreach (var a in crew.GlobalActionQueue.Actions)
                            if (a is WarmUpTorpedoAction && ReferenceEquals(a.Activator, act)) { order = a; break; }
                }
            }
            if (order == null && !working) return MaintPhase.None;
            if (who == null)
            {
                var single = order as SingleCharacterAction;
                if (single != null) who = single.Character;
            }
            if (who != null) crewman = who.Name;
            if (order is WarmUpTorpedoAction)
            {
                try { step = (int)Traverse.Create(order).Field("warmingStage").GetValue(); } catch { step = 0; }
            }
            if (working || (step >= 1 && step <= 3)) return MaintPhase.Working; // Unloading, Warming, Loading
            return who != null ? MaintPhase.OnTheWay : MaintPhase.Waiting;
        }

        /// <summary>Maintenance ordered and not yet started, or a crewman already at it.</summary>
        static bool MaintenanceUnderway(ExtendedTorpedoLauncher l)
        {
            string who; int step;
            return MaintenanceState(l, out who, out step) != MaintPhase.None;
        }

        /// <summary>The game would take a "warm up the torpedo" order for this tube's torpedo now.</summary>
        static bool CanMaintain(ExtendedTorpedoLauncher l)
        {
            try
            {
                var t = TubeTorpedo(l);
                if (t == null || l.CurrentState != TorpedoLauncher.State.Loaded) return false;
                if (!(t.MaintenanceCooldownProgress > MaintainFrom)) return false;
                if (MaintenanceUnderway(l)) return false;
                var act = t.GetComponent<CrewActivator>();
                if (act == null) return false;
                var info = act.GetActionInfo<WarmUpTorpedoAction>(null, true);
                return info.ActionTemplate != null && (int)info.State == 3; // Enabled
            }
            catch { return false; }
        }

        /// <summary>Queue the game's "warm up the torpedo" order: a free torpedoman takes it.</summary>
        static void OrderMaintenance(ExtendedTorpedoLauncher l)
        {
            if (!CanMaintain(l)) return;
            var t = TubeTorpedo(l);
            var act = t.GetComponent<CrewActivator>();
            var info = act.GetActionInfo<WarmUpTorpedoAction>(null, true);
            var crew = Get<PlayerCrew>();
            if (info.ActionTemplate == null || crew == null || crew.GlobalActionQueue == null) return;
            var order = info.ActionTemplate.Duplicate(act);
            order.IsDirectPlayerOrder = true;
            crew.GlobalActionQueue.Add(order); // as the game's own order buttons (CharacterSwitchDeviceUI)
            maintOrders[l] = order;            // followed: who takes it, and how far it has got
            if (GyroConfig.DebugLog) Debug.Log(ScopeTdcControlsMod.Tag + " torpedo maintenance ordered for tube '" + l.name + "'");
        }

        /// <summary>
        /// The crewman "Escalate maintenance" would wake: asleep (the game's own test: his action is
        /// its sleep action, which can be stopped), and one the game's maintenance order accepts
        /// (its check for a given crewman, as the interaction wheel runs it); the most rested of them.
        /// </summary>
        static PlayableCharacter MaintenanceSleeper(ExtendedTorpedoLauncher l)
        {
            try
            {
                var t = TubeTorpedo(l);
                var act = t != null ? t.GetComponent<CrewActivator>() : null;
                var crew = Get<PlayerCrew>();
                if (act == null || crew == null || crew.Characters == null) return null;
                var template = act.GetActionInfo<WarmUpTorpedoAction>(null, true).ActionTemplate;
                if (template == null) return null;
                PlayableCharacter best = null;
                foreach (var c in crew.Characters)
                {
                    if (c == null) continue;
                    var a = c.Action;
                    if (!(a is SleepAction || a is AccommodationSleepAction) || !a.CanBeStopped) continue;
                    var state = template.GetState(act, c, false, true, UBOAT.Game.Scene.Characters.Activators.ActionContext.Normal);
                    if (state.ActionState != ActionState.Enabled) continue;
                    if (best == null || c.Energy > best.Energy) best = c;
                }
                return best;
            }
            catch { return null; }
        }

        static bool CanEscalate(ExtendedTorpedoLauncher l)
        {
            string who; int step;
            return MaintenanceState(l, out who, out step) == MaintPhase.Waiting && MaintenanceSleeper(l) != null;
        }

        /// <summary>Silent running is on (the crew leave noisy work like torpedo maintenance alone then).</summary>
        static bool SilentRunning()
        {
            try { return Traverse.Create(typeof(WarmUpTorpedoAction)).Field("silentRunningController").Property("IsSilentRunningEnabled").GetValue<bool>(); }
            catch { return false; }
        }

        /// <summary>Wake the sleeper and give him the order directly; the waiting order leaves the crew's queue.</summary>
        static void EscalateMaintenance(ExtendedTorpedoLauncher l)
        {
            if (!CanEscalate(l)) return;
            var sleeper = MaintenanceSleeper(l);
            var t = TubeTorpedo(l);
            var act = t.GetComponent<CrewActivator>();
            var template = act.GetActionInfo<WarmUpTorpedoAction>(null, true).ActionTemplate;
            var crew = Get<PlayerCrew>();
            if (sleeper == null || template == null || crew == null) return;
            // the waiting order(s) for this torpedo out of the crew's queue: done once, by him
            var queue = crew.GlobalActionQueue;
            if (queue != null && queue.Actions != null)
                foreach (var a in queue.Actions.ToArray())
                    if (a is WarmUpTorpedoAction && ReferenceEquals(a.Activator, act)) queue.Remove(a, false);
            maintOrders.Remove(l);
            var order = template.Duplicate(act);
            order.IsDirectPlayerOrder = true;
            sleeper.ActionQueue.Add(order); // his own queue, as the game's interaction wheel orders a selected crewman
            maintOrders[l] = order;
            Debug.Log(ScopeTdcControlsMod.Tag + " torpedo maintenance escalated for tube '" + l.name + "': " + sleeper.Name + " woken to do it");
        }

        /// <summary>The torpedo's maintenance for the tube pop-up ("" for none, e.g. a mine or an empty tube).</summary>
        static string MaintenanceText(ExtendedTorpedoLauncher l)
        {
            try
            {
                var t = TubeTorpedo(l);
                if (t == null) return "";
                string who; int step;
                switch (MaintenanceState(l, out who, out step))
                {
                    case MaintPhase.Waiting: return Strings.MaintWaiting;
                    case MaintPhase.OnTheWay: return Strings.MaintOnTheWay(who);
                    case MaintPhase.Working: return Strings.MaintWorking(step);
                }
                if (!t.IsMaintained) return Strings.MaintNeeded;
                float p = t.MaintenanceCooldownProgress;
                float left = (1f - p) * (float)t.MaintenanceCooldown; // game seconds
                if (!(left > 0f)) return Strings.MaintNeeded;
                string time = DurationText(left);
                return p > MaintainFrom ? Strings.MaintRenewable(time) : Strings.MaintDone(time);
            }
            catch { return ""; }
        }

        /// <summary>A maintenance interval, roughly: "under 1 hour", "about 5 hours", "about 11 days".</summary>
        static string DurationText(float seconds)
        {
            float hours = seconds / 3600f;
            if (hours < 1f) return Strings.UnderAnHour;
            if (hours < 23.5f) return Strings.AboutHours(Mathf.Max(1, Mathf.RoundToInt(hours)));
            return Strings.AboutDays(Mathf.Max(1, Mathf.RoundToInt(hours / 24f)));
        }

        /// <summary>The door is open or on its way: the menu offers to shut it.</summary>
        static bool DoorOpening(ExtendedTorpedoLauncher l)
        {
            var d = TubeDoors.Door(l);
            return d == DoorState.Open || d == DoorState.Opening;
        }

        /// <summary>Open the outer door of a flooded tube, or shut it.</summary>
        void ToggleDoor(TubeDot dot)
        {
            var l = dot != null ? dot.Launcher : null;
            if (l == null) return;
            if (TubeDoors.CanClose(l)) TubeDoors.Close(l);
            else if (TubeDoors.CanOpen(l)) TubeDoors.Open(l);
            else return;
            PlayGameSound(AnyBoxKnobSound());
        }

        // ------------------------------------------------------------------ the menu

        void OpenTubeMenu(TubeDot dot, Vector2 screenPos)
        {
            CloseTubeMenu();
            HideTip();
            pendingTubeClick = null;
            tubeMenuDot = dot;
            var font = ResolveFont();

            // full-screen catcher behind the menu: any click outside closes it
            tubeMenuBlocker = NewRect("TubeMenuBlocker", transform);
            tubeMenuBlocker.anchorMin = Vector2.zero; tubeMenuBlocker.anchorMax = Vector2.one;
            tubeMenuBlocker.offsetMin = tubeMenuBlocker.offsetMax = Vector2.zero;
            var bi = tubeMenuBlocker.gameObject.AddComponent<Image>();
            bi.color = Color.clear;
            bi.raycastTarget = true;
            tubeMenuBlocker.gameObject.AddComponent<MenuCloser>().Owner = this;

            tubeMenu = NewRect("TubeMenu", transform);
            tubeMenu.anchorMin = tubeMenu.anchorMax = new Vector2(0.5f, 0.5f);
            tubeMenu.pivot = new Vector2(0f, 1f);
            var back = tubeMenu.gameObject.AddComponent<Image>();
            back.color = MenuBack;
            RoundValueBox(back);
            back.raycastTarget = true;
            var edge = tubeMenu.gameObject.AddComponent<Outline>();
            edge.effectColor = MenuEdge;
            edge.effectDistance = new Vector2(1f, -1f);
            tubeMenu.localScale = Vector3.one * EffectiveScale(ResizableWindow.Tubes);
            tubeMenu.gameObject.AddComponent<MenuWatch>().Owner = this;

            tubeMenuTitle = NewText("Title", tubeMenu, font, "", CtlFont, MenuTitleInk);
            tubeMenuTitle.fontStyle = FontStyles.Bold;
            tubeMenuTitle.alignment = TextAlignmentOptions.Center;
            PlaceV(tubeMenuTitle.rectTransform, MenuPad, -MenuPad, MenuW, MenuTitleH);

            // shown when there is nothing to do with the tube right now
            tubeMenuNone = NewText("None", tubeMenu, font, Strings.MenuNothing, CtlFont - 1f, new Color(MenuTitleInk.r, MenuTitleInk.g, MenuTitleInk.b, 0.6f));
            tubeMenuNone.fontStyle = FontStyles.Italic;
            tubeMenuNone.alignment = TextAlignmentOptions.Center;
            PlaceV(tubeMenuNone.rectTransform, MenuPad, -MenuPad - MenuTitleH - MenuBtnGap, MenuW, MenuBtnH);

            menuItems.Clear();
            // top to bottom: Launch, outer door, Flood / Drain (so Open door sits above Drain, and
            // Launch above Shut door; each shows only when it can be used). Selecting a tube is a
            // left click on it, or the firing selector.
            menuLaunch = MenuButton(font, () => LaunchTube(dot), () => Strings.TipMenuLaunch);
            menuLaunch.Fire = true;
            if (TubeDoors.Enabled)
                menuDoor = MenuButton(font, () => ToggleDoor(dot), () => DoorOpening(dot.Launcher) ? Strings.TipMenuDoorClose : Strings.TipMenuDoorOpen);
            menuFlood = MenuButton(font, () => { if (CanFlood(dot.Launcher)) ToggleTubeFlood(dot); }, () => WillDrain(dot.Launcher) ? Strings.TipMenuDrain : Strings.TipMenuFlood);
            menuMaintain = MenuButton(font, () => OrderMaintenance(dot.Launcher), () => Strings.TipMenuMaintain);
            menuEscalate = MenuButton(font, () => EscalateMaintenance(dot.Launcher), () =>
            {
                var s = MaintenanceSleeper(dot.Launcher);
                return Strings.TipMenuEscalate(s != null ? s.Name : null, SilentRunning());
            });

            // top-left corner at the pointer, kept on screen (room for every button, however many show)
            tubeMenu.sizeDelta = new Vector2(MenuW + MenuPad * 2f, MenuHeight(menuItems.Count));
            Vector2 local;
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(canvasRect, screenPos, null, out local))
            {
                Vector2 size = tubeMenu.sizeDelta * tubeMenu.localScale.x;
                Vector2 half = canvasRect.rect.size * 0.5f;
                local.x = Mathf.Clamp(local.x + 2f, -half.x, half.x - size.x);
                local.y = Mathf.Clamp(local.y - 2f, -half.y + size.y, half.y);
                tubeMenu.anchoredPosition = local;
            }
            if (tipPanel != null) tipPanel.SetAsLastSibling(); // tooltips still over the menu
            RefreshTubeMenu();
        }

        readonly List<MenuItem> menuOrder = new List<MenuItem>();

        /// <summary>The buttons top to bottom: as built, or with Flood / Drain moved above the door.</summary>
        List<MenuItem> MenuOrder(bool drainFirst)
        {
            menuOrder.Clear();
            menuOrder.AddRange(menuItems);
            if (drainFirst && menuFlood != null && menuDoor != null)
            {
                menuOrder.Remove(menuFlood);
                menuOrder.Insert(menuOrder.IndexOf(menuDoor), menuFlood);
            }
            return menuOrder;
        }

        /// <summary>Menu height with n buttons shown (n = 0: the "nothing to do" line).</summary>
        static float MenuHeight(int n)
        {
            return MenuPad + MenuTitleH + MenuBtnGap + Mathf.Max(1, n) * (MenuBtnH + MenuBtnGap) - MenuBtnGap + MenuPad;
        }

        /// <summary>One menu button: rounded, with a hover colour; placed by RefreshTubeMenu.</summary>
        MenuItem MenuButton(TMP_FontAsset font, Action onClick, Func<string> tip)
        {
            var row = NewRect("Item", tubeMenu);
            PlaceV(row, MenuPad, 0f, MenuW, MenuBtnH);
            var item = new MenuItem();
            item.Rect = row;
            item.Bg = row.gameObject.AddComponent<Image>();
            item.Bg.color = MenuBtnIdle;
            RoundValueBox(item.Bg);
            item.Bg.raycastTarget = true;
            menuItems.Add(item);

            item.Label = NewText("Text", row, font, "", CtlFont, DigitLight);
            item.Label.fontStyle = FontStyles.Bold;
            item.Label.alignment = TextAlignmentOptions.Center;
            var lr = item.Label.rectTransform;
            lr.anchorMin = Vector2.zero; lr.anchorMax = Vector2.one;
            lr.offsetMin = new Vector2(4f, 0f); lr.offsetMax = new Vector2(-4f, 0f);

            var button = row.gameObject.AddComponent<Button>();
            button.transition = Selectable.Transition.None;
            var nav = new Navigation(); nav.mode = Navigation.Mode.None;
            button.navigation = nav;
            button.targetGraphic = item.Bg;
            button.onClick.AddListener(() =>
            {
                if (!item.Enabled) return;
                try { onClick(); }
                catch (Exception e) { Debug.LogException(e); }
                CloseTubeMenu();
                if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
            });
            var relay = AddTooltip(row.gameObject, tip);
            relay.OnHover = h => item.Hover = h;
            return item;
        }

        /// <summary>Labels and what can be done follow the tube while the menu is open.</summary>
        void RefreshTubeMenu()
        {
            if (tubeMenu == null || tubeMenuDot == null) return;
            var l = tubeMenuDot.Launcher;
            tubeMenuTitle.text = Strings.TubeWord.ToUpperInvariant() + " " + tubeMenuDot.Number + " (" + (tubeMenuDot.Stern ? Strings.Stern : Strings.Bow).ToUpperInvariant() + ")";
            PaintMenuItem(menuFlood, WillDrain(l) ? Strings.MenuDrain : Strings.MenuFlood, CanFlood(l));
            if (menuDoor != null)
                PaintMenuItem(menuDoor, DoorOpening(l) ? Strings.MenuDoorClose : Strings.MenuDoorOpen, TubeDoors.CanOpen(l) || TubeDoors.CanClose(l));
            PaintMenuItem(menuLaunch, Strings.MenuLaunch, CanLaunch(l));
            PaintMenuItem(menuMaintain, Strings.MenuMaintain, CanMaintain(l));
            PaintMenuItem(menuEscalate, Strings.MenuEscalate, CanEscalate(l));

            // only the buttons that can be used, stacked under the title
            float y = -MenuPad - MenuTitleH - MenuBtnGap;
            int shown = 0;
            // a fired tube still flooded: Drain first (getting it ready to reload), the door after
            bool drainFirst = TubeDoors.WetEmpty(l) && menuDoor != null;
            foreach (var item in MenuOrder(drainFirst))
            {
                if (item.Rect.gameObject.activeSelf != item.Enabled) item.Rect.gameObject.SetActive(item.Enabled);
                if (!item.Enabled) { item.Hover = false; continue; }
                item.Rect.anchoredPosition = new Vector2(MenuPad, y);
                y -= MenuBtnH + MenuBtnGap;
                shown++;
            }
            if (tubeMenuNone.gameObject.activeSelf != (shown == 0)) tubeMenuNone.gameObject.SetActive(shown == 0);
            float h = MenuHeight(shown);
            if (!Mathf.Approximately(tubeMenu.sizeDelta.y, h)) tubeMenu.sizeDelta = new Vector2(tubeMenu.sizeDelta.x, h);
        }

        static void PaintMenuItem(MenuItem item, string text, bool enabled)
        {
            item.Enabled = enabled;
            if (item.Label.text != text) item.Label.text = text;
            item.Bg.color = item.Fire ? (item.Hover ? MenuFireHover : MenuFireIdle) : (item.Hover ? MenuBtnHover : MenuBtnIdle);
            item.Label.color = DigitLight;
        }

        void CloseTubeMenu()
        {
            if (tubeMenu != null) Destroy(tubeMenu.gameObject);
            if (tubeMenuBlocker != null) Destroy(tubeMenuBlocker.gameObject);
            tubeMenu = tubeMenuBlocker = null;
            tubeMenuDot = null;
            menuFlood = menuDoor = menuLaunch = menuMaintain = menuEscalate = null;
            menuItems.Clear();
            tubeMenuNone = null;
            HideTip();
        }

        /// <summary>A click anywhere outside the menu closes it.</summary>
        sealed class MenuCloser : MonoBehaviour, IPointerDownHandler
        {
            public GyroCounterUI Owner;
            public void OnPointerDown(PointerEventData e) { if (Owner != null) Owner.CloseTubeMenu(); }
        }

        /// <summary>Keeps the menu current; closes it on Escape or when the tube window goes away.</summary>
        sealed class MenuWatch : MonoBehaviour
        {
            public GyroCounterUI Owner;
            void Update()
            {
                if (Owner == null) return;
                if (Input.GetKeyDown(KeyCode.Escape) || Owner.tubesPanel == null || !Owner.tubesPanel.gameObject.activeInHierarchy
                    || Owner.tubeMenuDot == null || !Owner.tubeDots.Contains(Owner.tubeMenuDot))
                {
                    Owner.CloseTubeMenu();
                    return;
                }
                Owner.RefreshTubeMenu();
            }
        }
    }
}
