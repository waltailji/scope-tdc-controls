using System;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ScopeTdcControls
{
    /// <summary>
    /// A segmented selector, as in the Ships in Sight! panel: a rounded track with its options side
    /// by side, the chosen one under a gold thumb that slides across when the choice changes (by a
    /// click or from the TDC). The menu's target bearing follow-up (Follow | No follow) and parallax
    /// direction (Forward | Backward) use it.
    /// - Set moves the thumb without calling back (the panel's refresh does this every frame).
    /// - A click on another option calls Chosen with its index.
    /// - Interactable false: shown dimmed, the thumb still showing the state, clicks ignored
    ///   (parallax while it is set automatically).
    /// </summary>
    public partial class GyroCounterUI
    {
        static readonly Color SegTrack = new Color(0.14f, 0.15f, 0.16f, 0.95f);
        static readonly Color SegOnText = new Color(0.95f, 0.93f, 0.86f, 1f);
        static readonly Color SegOffText = new Color(0.95f, 0.93f, 0.86f, 0.5f);

        sealed class Segmented : MonoBehaviour
        {
            const float Speed = 22f;   // how quickly the thumb closes on its option (per second, exponential)
            const float Inset = 1.5f;  // the thumb's inset from the track's edge

            public Action<int> Chosen;
            public RectTransform Thumb;
            public TextMeshProUGUI[] Labels;
            public CanvasGroup Group;
            int count, target = -1;
            float pos;
            bool interactable = true;

            public void Init(int n) { count = Mathf.Max(1, n); Place(); }

            public bool Interactable
            {
                get { return interactable; }
                set
                {
                    if (interactable == value) return;
                    interactable = value;
                    if (Group != null) Group.alpha = value ? 1f : 0.55f;
                }
            }

            public void Set(int index)
            {
                index = Mathf.Clamp(index, 0, count - 1);
                if (index == target) return;
                bool first = target < 0;
                target = index;
                if (first || !isActiveAndEnabled) pos = index;
                Place();
            }

            public void Click(int index)
            {
                if (!interactable || index == target) return;
                Set(index);
                try { if (Chosen != null) Chosen(index); }
                catch (Exception e) { Debug.LogException(e); }
                if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
            }

            void OnEnable() { if (target >= 0) { pos = target; Place(); } } // shown again: where it should be, not sliding

            void Update()
            {
                if (target < 0 || Mathf.Approximately(pos, target)) return;
                pos = Mathf.Lerp(pos, target, 1f - Mathf.Exp(-Speed * Time.unscaledDeltaTime));
                if (Mathf.Abs(pos - target) < 0.004f) pos = target;
                Place();
            }

            /// <summary>The thumb where it is now; each label as bright as the thumb is under it.</summary>
            void Place()
            {
                if (Thumb == null || Labels == null) return;
                float p = Mathf.Max(0f, pos);
                Thumb.anchorMin = new Vector2(p / count, 0f);
                Thumb.anchorMax = new Vector2((p + 1f) / count, 1f);
                Thumb.offsetMin = new Vector2(Inset, Inset);
                Thumb.offsetMax = new Vector2(-Inset, -Inset);
                Thumb.gameObject.SetActive(target >= 0);
                for (int i = 0; i < count && i < Labels.Length; i++)
                    Labels[i].color = Color.Lerp(SegOffText, SegOnText, Mathf.Clamp01(1f - Mathf.Abs(p - i)));
            }
        }

        /// <summary>Turns an already placed rect into a segmented selector, a tooltip on each option.</summary>
        Segmented BuildSegmented(RectTransform r, TMP_FontAsset font, string[] names, Func<string>[] tips, Action<int> chosen)
        {
            var track = r.gameObject.AddComponent<Image>();
            track.color = SegTrack;
            Round(track, ButtonCornerRadius);
            track.raycastTarget = false;
            var seg = r.gameObject.AddComponent<Segmented>();
            seg.Group = r.gameObject.AddComponent<CanvasGroup>();
            seg.Chosen = chosen;

            seg.Thumb = NewRect("Thumb", r);
            var ti = seg.Thumb.gameObject.AddComponent<Image>();
            ti.color = ModernPressed;
            Round(ti, ButtonCornerRadius - 1f);
            ti.raycastTarget = false;

            int n = names.Length;
            seg.Labels = new TextMeshProUGUI[n];
            for (int i = 0; i < n; i++)
            {
                int index = i;
                var part = NewRect("Seg_" + names[i], r);
                part.anchorMin = new Vector2((float)i / n, 0f);
                part.anchorMax = new Vector2((float)(i + 1) / n, 1f);
                part.offsetMin = part.offsetMax = Vector2.zero;
                var hit = part.gameObject.AddComponent<Image>();
                hit.color = Color.clear; // takes the clicks
                var b = part.gameObject.AddComponent<Button>();
                b.targetGraphic = hit;
                b.transition = Selectable.Transition.None;
                var nav = new Navigation(); nav.mode = Navigation.Mode.None;
                b.navigation = nav;
                b.onClick.AddListener(() => seg.Click(index));
                if (tips != null && i < tips.Length && tips[i] != null) AddTooltip(part.gameObject, tips[i]);

                var t = NewText("Text", part, font, names[i], CtlFont, SegOffText);
                t.fontStyle = FontStyles.Bold;
                t.alignment = TextAlignmentOptions.Center;
                var tr = t.rectTransform;
                tr.anchorMin = Vector2.zero; tr.anchorMax = Vector2.one;
                tr.offsetMin = tr.offsetMax = Vector2.zero;
                seg.Labels[i] = t;
            }
            seg.Init(n);
            return seg;
        }
    }
}
