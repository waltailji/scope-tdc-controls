using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;

namespace ScopeTdcControls
{
    /// <summary>
    /// TRUE bearing counter: where the scope (periscope or UZO) is looking, as a compass bearing
    /// (000-359), in the same rolling-drum style as the gyro angle counter. Its own window: it
    /// starts just above the TDC gyro angle counter, and once that counter has found its place the
    /// spot is saved (TruePosX/Y, screen fractions of its bottom centre) and kept: moving the gyro
    /// counters doesn't move it. Separate spot on the binoculars (TrueBinoPosX/Y). Shown with its
    /// check box in the PANEL list. "Anchor to gyros" in its menu (TrueAnchored, off by default)
    /// ties it to the TDC counter instead: it keeps its offset from there (TrueOffsetX/Y) and moves
    /// with it.
    /// True bearing = the scope's bearing from the bow + the boat's heading, as the game's own
    /// course dial at the scope works it out (PeriscopeCourseUI.ComputeAbsoluteCourse).
    /// Right-click it for its menu:
    ///   Simple: the digits alone, no TRUE label or degree sign (TrueSimple);
    ///   Show always: stays up while the rest of this mod's windows are hidden (sidebar button or
    ///   hotkey; TrueAlways, off by default). The game's own menus and hidden UI still hide it.
    ///   Lock position: dragging doesn't move it (TrueLocked, off by default).
    ///   Position top: near the top of the screen (a small margin below the edge), centred on the
    ///   bearing tape. Position bottom: centred above the game's periscope toolbar (its Tools
    ///   Panel), a counter's height clear of it. Either is saved as its spot.
    /// </summary>
    public partial class GyroCounterUI
    {
        const float TrueGap = 4f; // between this window and the TDC counter under it

        CounterRow trueRow;
        float trueLabelW;

        void BuildTrueBearing(TMP_FontAsset font, float labelW)
        {
            trueLabelW = labelW;
            trueRow = BuildCounterRow(transform, font, "TrueBearingCounter", Strings.TrueLabel, labelW, RowKind.True, GyroConfig.TrueSimple);
            trueRow.Absolute = true;
            var p = trueRow.Panel;
            p.anchorMin = p.anchorMax = new Vector2(0.5f, 0.5f);
            p.pivot = new Vector2(0.5f, 0f); // placed by its bottom edge, above the TDC counter
            p.localScale = Vector3.one * GyroConfig.Scale;
            AddTooltip(p.gameObject, () => Strings.TipTrueBearing);
            AddDrag(p.gameObject, false).TrueBearing = true;
            p.gameObject.AddComponent<TrueMenuRelay>().Owner = this;
        }

        /// <summary>Built again (simple mode switched), where it was, showing the same bearing.</summary>
        void RebuildTrueBearing()
        {
            if (trueRow == null) return;
            var old = trueRow.Panel;
            bool active = old.gameObject.activeSelf;
            Vector2 pos = old.anchoredPosition;
            int sibling = old.GetSiblingIndex();
            Destroy(old.gameObject);
            BuildTrueBearing(ResolveFont(), trueLabelW);
            trueRow.Panel.anchoredPosition = pos;
            trueRow.Panel.SetSiblingIndex(sibling);
            trueRow.Panel.gameObject.SetActive(active);
            float b = ScopeTrueBearing();
            if (!float.IsNaN(b)) { trueRow.Displayed = b; Drive(trueRow, b); }
        }

        /// <summary>Right-click on the TRUE counter: its menu.</summary>
        sealed class TrueMenuRelay : MonoBehaviour, IPointerClickHandler
        {
            public GyroCounterUI Owner;
            public void OnPointerClick(PointerEventData e)
            {
                if (e.button == PointerEventData.InputButton.Right && Owner != null) Owner.OpenTrueMenu(e.position);
            }
        }

        /// <summary>The scope's line of sight as a compass bearing, or NaN when there is no scope.</summary>
        static float ScopeTrueBearing()
        {
            try
            {
                var ctrl = ScopeAim.CurrentController();
                var scope = ctrl != null ? ctrl.Periscope : null;
                if (scope == null) return float.NaN;
                var boat = scope.ParentEntity;
                if (boat == null) return float.NaN;
                return Normalize(scope.LocalBearing + boat.transform.localEulerAngles.y);
            }
            catch { return float.NaN; }
        }

        // the stand-alone "True Bearing on Periscope" mod: while our windows are up, its counter is hidden
        const string StandaloneTrueObject = "TrueBearingOnPeriscope";
        static GameObject standaloneTrue;
        static float standaloneLookupAt;
        static bool loggedStandalone;

        /// <summary>
        /// Hide (or give back) the True Bearing on Periscope mod's counter: its object is switched
        /// off, which also stops its own update from showing it again; switched back on, it decides
        /// for itself as before. The object is found by name (it lives in DontDestroyOnLoad; Find
        /// sees only active objects, so it is kept once found), looked for every few seconds.
        /// </summary>
        static void SuppressStandalone(bool hide)
        {
            if (standaloneTrue == null)
            {
                if (!hide || Time.unscaledTime < standaloneLookupAt) return;
                standaloneLookupAt = Time.unscaledTime + 3f;
                standaloneTrue = GameObject.Find(StandaloneTrueObject);
                if (standaloneTrue == null) return;
                if (!loggedStandalone)
                {
                    loggedStandalone = true;
                    Debug.Log(ScopeTdcControlsMod.Tag + " True Bearing on Periscope found: our TRUE counter replaces it while our windows are up");
                }
            }
            if (standaloneTrue.activeSelf == hide) standaloneTrue.SetActive(!hide);
        }

        void UpdateTrueBearing()
        {
            if (trueRow == null) return;
            float b = ScopeTrueBearing();
            if (!float.IsNaN(b)) Drive(trueRow, b);
        }

        /// <summary>
        /// At its saved spot. Not placed yet: centred over the TDC counter, its bottom just above the
        /// counter's top (on the binoculars, where the counter is hidden: in the counter's own place),
        /// plus any old offset; saved there as soon as the counter's own spot is settled, and from
        /// then on it stays put whatever happens to the gyro counters.
        /// </summary>
        void PositionTrueBearing(bool binoculars)
        {
            if (trueRow == null || counterPanel == null || Screen.width <= 0 || Screen.height <= 0) return;
            if (GyroConfig.TrueAnchored)
            {
                trueRow.Panel.anchoredPosition = TrueBase(binoculars) + TrueOffset(binoculars);
                return;
            }
            float fx = binoculars ? GyroConfig.TrueBinoPosX : GyroConfig.TruePosX;
            float fy = binoculars ? GyroConfig.TrueBinoPosY : GyroConfig.TruePosY;
            if (!float.IsNaN(fx) && !float.IsNaN(fy))
            {
                trueRow.Panel.anchoredPosition = ToLocal(new Vector2(fx * Screen.width, fy * Screen.height));
                return;
            }
            trueRow.Panel.anchoredPosition = TrueBase(binoculars) + TrueOffset(binoculars);
            bool counterSettled = !GyroConfig.AnchorToCompass || (!float.IsNaN(GyroConfig.TapeAnchorX) && !float.IsNaN(GyroConfig.TapeAnchorY));
            if (counterSettled) SaveTruePos(binoculars); // its own spot from now on
        }

        /// <summary>A canvas point (local) in screen pixels.</summary>
        Vector2 ToScreen(Vector2 local)
        {
            return RectTransformUtility.WorldToScreenPoint(null, canvasRect.TransformPoint(local));
        }

        static Vector2 TrueOffset(bool binoculars)
        {
            return binoculars ? new Vector2(GyroConfig.TrueBinoOffsetX, GyroConfig.TrueBinoOffsetY)
                              : new Vector2(GyroConfig.TrueOffsetX, GyroConfig.TrueOffsetY);
        }

        static void SetTrueOffset(bool binoculars, Vector2 o, bool save)
        {
            if (binoculars) { GyroConfig.TrueBinoOffsetX = o.x; GyroConfig.TrueBinoOffsetY = o.y; }
            else { GyroConfig.TrueOffsetX = o.x; GyroConfig.TrueOffsetY = o.y; }
            if (!save) return;
            GyroConfig.Save(binoculars ? "TrueBinoOffsetX" : "TrueOffsetX", o.x);
            GyroConfig.Save(binoculars ? "TrueBinoOffsetY" : "TrueOffsetY", o.y);
        }

        /// <summary>
        /// "Anchor to gyros" switched: it stays where it is on screen, now kept as an offset from the
        /// TDC counter (on) or as its own spot (off).
        /// </summary>
        void ToggleTrueAnchored()
        {
            bool binoculars = InBinoculars();
            bool on = !GyroConfig.TrueAnchored;
            if (trueRow != null && counterPanel != null)
            {
                if (on) SetTrueOffset(binoculars, trueRow.Panel.anchoredPosition - TrueBase(binoculars), true);
                else
                {
                    GyroConfig.TrueAnchored = false; // so SaveTruePos stores the spot, not the offset
                    SaveTruePos(binoculars);
                }
            }
            GyroConfig.TrueAnchored = on;
            GyroConfig.Save("TrueAnchored", on);
            PositionTrueBearing(binoculars);
        }

        /// <summary>Saves where the counter is now: its spot, or its offset from the TDC counter while anchored (scope or binoculars).</summary>
        void SaveTruePos(bool binoculars)
        {
            if (trueRow == null || Screen.width <= 0 || Screen.height <= 0) return;
            if (GyroConfig.TrueAnchored)
            {
                if (counterPanel != null) SetTrueOffset(binoculars, trueRow.Panel.anchoredPosition - TrueBase(binoculars), true);
                return;
            }
            Vector2 s = ToScreen(trueRow.Panel.anchoredPosition);
            SetTruePos(binoculars, s.x / Screen.width, s.y / Screen.height, true);
        }

        static void SetTruePos(bool binoculars, float fx, float fy, bool save)
        {
            if (binoculars) { GyroConfig.TrueBinoPosX = fx; GyroConfig.TrueBinoPosY = fy; }
            else { GyroConfig.TruePosX = fx; GyroConfig.TruePosY = fy; }
            if (!save) return;
            GyroConfig.SavePrecise(binoculars ? "TrueBinoPosX" : "TruePosX", fx);
            GyroConfig.SavePrecise(binoculars ? "TrueBinoPosY" : "TruePosY", fy);
        }

        /// <summary>Moved by d (canvas units), as dragged (or by the keep-on-screen check); SaveTruePos stores it.</summary>
        void MoveTrue(Vector2 d)
        {
            if (trueRow == null || Screen.width <= 0 || Screen.height <= 0) return;
            bool binoculars = InBinoculars();
            if (GyroConfig.TrueAnchored) SetTrueOffset(binoculars, TrueOffset(binoculars) + d, false);
            else
            {
                Vector2 s = ToScreen(trueRow.Panel.anchoredPosition + d);
                SetTruePos(binoculars, s.x / Screen.width, s.y / Screen.height, false);
            }
            PositionTrueBearing(binoculars);
        }

        /// <summary>Where the counter's bottom centre goes before the dragged offset (canvas units).</summary>
        Vector2 TrueBase(bool binoculars)
        {
            float h = counterPanel.sizeDelta.y * GyroConfig.Scale;
            float bottom = binoculars
                ? counterPanel.anchoredPosition.y - counterPanel.pivot.y * h                            // the counter's bottom edge
                : counterPanel.anchoredPosition.y + (1f - counterPanel.pivot.y) * h + TrueGap * GyroConfig.Scale; // just above its top
            return new Vector2(counterPanel.anchoredPosition.x, bottom);
        }

        const float TruePlaceGap = 4f;       // above the toolbar, and kept from the screen's edges (1080p pixels)
        const float TrueTopMargin = 0.05f;   // Position top: its top edge this far (of the screen height) below the screen's top
        const string ToolsPanelPath = "/GUI/Viewport/PeriscopeUI/Tools Panel";

        /// <summary>
        /// Position top / bottom from the menu. Top: its top edge a small margin below the top of the
        /// screen, centred on the bearing tape (the tape's height isn't used: the game moves it with
        /// its UI mode, and it can sit right at the screen's edge). Bottom: centred above the game's
        /// periscope toolbar, a counter's height clear of it. Never off screen. Stored as the offset
        /// for where it is now (scope or binoculars).
        /// </summary>
        void PlaceTrue(bool top)
        {
            if (trueRow == null || counterPanel == null || Screen.width <= 0 || Screen.height <= 0) return;
            float k = canvas != null && canvas.scaleFactor > 0f ? canvas.scaleFactor : 1f;
            Vector2 size = trueRow.Panel.sizeDelta * GyroConfig.Scale * k; // screen pixels
            float edge = TruePlaceGap * k;
            Vector2 mn, mx;
            // the bottom centre (the counter's pivot), in screen pixels
            Vector2 screen = new Vector2(Screen.width * 0.5f, top ? Screen.height * (1f - TrueTopMargin) - size.y : Screen.height * 0.1f + size.y);
            if (top)
            {
                bool fresh = lastCompass != null && lastCompass.isActiveAndEnabled && Time.frameCount - lastCompassFrame <= 5;
                if (fresh && ScreenRect(lastCompass.rectTransform, out mn, out mx)) screen.x = (mn.x + mx.x) * 0.5f;
            }
            else
            {
                var bar = GameObject.Find(ToolsPanelPath);
                var rt = bar != null && bar.activeInHierarchy ? bar.transform as RectTransform : null;
                if (rt != null && ScreenRect(rt, out mn, out mx))
                    screen = new Vector2((mn.x + mx.x) * 0.5f, mx.y + edge + size.y); // a row's height above the toolbar
            }
            // whole on screen
            screen.x = Mathf.Clamp(screen.x, size.x * 0.5f + edge, Mathf.Max(size.x * 0.5f + edge, Screen.width - size.x * 0.5f - edge));
            screen.y = Mathf.Clamp(screen.y, edge, Mathf.Max(edge, Screen.height - size.y - edge));
            bool binoculars = InBinoculars();
            if (GyroConfig.TrueAnchored) SetTrueOffset(binoculars, ToLocal(screen) - TrueBase(binoculars), true);
            else SetTruePos(binoculars, screen.x / Screen.width, screen.y / Screen.height, true);
            PositionTrueBearing(binoculars);
        }
    }
}
