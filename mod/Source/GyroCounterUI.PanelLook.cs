using System;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ScopeTdcControls
{
    /// <summary>
    /// - The PANEL section's transparency slider: how see-through the off-white dial windows'
    ///   backgrounds are (0 % = as painted, up to MaxTransparency); what is drawn on them stays solid.
    ///   The gyro angle / true bearing counters and the menu keep their own dark look.
    /// - The dial buttons left of the gyro angle counter rows (target bearing by the TDC row, gyro
    ///   setting by the bow / stern rows) pop up while the mouse is over their row, the gap or
    ///   the button's place.
    /// - The settings panel opens beside the menu: to its left when the menu is in the right half
    ///   of the screen, to its right in the left half.
    /// </summary>
    public partial class GyroCounterUI
    {
        const float MaxTransparency = 95f;  // percent
        const float BearingIconLinger = 0.1f; // seconds the button stays after the mouse leaves

        /// <summary>The off-white windows' background alpha, after the transparency setting.</summary>
        static float BoxAlpha { get { return BoxColor.a * (1f - Mathf.Clamp(GyroConfig.PanelTransparency, 0f, MaxTransparency) / 100f); } }

        /// <summary>Every off-white window's background at the transparency set now (and the light's colour).</summary>
        static void ApplyBoxAlpha()
        {
            Color c = BoxColor * InteriorTint();
            c.a = BoxAlpha;
            for (int i = boxFrames.Count - 1; i >= 0; i--)
            {
                if (boxFrames[i] == null) { boxFrames.RemoveAt(i); continue; }
                boxFrames[i].color = c;
            }
        }

        // ------------------------------------------------------------------ the slider

        sealed class PanelSlider : MonoBehaviour, IPointerDownHandler, IDragHandler, IPointerUpHandler, IBeginDragHandler, IEndDragHandler
        {
            public RectTransform Track, Fill, Knob;
            public TextMeshProUGUI Value;
            public float Max;
            public Func<float> Get;
            public Action<float> Set;      // while dragging
            public Action<float> Commit;   // let go: save
            float shown = -1f;

            public void OnPointerDown(PointerEventData e) { Move(e); }
            public void OnBeginDrag(PointerEventData e) { }
            public void OnDrag(PointerEventData e) { Move(e); }
            public void OnEndDrag(PointerEventData e) { }
            public void OnPointerUp(PointerEventData e)
            {
                try { if (Commit != null) Commit(Get()); } catch (Exception ex) { Debug.LogException(ex); }
                if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
            }

            void Move(PointerEventData e)
            {
                Vector2 lp;
                if (Track == null || !RectTransformUtility.ScreenPointToLocalPointInRectangle(Track, e.position, e.pressEventCamera, out lp)) return;
                var r = Track.rect;
                float f = r.width > 0f ? Mathf.Clamp01((lp.x - r.xMin) / r.width) : 0f;
                float v = Mathf.Round(f * Max / 5f) * 5f; // 5 % steps
                try { if (Set != null) Set(v); } catch (Exception ex) { Debug.LogException(ex); }
                Show();
            }

            void Update() { if (Get != null && !Mathf.Approximately(Get(), shown)) Show(); }

            void Show()
            {
                shown = Get != null ? Get() : 0f;
                float f = Max > 0f ? Mathf.Clamp01(shown / Max) : 0f;
                if (Fill != null) Fill.anchorMax = new Vector2(f, 1f);
                if (Knob != null) Knob.anchorMin = Knob.anchorMax = new Vector2(f, 0.5f);
                if (Value != null) Value.text = Mathf.RoundToInt(shown) + " %";
            }
        }

        /// <summary>A labelled slider row in the PANEL section: name on the left, value on the right, the track under them.</summary>
        void MakeTransparencySlider(TMP_FontAsset font, ref float y, float inner)
        {
            var row = NewRect("Opt_Transparency", controlsPanel);
            float h = RowH + 8f;
            PlaceV(row, CPad, y, inner, h);
            y -= h + RowGap;
            var hit = row.gameObject.AddComponent<Image>();
            hit.color = Color.clear;
            hit.raycastTarget = true;
            AddTooltip(row.gameObject, () => Strings.TipPanelTransparency);

            var label = NewText("Text", row, font, Strings.PanelTransparency, CtlFont, DigitLight);
            label.alignment = TextAlignmentOptions.TopLeft;
            var lr = label.rectTransform;
            lr.anchorMin = new Vector2(0f, 1f); lr.anchorMax = new Vector2(1f, 1f); lr.pivot = new Vector2(0.5f, 1f);
            lr.sizeDelta = new Vector2(-4f, 14f); lr.anchoredPosition = new Vector2(2f, 0f);
            var value = NewText("Value", row, font, "", CtlFont, ModernAccent);
            value.alignment = TextAlignmentOptions.TopRight;
            var vr = value.rectTransform;
            vr.anchorMin = new Vector2(0f, 1f); vr.anchorMax = new Vector2(1f, 1f); vr.pivot = new Vector2(0.5f, 1f);
            vr.sizeDelta = new Vector2(-4f, 14f); vr.anchoredPosition = new Vector2(-2f, 0f);

            // the track: an inset groove with a gold fill up to the knob
            var track = NewRect("Track", row);
            track.anchorMin = new Vector2(0f, 0f); track.anchorMax = new Vector2(1f, 0f); track.pivot = new Vector2(0.5f, 0f);
            track.sizeDelta = new Vector2(-16f, 6f); track.anchoredPosition = new Vector2(0f, 5f);
            var ti = track.gameObject.AddComponent<Image>();
            ti.color = ModernInset;
            Round(ti, 3f);
            ti.raycastTarget = false;
            var fill = NewRect("Fill", track);
            fill.anchorMin = Vector2.zero; fill.anchorMax = new Vector2(0f, 1f);
            fill.offsetMin = fill.offsetMax = Vector2.zero;
            var fi = fill.gameObject.AddComponent<Image>();
            fi.color = ModernPressed;
            Round(fi, 3f);
            fi.raycastTarget = false;
            var knob = NewRect("Knob", track);
            knob.pivot = new Vector2(0.5f, 0.5f);
            knob.sizeDelta = new Vector2(12f, 12f);
            var ki = knob.gameObject.AddComponent<Image>();
            ki.sprite = CircleSprite();
            ki.color = ModernAccent;
            ki.raycastTarget = false;

            var s = row.gameObject.AddComponent<PanelSlider>();
            s.Track = track; s.Fill = fill; s.Knob = knob; s.Value = value;
            s.Max = MaxTransparency;
            s.Get = () => GyroConfig.PanelTransparency;
            s.Set = v => { GyroConfig.PanelTransparency = v; ApplyBoxAlpha(); };
            s.Commit = v => GyroConfig.Save("PanelTransparency", v);
        }

        // ------------------------------------------------------------------ dial buttons on hover

        /// <summary>Marks a dial button that pops up on hover (the keep-on-screen check leaves it out).</summary>
        sealed class HoverPopIcon : MonoBehaviour
        {
            public float Until; // shown until then after the mouse leaves
        }

        /// <summary>
        /// The dial buttons left of the counter rows show only while the mouse is over their row:
        /// the target bearing button by the TDC row, the gyro setting buttons by the bow / stern rows.
        /// </summary>
        void UpdateBearingIconHover()
        {
            if (counterPanel != null && bearingIconBtn != null) PopOnHover(counterPanel, bearingIconBtn);
            if (rcvRowA != null && rcvRowA.Icon != null) PopOnHover(rcvRowA.Panel, (RectTransform)rcvRowA.Icon.transform);
            if (rcvRowB != null && rcvRowB.Icon != null) PopOnHover(rcvRowB.Panel, (RectTransform)rcvRowB.Icon.transform);
        }

        /// <summary>
        /// The button shows while the mouse is over its row, the gap beside it or the button's place
        /// (shown or not), and for a moment after the mouse leaves.
        /// </summary>
        void PopOnHover(RectTransform row, RectTransform icon)
        {
            var pop = icon.GetComponent<HoverPopIcon>() ?? icon.gameObject.AddComponent<HoverPopIcon>();
            bool over = false;
            if (row.gameObject.activeInHierarchy && canvas != null && canvas.enabled)
            {
                Vector2 lp;
                if (RectTransformUtility.ScreenPointToLocalPointInRectangle(row, Input.mousePosition, null, out lp))
                {
                    var r = row.rect;
                    // the row, the gap and where the button is (shown or not)
                    float left = r.xMin - (-icon.anchoredPosition.x) - icon.sizeDelta.x;
                    over = lp.x >= left && lp.x <= r.xMax && lp.y >= r.yMin && lp.y <= r.yMax;
                }
            }
            if (over) pop.Until = Time.unscaledTime + BearingIconLinger;
            bool show = over || Time.unscaledTime < pop.Until;
            if (icon.gameObject.activeSelf != show) icon.gameObject.SetActive(show);
        }

        // ------------------------------------------------------------------ settings beside the menu

        readonly Vector3[] sideCorners = new Vector3[4];
        const float SettingsSideGap = 4f;

        /// <summary>The settings panel beside the menu, top edges level, on the side with more room.</summary>
        void PlaceSettingsBeside()
        {
            if (settingsPanel == null || controlsPanel == null) return;
            controlsPanel.GetWorldCorners(sideCorners); // overlay canvas: screen pixels
            float cx = (sideCorners[0].x + sideCorners[2].x) * 0.5f;
            bool toLeft = cx > Screen.width * 0.5f;
            settingsPanel.anchorMin = settingsPanel.anchorMax = new Vector2(toLeft ? 0f : 1f, 1f);
            settingsPanel.pivot = new Vector2(toLeft ? 1f : 0f, 1f);
            settingsPanel.anchoredPosition = new Vector2(toLeft ? -SettingsSideGap : SettingsSideGap, 0f);
        }
    }
}
