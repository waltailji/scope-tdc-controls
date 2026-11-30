using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UBOAT.Game.Core;
using UBOAT.Game.Scene;
using UBOAT.Game.Scene.Camera;
using UBOAT.Game.Scene.Entities;
using UBOAT.Game.Scene.Items;
using UBOAT.Game.UI;
using UBOAT.Game.UI.Periscope;
using UnityEngine;

namespace ScopeTdcControls
{
    /// <summary>
    /// The game's own torpedo solution preview on the map (TorpedoSalvoPreviewUI: the wedge from
    /// the tubes along the set gyro angle, a fan for a salvo) also while our launch lamp is green,
    /// and worked out from the TDC alone.
    ///  - Shown: the game shows it only in map view with its torpedo panel open; here map view with
    ///    the lamp green will do as well.
    ///  - From the TDC: the game takes the selected target's real position and its estimated
    ///    distance, course and speed (from the stadimeter, chronometer and course tools). Here the
    ///    target is where the TDC puts it (its bearing and range from the boat), heading where its
    ///    angle on the bow says, at its speed, met by a torpedo at the TDC's torpedo speed. No target
    ///    needs to be selected, and the game's record of a target is left as it is: what the wedge
    ///    shows is what the TDC is set to, right or wrong.
    /// Still the game's: the drawing, a checked flooded tube, and its "disable torpedo solution
    /// previews" setting.
    /// </summary>
    static class MapSolutionPreview
    {
        static TorpedoSalvoPreviewUI preview;   // the game's one, seen when it re-checks itself
        static bool lastReady;

        static FieldInfo queuedField, queueField, cameraField, gameUiField;
        static MethodInfo updateStateMethod;
        static bool resolved, broken;

        static bool Resolve()
        {
            if (resolved) return !broken;
            resolved = true;
            try
            {
                var t = typeof(TorpedoSalvoPreviewUI);
                queuedField = AccessTools.Field(t, "updateStateQueued");
                queueField = AccessTools.Field(t, "executionQueue");
                cameraField = AccessTools.Field(t, "mainCamera");
                gameUiField = AccessTools.Field(t, "gameUI");
                updateStateMethod = AccessTools.Method(t, "UpdateState");
                broken = queuedField == null || queueField == null || cameraField == null || gameUiField == null || updateStateMethod == null;
            }
            catch { broken = true; }
            if (broken) Debug.LogWarning(ScopeTdcControlsMod.Tag + " map solution preview: the game's preview has changed, left to the game");
            return !broken;
        }

        static bool InMap()
        {
            var cam = cameraField.GetValue(null) as MainCamera;
            return cam != null && cam.CurrentMode == CameraMode.Map;
        }

        static TorpedoLaunchersUI Panel()
        {
            var ui = gameUiField.GetValue(null) as GameUI;
            return ui != null ? ui.CurrentTorpedoLaunchersUI : null;
        }

        /// <summary>
        /// In place of the game's check, when ours applies: map view, the game's panel closed (it
        /// reads that panel's tubes and salvo spread, so it must exist), our lamp green. Then the
        /// preview is kept updating, as the game does with the panel open.
        /// </summary>
        internal static bool TakeOver(TorpedoSalvoPreviewUI ui)
        {
            preview = ui;
            if (!Resolve()) return false;
            try
            {
                var panel = Panel();
                if (!GyroConfig.MapSolution || !InMap() || panel == null || panel.IsOpened || !GyroCounterUI.LaunchReady()) return false;
                if (!(bool)queuedField.GetValue(ui))
                {
                    var queue = queueField.GetValue(null) as ExecutionQueue;
                    if (queue == null) return false;
                    queuedField.SetValue(ui, true);
                    queue.AddUpdateListener((Action)Delegate.CreateDelegate(typeof(Action), ui, updateStateMethod));
                }
                return true;
            }
            catch (Exception e)
            {
                broken = true;
                Debug.LogWarning(ScopeTdcControlsMod.Tag + " map solution preview failed: " + e.Message);
                return false;
            }
        }

        // ---- the TDC in place of the target and its estimates (called from the game's preview code) ----

        const float KnotsToMs = 0.514444f;

        static TorpedoCalculator Tdc()
        {
            if (!GyroConfig.MapSolution) return null; // setting off: the game's own target and estimates
            try { return GyroCounterUI.TdcForMap(); } catch { return null; }
        }

        /// <summary>"A target is selected": the TDC is there (it holds the target), else the game's own test.</summary>
        public static bool HasTarget(PlayerShip ship)
        {
            if (Tdc() != null) return true;
            return ship != null && ship.TorpedoesTarget != null;
        }

        /// <summary>The selected target's observation, or null (no target: the TDC's values are used anyway).</summary>
        public static DirectObservation Observation(PlayerShip observator, PlayerShip ship)
        {
            try
            {
                var target = ship != null ? ship.TorpedoesTarget : null;
                return target != null && observator != null ? observator.GetObservation(target) : null;
            }
            catch { return null; }
        }

        /// <summary>The TDC's range (m); NaN when it holds none (the game then hides the preview).</summary>
        public static float Distance(DirectObservation o)
        {
            var tdc = Tdc();
            if (tdc == null) return o != null ? o.EstimatedDistance : float.NaN;
            float d = tdc.DistanceToTarget;
            return d > 0f && !float.IsInfinity(d) ? d : float.NaN;
        }

        /// <summary>The TDC's target speed (m/s).</summary>
        public static float Velocity(DirectObservation o)
        {
            var tdc = Tdc();
            if (tdc == null) return o != null ? o.EstimatedVelocity : float.NaN;
            float v = tdc.TargetSpeed * KnotsToMs;
            return float.IsNaN(v) || float.IsInfinity(v) ? float.NaN : Mathf.Max(0f, v);
        }

        /// <summary>
        /// The target's course from the TDC (degrees, compass): its bearing + 180 - angle on the bow
        /// (relative to our bow, an AOB to starboard heading to our right), plus our heading.
        /// </summary>
        public static float Course(DirectObservation o)
        {
            var tdc = Tdc();
            if (tdc == null) return o != null ? o.EstimatedCourse : float.NaN;
            var ship = GyroCounterUI.ShipForMap();
            if (ship == null) return float.NaN;
            return Mathf.Repeat(ship.transform.eulerAngles.y + tdc.TargetBearing + 180f - tdc.AngleOnBow, 360f);
        }

        /// <summary>The target's position as the TDC has it: its bearing (from our bow) and range from the boat.</summary>
        public static Vector3 TargetPosition(PlayerShip ship)
        {
            var tdc = Tdc();
            if (tdc == null || ship == null)
            {
                var target = ship != null ? ship.TorpedoesTarget : null;
                return target != null ? target.transform.position : Vector3.zero;
            }
            float b = tdc.TargetBearing * Mathf.Deg2Rad;
            float d = tdc.DistanceToTarget;
            if (!(d > 0f) || float.IsInfinity(d)) d = 1f; // direction only; the range is Distance()'s
            var dir = ship.transform.TransformDirection(new Vector3(Mathf.Sin(b), 0f, Mathf.Cos(b)));
            dir.y = 0f;
            return ship.transform.position + dir.normalized * d;
        }

        /// <summary>
        /// The salvo's width (m) at the TDC's range, in place of the game's torpedo panel slider
        /// (which the TDC and the tube group's spread setting never move). As the boat fires a salvo
        /// (PlayerShip.LaunchAllTorpedoesInternal): n checked flooded tubes leave S apart, S the
        /// spread angle set on their tube group, so the fan is (n - 1) x S wide; one tube: 0.
        /// </summary>
        public static float SpreadWidth(TorpedoLaunchersUI panel)
        {
            var tdc = Tdc();
            if (tdc == null)
            {
                if (panel == null) return 0f;
                return panel.SalvoSpread.Value;
            }
            var ship = GyroCounterUI.ShipForMap();
            var tubes = ship != null ? ship.TorpedoLaunchers : null;
            if (tubes == null) return 0f;
            int n = 0;
            TorpedoLauncherGroup group = null;
            foreach (var t in tubes)
            {
                if (t == null || !t.IsMarkedForLaunch) continue;
                if (t.CurrentState != TorpedoLauncher.State.Flooding && t.CurrentState != TorpedoLauncher.State.Flooded) continue;
                n++;
                if (group == null) group = t.Group;
            }
            if (n < 2 || group == null) return 0f;
            float fan = (n - 1) * Mathf.Abs(group.SetSalvoSpreadAngle);
            float d = Distance(null);
            if (float.IsNaN(d) || !(fan > 0f)) return 0f;
            return 2f * d * Mathf.Tan(Mathf.Min(fan, 170f) * 0.5f * Mathf.Deg2Rad);
        }

        /// <summary>The TDC's torpedo speed (m/s), what its gyro angle was worked out for.</summary>
        public static float TorpedoSpeed(PlayerShip ship)
        {
            var tdc = Tdc();
            if (tdc != null && tdc.TorpedoSpeed > 0f) return tdc.TorpedoSpeed * KnotsToMs;
            return ship != null && ship.TorpedoAttackSettings != null ? ship.TorpedoAttackSettings.TorpedoSpeed : 0f;
        }

        /// <summary>
        /// The preview's reads of the target and its estimates, swapped for the calls above:
        ///   ship.TorpedoesTarget (truth test)               -> HasTarget(ship)
        ///   ship.GetObservation(ship.TorpedoesTarget)       -> Observation(ship, ship)
        ///   ship.TorpedoesTarget.transform.position         -> TargetPosition(ship)
        ///   obs.EstimatedDistance / Course / Velocity       -> Distance / Course / Velocity(obs)
        ///   ship.TorpedoAttackSettings.TorpedoSpeed         -> TorpedoSpeed(ship)
        ///   panel.SalvoSpread.Value                         -> SpreadWidth(panel)
        /// Each swap takes the same values off the stack and leaves the same type on it.
        /// </summary>
        internal static IEnumerable<CodeInstruction> FromTdc(IEnumerable<CodeInstruction> instructions, string where)
        {
            var list = new List<CodeInstruction>(instructions);
            var getTarget = AccessTools.PropertyGetter(typeof(PlayerShip), "TorpedoesTarget");
            var getObservation = AccessTools.Method(typeof(Observator), "GetObservation", new[] { typeof(Entity) });
            var getTransform = AccessTools.PropertyGetter(typeof(Component), "transform");
            var getPosition = AccessTools.PropertyGetter(typeof(Transform), "position");
            var getSettings = AccessTools.PropertyGetter(typeof(PlayerShip), "TorpedoAttackSettings");
            var getTorpSpeed = AccessTools.PropertyGetter(typeof(PlayerShipTorpedoAttackSettings), "TorpedoSpeed");
            var getSpread = AccessTools.PropertyGetter(typeof(TorpedoLaunchersUI), "SalvoSpread");
            var spreadValue = AccessTools.Field(typeof(SalvoSpread), "Value");
            var estimates = new Dictionary<MethodInfo, string>
            {
                { AccessTools.PropertyGetter(typeof(DirectObservation), "EstimatedDistance"), "Distance" },
                { AccessTools.PropertyGetter(typeof(DirectObservation), "EstimatedCourse"), "Course" },
                { AccessTools.PropertyGetter(typeof(DirectObservation), "EstimatedVelocity"), "Velocity" },
            };
            var me = typeof(MapSolutionPreview);
            int swaps = 0;
            for (int i = 0; i < list.Count; i++)
            {
                var ins = list[i];
                CodeInstruction swap = null;
                int remove = 0; // instructions after ins also replaced
                if (ins.Calls(getTarget) && i + 1 < list.Count)
                {
                    var next = list[i + 1];
                    var nextMethod = next.operand as MethodInfo;
                    if (next.Calls(getObservation)) { swap = new CodeInstruction(OpCodes.Call, AccessTools.Method(me, "Observation")); remove = 1; }
                    else if (next.Calls(getTransform) && i + 2 < list.Count && list[i + 2].Calls(getPosition)) { swap = new CodeInstruction(OpCodes.Call, AccessTools.Method(me, "TargetPosition")); remove = 2; }
                    else if (nextMethod != null && nextMethod.Name == "op_Implicit" && nextMethod.ReturnType == typeof(bool)) { swap = new CodeInstruction(OpCodes.Call, AccessTools.Method(me, "HasTarget")); remove = 1; }
                }
                else if (ins.Calls(getSettings) && i + 1 < list.Count && list[i + 1].Calls(getTorpSpeed))
                {
                    swap = new CodeInstruction(OpCodes.Call, AccessTools.Method(me, "TorpedoSpeed")); remove = 1;
                }
                else if (ins.Calls(getSpread) && i + 1 < list.Count && list[i + 1].LoadsField(spreadValue))
                {
                    swap = new CodeInstruction(OpCodes.Call, AccessTools.Method(me, "SpreadWidth")); remove = 1;
                }
                else if (ins.operand is MethodInfo && estimates.ContainsKey((MethodInfo)ins.operand) && (ins.opcode == OpCodes.Callvirt || ins.opcode == OpCodes.Call))
                {
                    swap = new CodeInstruction(OpCodes.Call, AccessTools.Method(me, estimates[(MethodInfo)ins.operand]));
                }
                if (swap == null) continue;
                swap.labels.AddRange(ins.labels);
                swap.blocks.AddRange(ins.blocks);
                for (int k = 1; k <= remove; k++) { swap.labels.AddRange(list[i + k].labels); swap.blocks.AddRange(list[i + k].blocks); }
                list[i] = swap;
                list.RemoveRange(i + 1, remove);
                swaps++;
            }
            int expected = where == "Update" ? 12 : 5; // as the game's code stood (2026.1 patch 21)
            if (swaps != expected)
                Debug.LogWarning(ScopeTdcControlsMod.Tag + " map solution preview: " + swaps + " of " + expected + " reads in " + where + " taken from the TDC (the game's preview has changed)");
            else if (GyroConfig.DebugLog) Debug.Log(ScopeTdcControlsMod.Tag + "[debug] map solution preview: " + swaps + " reads in " + where + " taken from the TDC");
            return list;
        }

        /// <summary>Each frame: when the lamp turns green or stops being green in map view, the preview re-checks.</summary>
        internal static void Tick()
        {
            if (preview == null || broken || !Resolve()) return;
            bool ready;
            try { ready = GyroConfig.MapSolution && InMap() && GyroCounterUI.LaunchReady(); }
            catch { ready = false; }
            if (ready == lastReady) return;
            lastReady = ready;
            try { Traverse.Create(preview).Method("ValidateQueuedUpdate").GetValue(); }
            catch { }
        }
    }

    [HarmonyPatch(typeof(TorpedoSalvoPreviewUI), "UpdateState")]
    static class TorpedoSalvoPreviewUI_UpdateState_Patch
    {
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            return MapSolutionPreview.FromTdc(instructions, "UpdateState");
        }
    }

    [HarmonyPatch(typeof(TorpedoSalvoPreviewUI), "Update")]
    static class TorpedoSalvoPreviewUI_Update_Patch
    {
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            return MapSolutionPreview.FromTdc(instructions, "Update");
        }
    }

    [HarmonyPatch(typeof(TorpedoSalvoPreviewUI), "ValidateQueuedUpdate")]
    static class TorpedoSalvoPreviewUI_ValidateQueuedUpdate_Patch
    {
        static bool Prefix(TorpedoSalvoPreviewUI __instance)
        {
            return !MapSolutionPreview.TakeOver(__instance); // ours handled it: skip the game's (which would hide it)
        }
    }
}
