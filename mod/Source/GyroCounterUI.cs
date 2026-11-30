using System;
using System.Collections.Generic;
using System.Reflection;
using DWS.Common.InjectionFramework;
using HarmonyLib;
using TMPro;
using UBOAT.Game.Core.Serialization;
using UBOAT.Game.Scene.Entities;
using UBOAT.Game.Scene.Interactions;
using UBOAT.Game.Scene.Items;
using UBOAT.Game.UI;
using UBOAT.Game.UI.Periscope;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ScopeTdcControls
{
    /// <summary>
    /// Overlay drawn while the periscope / UZO view is open.
    ///
    ///  Under the bearing tape:        Beside the periscope raise/lower control:
    ///     [ 3 5 7 ° (o) ]               [ (o) PEILUNG    ]
    ///                                   [ FOLGEN         ]
    ///                                   [ NICHT FOLGEN   ]
    ///                                   [ EMPFÄNGER      ]
    ///                                   [ AUS ] [ BUG ] [ HECK ]  (stacked)
    ///
    /// Positions are taken from the game UI while it is visible and then held,
    /// so hiding the game UI (Alt) does not move anything.
    /// </summary>
    [NonSerializedInGameState]
    public partial class GyroCounterUI : MonoBehaviour
    {
        // ---- counter layout (reference pixels at 1080p, before Scale) ----
        const float DigitW = 15f;
        const float DigitH = 21f;
        const float DigitGap = 1.5f;
        const float Pad = 3f;

        // ---- controls layout ----
        const float RowH = 20f;
        const float RowGap = 3f;
        const float CPad = 5f;
        const float CtlFont = 11f;
        const float HeaderFont = 10f;

        const float SyncTolerance = 3.5f; // same tolerance as the TDC's own "gyro set" light
        const float TipDelay = 0.35f;
        const float TipMaxWidth = 280f;

        static readonly Color FrameEdge = new Color(0.62f, 0.50f, 0.28f, 1f);
        static readonly Color DrumBlack = new Color(0.04f, 0.04f, 0.04f, 1f);
        static readonly Color DrumWhite = new Color(0.92f, 0.90f, 0.84f, 1f);
        static readonly Color DigitLight = new Color(0.95f, 0.93f, 0.86f, 1f);
        static readonly Color DigitDark = new Color(0.06f, 0.06f, 0.06f, 1f);
        static readonly Color LabelColor = new Color(0.86f, 0.74f, 0.48f, 1f);
        static readonly Color BtnIdle = new Color(0.20f, 0.18f, 0.14f, 1f);
        static readonly Color BtnHover = new Color(0.30f, 0.26f, 0.19f, 1f);
        static readonly Color BtnSelected = new Color(0.74f, 0.60f, 0.33f, 1f);
        static readonly Color LampGreen = new Color(0.35f, 1f, 0.40f, 1f);
        static readonly Color LampRed = new Color(1f, 0.25f, 0.18f, 1f);
        static readonly Color LampAmber = new Color(1f, 0.72f, 0.22f, 1f);
        static readonly Color LampBlue = new Color(0.30f, 0.62f, 1f, 1f);

        static GyroCounterUI instance;
        static PeriscopeUI periscopeUI;
        /// <summary>The periscope / UZO view is open (its UI is up).</summary>
        public static bool ScopeViewActive { get { return periscopeUI != null && periscopeUI.isActiveAndEnabled; } }
        static RawImage lastCompass;
        static int lastCompassFrame = -100;
        static bool userHidden;

        // positions remembered while the game UI is visible (canvas-local, before offsets)
        static bool hasControlsLatch;
        static Vector2 controlsLatch;
        // the counter's spot is taken from the bearing tape once (when it has held still a moment),
        // saved as TapeAnchorX/Y, and kept from then on: it no longer follows the tape
        static Vector2 tapeCandidate;
        static float tapeStableSince = -1f;
        const float TapeSettleTime = 0.5f;
        static Vector2 controlsLatchPivot = new Vector2(0f, 0.5f);

        static AccessTools.FieldRef<PeriscopeUI, TorpedoCalculator> tdcField;
        static AccessTools.FieldRef<PeriscopeUI, TextMeshProUGUI> fontSourceField;
        static AccessTools.FieldRef<PeriscopeUI, Toggle> followToggleField;
        static AccessTools.FieldRef<TorpedoFireControlBoxes, TorpedoLauncherGroup> bowReceiverField;
        static AccessTools.FieldRef<TorpedoFireControlBoxes, TorpedoLauncherGroup> sternReceiverField;
        static AccessTools.FieldRef<TorpedoFireControlBoxes, Periscope> uzoField, obsScopeField, attackScopeField;
        static FieldInfo elevatorUpField, elevatorDownField;
        static MethodInfo followUpMethod;
        static bool fieldsResolved;
        static Sprite circleSprite, glowSprite;

        Canvas canvas;
        RectTransform canvasRect;
        RectTransform counterPanel;
        RectTransform controlsPanel;
        RectTransform tipPanel;
        TextMeshProUGUI tipText;
        Lamp followLamp;
        Btn btnSettings;
        Segmented segFollow;              // Follow | No follow
        Btn btnResetSizes, btnResetPositions;
        RectTransform settingsPanel;      // drop-down under the control panel
        RectTransform settingsContent;    // its rows, scrolled inside the drop-down
        const float SetRowH = 17f, SetRowGap = 1f; // the drop-down's rows: tighter than the control panel's
        float checkRowH = RowH, checkRowGap = RowGap;
        bool settingsOpen;
        readonly List<Check> checks = new List<Check>();
        readonly List<Check> windowChecks = new List<Check>(); // the WINDOWS check boxes, always on the panel

        sealed class Check
        {
            public Image Fill;
            public Image Bg;
            public Func<bool> Get;
            public Func<bool> Enabled;   // null = always; false = greyed out and can't be clicked
            public TextMeshProUGUI Label;
            public bool Hover;
        }
        CounterRow tdcRow;   // TDC gyro angle (the movable panel)
        CounterRow parRow;   // TDC parallax correction, attached below tdcRow
        CounterRow rcvRowA;  // active receiver (or Bow when all receivers are shown)
        CounterRow rcvRowB;  // Stern, only when all receivers are shown
        Segmented segParallax;            // Forward | Backward
        Image unmannedVeil;
        TextMeshProUGUI unmannedNote;
        RectTransform raiseBtn, lowerBtn;   // raise fully / lower fully, beside the stock raise/lower control
        Canvas elevatorLayer;               // their own low canvas: other UI (ours and other mods') draws over them
        Image raiseBg, lowerBg, raiseIcon, lowerIcon;
        bool raiseHover, lowerHover;
        static Sprite raiseSprite, lowerSprite;
        TorpedoCalculator stationTdc;
        Interactable tdcStation;
        readonly Vector3[] corners = new Vector3[4];
        bool loggedControlsAnchor;

        /// <summary>One labelled drum readout: [ LABEL | 3 5 7 ° ]</summary>
        sealed class CounterRow
        {
            public RectTransform Panel;
            public TextMeshProUGUI Label;
            public TextMeshProUGUI Side;
            public readonly List<RectTransform> Strips = new List<RectTransform>(); // most significant first
            public readonly List<TextMeshProUGUI[]> Digits = new List<TextMeshProUGUI[]>(); // the 11 slots of each drum
            public readonly List<int> Patched = new List<int>(); // slot relabelled "0" during 359 -> 000, or -1
            public Lamp RowLamp;          // TDC row: blue follow lamp; receiver rows: gyro-set lamp
            public GameObject LampSlot;   // shown / hidden with its lamp

            public void AddDrum(RectTransform strip, TextMeshProUGUI[] digits)
            {
                Strips.Add(strip);
                Digits.Add(digits);
                Patched.Add(-1);
            }
            public float Displayed = float.NaN;
            public bool Signed;  // shows +/- and the magnitude (parallax) instead of 000-359
            public bool Absolute; // always 000-359 (true bearing), even with the L/R display
            public bool Tenths;
            public TorpedoLauncherGroup ShownGroup; // receiver rows: the tube group on display
            public GameObject Icon;       // receiver rows: dial icon for that end's gyro setting panel
        }

        /// <summary>Double-click on a receiver row.</summary>
        sealed class DoubleClickRelay : MonoBehaviour, IPointerClickHandler
        {
            public Action OnDoubleClick;
            public void OnPointerClick(PointerEventData e)
            {
                if (e.button == PointerEventData.InputButton.Left && e.clickCount == 2 && OnDoubleClick != null) OnDoubleClick();
            }
        }

        Func<string> pendingTip;
        HoverRelay tipSource;   // the element the pop-up belongs to
        float pendingTipTime;
        bool tipShown;

        // ------------------------------------------------------------------ hooks

        public static void Attach(PeriscopeUI ui)
        {
            periscopeUI = ui;
            quitting = false; // back in a game after "exit to menu"
            GyroConfig.Load();
            Strings.Resolve();
            TdcOperator.Apply(); // so the station bar's TDC button reflects the setting
            if (!GyroConfig.Enabled) { if (instance != null) instance.SetVisible(false); return; }

            if (instance == null)
            {
                var go = new GameObject("ScopeTdcControls");
                DontDestroyOnLoad(go);
                instance = go.AddComponent<GyroCounterUI>();
            }
            instance.Build();
            instance.ScheduleOnScreenCheck(3f); // once everything has found its place
            instance.SetVisible(!userHidden);
            SidebarButton.Ensure(ui, OnSidebarButton);
        }

        /// <summary>The sidebar button: show or hide the control panel (remembered in the config).</summary>
        static void OnSidebarButton(bool visible)
        {
            GyroConfig.ControlsVisible = visible;
            GyroConfig.Save("ControlsVisible", visible);
            SidebarButton.SetState(visible);
            if (!visible && instance != null) instance.HideTip();
        }

        public static void Detach(PeriscopeUI ui)
        {
            if (periscopeUI == ui) periscopeUI = null;
            if (instance != null)
            {
                instance.HideTip();
                instance.SetVisible(false);
            }
            ScopeAim.Stop();
            PeriscopeTravel.Stop();
            SuppressStandalone(false);
        }

        public static void ReportCompass(RawImage img)
        {
            if (img == null || !img.isActiveAndEnabled) return;
            lastCompass = img;
            lastCompassFrame = Time.frameCount;
        }

        // ------------------------------------------------------------------ build

        void Build()
        {
            if (canvas == null)
            {
                canvas = gameObject.AddComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                var scaler = gameObject.AddComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(1920f, 1080f);
                scaler.matchWidthOrHeight = 1f;
                gameObject.AddComponent<GraphicRaycaster>();
                canvasRect = (RectTransform)transform;
            }
            canvas.sortingOrder = GyroConfig.SortingOrder;

            if (counterPanel != null) Destroy(counterPanel.gameObject);
            if (trueRow != null && trueRow.Panel != null) Destroy(trueRow.Panel.gameObject);
            trueRow = null;
            if (controlsPanel != null) Destroy(controlsPanel.gameObject);
            if (tipPanel != null) Destroy(tipPanel.gameObject);
            if (elevatorLayer != null) Destroy(elevatorLayer.gameObject); // with the raise / lower fully buttons
            elevatorLayer = null;
            if (dialsPanel != null) Destroy(dialsPanel.gameObject);
            if (switchesPanel != null) Destroy(switchesPanel.gameObject);
            if (leverPanel != null) Destroy(leverPanel.gameObject);
            if (directionsPanel != null) Destroy(directionsPanel.gameObject);
            if (torpedoPanel != null) Destroy(torpedoPanel.gameObject);
            if (spreadPanel != null) Destroy(spreadPanel.gameObject);
            spreadPanel = null;
            spreadGroup = null;
            spreadDials.Clear();
            spreadMotorSwitch = null;
            aobMotorSwitch = null;
            anchorIcons.Clear();
            if (tubesPanel != null) Destroy(tubesPanel.gameObject);
            tubesPanel = null;
            CloseTubeMenu();
            tubeLevers.Clear();
            tubeDots.Clear();
            tubesFor = null;
            tubesRetryAt = 0f;
            if (turnPanel != null) Destroy(turnPanel.gameObject);
            turnPanel = null;
            turnGroup = null;
            turnDials.Clear();
            if (bearingPanel != null) Destroy(bearingPanel.gameObject);
            bearingPanel = null;
            bearingGroup = null;
            bearingDials.Clear();
            bearingIconBtn = null; // destroyed with the counter
            iconToggles.Clear();
            if (gyroSetPanel != null) Destroy(gyroSetPanel.gameObject);
            gyroSetPanel = null;
            gyroSetDials.Clear();
            gyroSetKnobs.Clear();
            if (gyroSetWheel != null) gyroSetWheelAngle = gyroSetWheel.FreeAngle; // the wheel stays where it was left
            gyroSetWheel = null;
            fastHandle = null;
            fastLampMinus = fastLampPlus = null;
            if (sternSetPanel != null) Destroy(sternSetPanel.gameObject);
            sternSetPanel = null;
            sternSetDials.Clear();
            if (sternCrank != null) sternCrankAngle = sternCrank.FreeAngle; // the crank stays where it was left
            sternCrank = null;
            torpedoPanel = null;
            torpedoSignature = null;
            torpKnobs.Clear();
            counterPanel = controlsPanel = tipPanel = raiseBtn = lowerBtn = dialsPanel = switchesPanel = leverPanel = null;
            directionsPanel = null;
            segFollow = null;
            directionsBoxes = null;
            directionsRetryAt = 0f;
            dirKnobs.Clear();
            switchesBoxes = null;
            switchesRetryAt = 0f;
            knobs.Clear();
            dialsGroup = null;
            dials.Clear();
            tdcRow = parRow = rcvRowA = rcvRowB = null;
            segParallax = null;
            followLamp = null;
            btnSettings = null;
            btnHotkey = null;
            capturingKey = false;
            settingsPanel = null; // destroyed with controlsPanel
            settingsContent = null;
            checks.Clear();
            windowChecks.Clear();
            pendingTip = null;
            tipShown = false;

            TMP_FontAsset font = ResolveFont();
            BuildCounter(font);
            if (GyroConfig.ShowControls) BuildControls(font);
            if (GyroConfig.ElevatorButtons) BuildElevatorButtons();
            if (GyroConfig.ShowDials) BuildDials(font);
            if (GyroConfig.ShowSwitches) BuildSwitches(font);
            BuildLever(font); // always built; ShowLever only hides it
            BuildSpread(font); // always built; shown by the Einzelschuß switch or its check box
            BuildTurnRate(font); // always built; shown with "Show angular speed setting"
            BuildBearing(font); // always built; shown with its check box or the counter's dial icon
            BuildGyroSet(font); // always built; shown with its check box or a dial icon (bow receiver row, tube window)
            BuildSternGyroSet(font); // likewise for the stern (stern receiver row, Aft row of the tube window)
            if (GyroConfig.ShowDirections) BuildDirections(font);
            BuildTooltip(font);
            RaiseOverlays();
        }

        /// <summary>
        /// Draw order: the raise / lower fully buttons beneath every window of this mod (on a
        /// canvas of their own, just above the stock control), the control panel (with its settings drop-down)
        /// above every other window, and the pop-up tooltip above everything. Called whenever a
        /// window is (re)built later, since a new window would otherwise land on top.
        /// </summary>
        void RaiseOverlays()
        {
            contentScanAt = 0f; // every build ends here: tint its new parts this frame, before they are drawn white
            if (elevatorLayer != null) elevatorLayer.transform.SetAsFirstSibling();
            if (controlsPanel != null) controlsPanel.SetAsLastSibling();
            if (tipPanel != null) tipPanel.SetAsLastSibling();
        }

        // ------------------------------------------------------------------ raise fully / lower fully

        void BuildElevatorButtons()
        {
            if (raiseSprite == null) raiseSprite = ArrowToBarSprite(true);
            if (lowerSprite == null) lowerSprite = ArrowToBarSprite(false);
            // a nested canvas sorted just above the stock raise / lower control (see SyncElevatorLayer),
            // not at our canvas's high order, so any other window, also another mod's, can go over them
            var layer = NewRect("ElevatorButtons", transform);
            layer.anchorMin = Vector2.zero; layer.anchorMax = Vector2.one;
            layer.offsetMin = layer.offsetMax = Vector2.zero; // same rect as our canvas: ToLocal positions still fit
            elevatorLayer = layer.gameObject.AddComponent<Canvas>();
            elevatorLayer.overrideSorting = true;
            elevatorLayer.sortingOrder = 0;
            layer.gameObject.AddComponent<GraphicRaycaster>();
            raiseBtn = MakeIconButton("RaiseFully", raiseSprite, () => PeriscopeTravel.Toggle(periscopeUI, +1),
                                      () => Strings.TipRaiseFully, h => raiseHover = h, out raiseBg, out raiseIcon);
            lowerBtn = MakeIconButton("LowerFully", lowerSprite, () => PeriscopeTravel.Toggle(periscopeUI, -1),
                                      () => Strings.TipLowerFully, h => lowerHover = h, out lowerBg, out lowerIcon);
            raiseBtn.SetParent(layer, false);
            lowerBtn.SetParent(layer, false);
            SyncElevatorLayer();
        }

        /// <summary>
        /// The buttons' canvas: shown and hidden with ours, sorted one above the stock raise / lower
        /// control's canvas (never above ours), so they cover the scene and the stock control only.
        /// </summary>
        void SyncElevatorLayer()
        {
            if (elevatorLayer == null) return;
            bool on = canvas != null && canvas.enabled;
            if (elevatorLayer.enabled != on) elevatorLayer.enabled = on;
            int order = canvas != null ? canvas.sortingOrder - 1 : 0;
            ResolveFields();
            var stock = elevatorUpField != null && periscopeUI != null ? elevatorUpField.GetValue(periscopeUI) as Component : null;
            var stockCanvas = stock != null ? stock.GetComponentInParent<Canvas>() : null;
            if (stockCanvas != null) order = Mathf.Min(stockCanvas.rootCanvas.sortingOrder + 1, order);
            if (elevatorLayer.sortingOrder != order) elevatorLayer.sortingOrder = order;
        }

        RectTransform MakeIconButton(string name, Sprite icon, Action onClick, Func<string> tip, Action<bool> hover,
                                     out Image bg, out Image iconImage)
        {
            var r = NewRect(name, transform);
            r.anchorMin = r.anchorMax = r.pivot = new Vector2(0.5f, 0.5f);
            r.sizeDelta = new Vector2(30f, 30f);
            bg = r.gameObject.AddComponent<Image>();
            bg.color = BtnIdle;
            bg.raycastTarget = true;
            var edge = r.gameObject.AddComponent<Outline>();
            edge.effectColor = FrameEdge;
            edge.effectDistance = new Vector2(1f, -1f);

            var ir = NewRect("Icon", r);
            ir.anchorMin = Vector2.zero; ir.anchorMax = Vector2.one;
            ir.offsetMin = new Vector2(3f, 2f); ir.offsetMax = new Vector2(-3f, -2f);
            iconImage = ir.gameObject.AddComponent<Image>();
            iconImage.sprite = icon;
            iconImage.color = DigitLight;
            iconImage.preserveAspect = true;
            iconImage.raycastTarget = false;

            var button = r.gameObject.AddComponent<Button>();
            button.transition = Selectable.Transition.None;
            var nav = new Navigation(); nav.mode = Navigation.Mode.None;
            button.navigation = nav;
            button.targetGraphic = bg;
            button.onClick.AddListener(() =>
            {
                try { onClick(); }
                catch (Exception e) { Debug.LogException(e); }
                if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
            });
            var relay = AddTooltip(r.gameObject, tip);
            relay.OnHover = hover;
            return r;
        }

        /// <summary>Above the stock raise button / below the stock lower button; hidden when that control isn't shown.</summary>
        void UpdateElevatorButtons(bool uiHidden)
        {
            if (raiseBtn == null || lowerBtn == null) return;
            Vector2 mn = Vector2.zero, mx = Vector2.zero;
            bool have = !uiHidden && ElevatorRect(out mn, out mx);
            if (raiseBtn.gameObject.activeSelf != have) { raiseBtn.gameObject.SetActive(have); lowerBtn.gameObject.SetActive(have); }
            if (!have) return;

            Vector2 lmin = ToLocal(mn), lmax = ToLocal(mx);
            // as wide as the stock control, about a third as tall
            float width = Mathf.Max(lmax.x - lmin.x, 22f);
            float height = Mathf.Max(width * 0.35f, 9f);
            float cx = (lmin.x + lmax.x) * 0.5f;
            const float gap = 4f;
            raiseBtn.sizeDelta = lowerBtn.sizeDelta = new Vector2(width, height);
            raiseBtn.anchoredPosition = new Vector2(cx, lmax.y + gap + height * 0.5f);
            lowerBtn.anchoredPosition = new Vector2(cx, lmin.y - gap - height * 0.5f);

            PaintTravel(raiseBg, raiseIcon, PeriscopeTravel.Direction > 0, raiseHover);
            PaintTravel(lowerBg, lowerIcon, PeriscopeTravel.Direction < 0, lowerHover);
        }

        static void PaintTravel(Image bg, Image icon, bool active, bool hover)
        {
            bg.color = active ? BtnSelected : (hover ? BtnHover : BtnIdle);
            icon.color = active ? DigitDark : DigitLight;
        }

        /// <summary>White arrow to a bar: up (⤒) for raise fully, down (⤓) for lower fully.</summary>
        static Sprite ArrowToBarSprite(bool up)
        {
            const int S = 48, SS = 4;
            var tex = new Texture2D(S, S, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.hideFlags = HideFlags.HideAndDontSave;
            var px = new Color[S * S];
            for (int y = 0; y < S; y++)
                for (int x = 0; x < S; x++)
                {
                    int hits = 0;
                    for (int sy = 0; sy < SS; sy++)
                        for (int sx = 0; sx < SS; sx++)
                        {
                            float fx = x + (sx + 0.5f) / SS;
                            float fy = y + (sy + 0.5f) / SS;
                            if (!up) fy = S - fy; // draw the "up" shape, mirrored for "down"
                            bool bar = fx >= 10f && fx <= 38f && fy >= 37f && fy <= 42f;
                            // arrow head: apex (24, 33), base (9..39) at y 17
                            bool head = fy >= 17f && fy <= 33f && Mathf.Abs(fx - 24f) <= (33f - fy) * (15f / 16f);
                            bool stem = fx >= 20f && fx <= 28f && fy >= 6f && fy < 17f;
                            if (bar || head || stem) hits++;
                        }
                    px[y * S + x] = new Color(1f, 1f, 1f, hits / (float)(SS * SS));
                }
            tex.SetPixels(px);
            tex.Apply();
            var sp = Sprite.Create(tex, new Rect(0, 0, S, S), new Vector2(0.5f, 0.5f), 100f);
            sp.hideFlags = HideFlags.HideAndDontSave;
            return sp;
        }

        const float RowLabelFont = 9.5f;
        const float RowStackGap = 3f;

        enum RowKind { Tdc, Parallax, Receiver, True }

        void BuildCounter(TMP_FontAsset font)
        {
            // one label column wide enough for every label, so all rows line up
            float labelW = 0f;
            foreach (var s in new[] { Strings.TdcLabel, Strings.ParallaxLabel, Strings.Bow, Strings.Stern, Strings.TrueLabel })
                labelW = Mathf.Max(labelW, TextWidth(font, s, RowLabelFont));
            labelW = Mathf.Ceil(labelW) + 4f;

            tdcRow = BuildCounterRow(transform, font, "GyroCounter", Strings.TdcLabel, labelW, RowKind.Tdc);
            counterPanel = tdcRow.Panel;
            counterPanel.anchorMin = counterPanel.anchorMax = new Vector2(0.5f, 0.5f);
            counterPanel.localScale = Vector3.one * GyroConfig.Scale;
            AddTooltip(counterPanel.gameObject, () => Strings.TipCounter);
            AddDrag(counterPanel.gameObject, false).Counter = true;
            counterPanel.gameObject.AddComponent<GyroMenuRelay>().Owner = this; // right-click: Lock position
            BuildBearingIcon(); // the dial icon left of the counter: target bearing window

            // "TDC not manned": grey veil over the TDC row (only its own rect, the
            // hanging rows are hidden then anyway) and a small note under it
            var veil = NewRect("UnmannedVeil", counterPanel);
            veil.anchorMin = Vector2.zero; veil.anchorMax = Vector2.one;
            veil.offsetMin = veil.offsetMax = Vector2.zero;
            unmannedVeil = veil.gameObject.AddComponent<Image>();
            unmannedVeil.color = new Color(0.10f, 0.10f, 0.10f, 0.62f);
            unmannedVeil.raycastTarget = false;
            veil.gameObject.SetActive(false);

            unmannedNote = NewText("UnmannedNote", counterPanel, font, Strings.TdcNotManned, 10f, LabelColor);
            unmannedNote.fontStyle = FontStyles.Italic;
            unmannedNote.alignment = TextAlignmentOptions.Center;
            var nr = unmannedNote.rectTransform;
            nr.anchorMin = nr.anchorMax = new Vector2(0.5f, 0f);
            nr.pivot = new Vector2(0.5f, 1f);
            nr.sizeDelta = new Vector2(counterPanel.sizeDelta.x + 40f, 14f);
            nr.anchoredPosition = new Vector2(0f, -2f);
            unmannedNote.gameObject.SetActive(false);

            // parallax and receiver rows hang under the TDC row, left-aligned so the drums line up,
            // and move with it (Ctrl+drag on any row moves the whole stack)
            if (GyroConfig.ShowParallax)
            {
                parRow = BuildCounterRow(counterPanel, font, "ParallaxCounter", Strings.ParallaxLabel, labelW, RowKind.Parallax);
                HangUnder(parRow.Panel);
                AddTooltip(parRow.Panel.gameObject, () => Strings.TipParallaxCounter);
                AddDrag(parRow.Panel.gameObject, false).Counter = true;
                parRow.Panel.gameObject.AddComponent<GyroMenuRelay>().Owner = this;
            }

            rcvRowA = BuildReceiverRow(font, "ReceiverCounterA", labelW);
            rcvRowB = BuildReceiverRow(font, "ReceiverCounterB", labelW);

            BuildTrueBearing(font, labelW); // its own window, above this one by default
        }

        CounterRow BuildReceiverRow(TMP_FontAsset font, string name, float labelW)
        {
            var row = BuildCounterRow(counterPanel, font, name, Strings.Bow, labelW, RowKind.Receiver);
            HangUnder(row.Panel);
            AddTooltip(row.Panel.gameObject, () => Strings.TipReceiverCounter);
            AddDrag(row.Panel.gameObject, false).Counter = true;
            row.Panel.gameObject.AddComponent<GyroMenuRelay>().Owner = this;
            row.Panel.gameObject.AddComponent<DoubleClickRelay>().OnDoubleClick = () => OnReceiverDoubleClick(row);
            // dial icon on its left: the gyro setting panel of the end the row shows (bow or stern)
            var icon = LeftOfRowIcon(row.Panel, "GyroSetIcon");
            MakeIconToggle(icon,
                () => RowIsStern(row) ? GyroConfig.ShowSternGyroSet : GyroConfig.ShowGyroSet,
                () => { if (RowIsStern(row)) ToggleSternSetWindow(); else ToggleGyroSetWindow(); },
                () => RowIsStern(row) ? Strings.TipSternSetIcon : Strings.TipGyroSetIcon);
            row.Icon = icon.gameObject;
            icon.gameObject.AddComponent<HoverPopIcon>();
            icon.gameObject.SetActive(false); // pops up while the mouse is over the row (UpdateBearingIconHover)
            row.Panel.gameObject.SetActive(false);
            return row;
        }

        /// <summary>
        /// Double-click a receiver row:
        ///   all receivers shown: switch the receiver to that tube group;
        ///   active receiver only: switch to the other group.
        /// Then turn the scope so the TDC's gyro angle matches the angle that
        /// group's gyros are already set to (follow-up is switched on for that).
        /// Tubes checked at the other end are unchecked, so tubes, receiver and
        /// parallax all refer to the same end.
        /// </summary>
        void OnReceiverDoubleClick(CounterRow row)
        {
            try
            {
                var tdc = Tdc();
                if (tdc == null || !IsTdcManned(tdc)) return;
                TorpedoLauncherGroup bow, stern;
                ReceiverGroups(out bow, out stern);

                TorpedoLauncherGroup target;
                if (GyroConfig.ActiveReceiverOnly)
                {
                    var active = tdc.GyroAngleReceiver;
                    if (active == null) return;
                    target = ReferenceEquals(active, bow) ? stern : bow;
                }
                else target = row.ShownGroup;
                if (target == null) return;

                float gyro = target.SetGyroAngle; // the angle that group's gyros already hold
                bool toStern = IsSternGroup(target);
                var setting = toStern ? GyroAngleReceiverSetting.Stern : GyroAngleReceiverSetting.Bow;

                // tubes first (changing them clears manual receiver picks), then disconnect the
                // receiver while the scope swings, so the TDC's passing gyro angles don't drag
                // the target group's gyros along; connect it once the TDC angle matches
                TubeSelection.KeepOnlyEnd(toStern);
                SetReceiver(GyroAngleReceiverSetting.Off);

                // the TDC must take its bearing from this scope for the aim to work
                TransmitterOverride.Clear();
                SetFollowUp(true);
                ScopeAim.Start(gyro, toStern, () => SetReceiver(setting));
                HideTip();
            }
            catch (Exception e) { Debug.LogException(e); }
        }

        static bool RowIsStern(CounterRow row) { return row.ShownGroup != null && IsSternGroup(row.ShownGroup); }

        static void HangUnder(RectTransform r)
        {
            r.anchorMin = r.anchorMax = new Vector2(0f, 0f);
            r.pivot = new Vector2(0f, 1f);
            r.anchoredPosition = new Vector2(0f, -RowStackGap);
        }

        /// <summary>A counter row; simple: the drums alone (no label, sign slot, degree sign or lamp room).</summary>
        CounterRow BuildCounterRow(Transform parent, TMP_FontAsset font, string name, string label, float labelW, RowKind kind, bool simple = false)
        {
            var row = new CounterRow();
            row.Panel = NewRect(name, parent);
            row.Signed = kind == RowKind.Parallax;
            row.Tenths = GyroConfig.ShowTenths;
            var p = row.Panel;
            Frame(p, true, CounterCornerRadius);
            var drumFont = ImpactFont(font); // the time to impact's font (Roboto Black), else the panel's

            float x = Pad + 1f;
            row.Label = NewText("Label", p, font, label, RowLabelFont, LabelColor);
            row.Label.fontStyle = FontStyles.Bold;
            row.Label.alignment = TextAlignmentOptions.Center;
            PlaceH(row.Label.rectTransform, x, labelW, DigitH);
            if (simple) row.Label.gameObject.SetActive(false);
            else x += labelW + 2f;

            // sign / L-R slot: reserved in every row whenever any row needs it, so the drums align
            if (!simple && (GyroConfig.LeftRight || GyroConfig.ShowParallax))
            {
                row.Side = NewText("Side", p, font, "", DigitH * 0.7f, LabelColor);
                row.Side.fontStyle = FontStyles.Bold;
                row.Side.alignment = TextAlignmentOptions.Center;
                PlaceH(row.Side.rectTransform, x, DigitW - 3f, DigitH);
                x += DigitW - 3f + DigitGap;
            }

            for (int i = 0; i < 3; i++)
            {
                MakeDrum(row, p, drumFont, x, false);
                x += DigitW + DigitGap;
            }

            if (row.Tenths)
            {
                var dot = NewText("Dot", p, font, ".", DigitH * 0.8f, DigitLight);
                dot.alignment = TextAlignmentOptions.Bottom;
                PlaceH(dot.rectTransform, x - DigitGap, 5f, DigitH);
                x += 4f;
                MakeDrum(row, p, drumFont, x, true);
                x += DigitW + DigitGap;
            }
            if (drumFont != null && drumFont != font)
            {
                // the time to impact's plain material, at its stroke weight (ImpactTimeWeight)
                try
                {
                    var mat = PlainMaterial(drumFont, font);
                    foreach (var drum in row.Digits)
                        foreach (var d in drum) d.fontSharedMaterial = mat;
                }
                catch (Exception e) { Debug.LogWarning(ScopeTdcControlsMod.Tag + " counter font material: " + e.Message); }
            }

            if (simple)
            {
                p.sizeDelta = new Vector2(x - DigitGap + Pad + 1f, DigitH + Pad * 2f);
                return row;
            }

            var deg = NewText("Deg", p, font, "°", DigitH * 0.6f, DigitLight);
            deg.alignment = TextAlignmentOptions.Top;
            PlaceH(deg.rectTransform, x - DigitGap, 8f, DigitH);
            x += 8f;

            if (GyroConfig.ShowSyncLamp)
            {
                x += 3f;
                if (kind == RowKind.Tdc || kind == RowKind.Receiver)
                {
                    var slot = NewRect(kind == RowKind.Tdc ? "FollowSlot" : "SyncSlot", p);
                    PlaceH(slot, x, 12f, DigitH);
                    var hit = slot.gameObject.AddComponent<Image>();
                    hit.color = Color.clear; // invisible hover / click target
                    row.LampSlot = slot.gameObject;
                    if (kind == RowKind.Tdc)
                    {
                        // blue follow lamp: lit while NOT following; click it to switch follow-up
                        row.RowLamp = MakeLamp(slot, new Vector2(0.5f, 0.5f), Vector2.zero, 9f, LampBlue);
                        var btn = slot.gameObject.AddComponent<Button>();
                        btn.transition = Selectable.Transition.None;
                        btn.targetGraphic = hit;
                        btn.onClick.AddListener(() =>
                        {
                            var tdc = Tdc();
                            if (tdc != null) SetFollowUp(!tdc.BearingFollowUpEnabled);
                            if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
                        });
                        AddTooltip(slot.gameObject, () => Strings.TipFollowLamp);
                    }
                    else
                    {
                        // gyro-set lamp: only on the row of the selected receiver
                        row.RowLamp = MakeLamp(slot, new Vector2(0.5f, 0.5f), Vector2.zero, 9f, LampGreen);
                        AddTooltip(slot.gameObject, () => Strings.TipSyncLamp);
                        slot.gameObject.SetActive(false);
                    }
                }
                x += 12f; // keep all rows the same width
            }

            p.sizeDelta = new Vector2(x + Pad, DigitH + Pad * 2f);
            return row;
        }

        void BuildControls(TMP_FontAsset font)
        {
            controlsPanel = NewRect("GyroControls", transform);
            controlsPanel.anchorMin = controlsPanel.anchorMax = new Vector2(0.5f, 0.5f);
            Frame(controlsPanel, true, MenuCornerRadius);

            // width = widest label
            string[] labels = { Strings.BearingHeader, Strings.ParallaxHeader, Strings.PanelHeader, Strings.ResetSizes, Strings.ResetPositions, "+ " + Strings.SettingsHeader };
            string[] windowLabels = { Strings.WinTrueBearing, Strings.WinGyros, Strings.WinDials, Strings.WinBearing, Strings.WinSpread, Strings.WinTurnRate, Strings.WinSwitches, Strings.WinDirections, Strings.WinTubes, Strings.WinGyroSet, Strings.WinSternSet, Strings.WinTorpedo, Strings.WinLever };
            float inner = 80f;
            foreach (var s in labels) inner = Mathf.Max(inner, Mathf.Ceil(TextWidth(font, s, CtlFont)) + 18f);
            foreach (var s in windowLabels) inner = Mathf.Max(inner, Mathf.Ceil(TextWidth(font, s, CtlFont)) + 26f); // check box rows
            inner = Mathf.Max(inner, Mathf.Ceil(TextWidth(font, Strings.ModTitle, CtlFont)) + 10f);
            // the two parallax buttons sit side by side
            float parW = Mathf.Max(Mathf.Max(Mathf.Ceil(TextWidth(font, Strings.ParForward, CtlFont)), Mathf.Ceil(TextWidth(font, Strings.ParBackward, CtlFont))),
                                   Mathf.Max(Mathf.Ceil(TextWidth(font, Strings.FollowBtn, CtlFont)), Mathf.Ceil(TextWidth(font, Strings.NoFollowBtn, CtlFont)))) + 12f;
            inner = Mathf.Max(inner, parW * 2f + RowGap);

            // the transparency slider's name and value share a line
            inner = Mathf.Max(inner, Mathf.Ceil(TextWidth(font, Strings.PanelTransparency, CtlFont) + TextWidth(font, "95 %", CtlFont)) + 16f);
            float y = -CPad;

            // --- title: the mod's name; hover for version and author ---
            var title = NewText("Title", controlsPanel, font, Strings.ModTitle, CtlFont, DigitLight);
            title.fontStyle = FontStyles.Bold;
            title.alignment = TextAlignmentOptions.Center;
            title.raycastTarget = true;
            PlaceV(title.rectTransform, CPad, y, inner, RowH);
            AddTooltip(title.gameObject, () => "<b>" + Strings.ModTitle + "</b>\nv" + ScopeTdcControlsMod.Version + " " + Strings.ByAuthor);
            // caret at the right of the title: roll the panel up to its title bar and down again
            var caretHit = NewRect("Caret", controlsPanel);
            PlaceV(caretHit, CPad + inner - RowH, y, RowH, RowH);
            var caretBg = caretHit.gameObject.AddComponent<Image>();
            caretBg.color = Color.clear;
            var caretBtn = caretHit.gameObject.AddComponent<Button>();
            caretBtn.transition = Selectable.Transition.None;
            caretBtn.targetGraphic = caretBg;
            caretBtn.onClick.AddListener(TogglePanelCollapsed);
            AddTooltip(caretHit.gameObject, () => Strings.TipCollapse);
            caretArrow = NewRect("Arrow", caretHit);
            caretArrow.anchorMin = caretArrow.anchorMax = caretArrow.pivot = new Vector2(0.5f, 0.5f);
            caretArrow.sizeDelta = new Vector2(9f, 7f);
            var caretImg = caretArrow.gameObject.AddComponent<Image>();
            caretImg.sprite = TriangleSprite();
            caretImg.color = DigitLight;
            caretImg.raycastTarget = false;
            controlsTitleObjects = new List<GameObject> { title.gameObject, caretHit.gameObject };
            y -= RowH + RowGap;
            controlsCollapsedH = CPad + RowH + CPad;
            Divider(ref y, inner);

            // --- target bearing follow-up: blue lamp in the header = NOT following ---
            y = Header(font, Strings.BearingHeader, y, inner, true, () => Strings.TipBearingHeader);
            var fol = NewRect("Sel_Follow", controlsPanel);
            PlaceV(fol, CPad, y, inner, RowH);
            segFollow = BuildSegmented(fol, font, new[] { Strings.FollowBtn, Strings.NoFollowBtn },
                new Func<string>[] { () => Strings.TipFollow, () => Strings.TipNoFollow },
                i => SetFollowUp(i == 0));
            y -= RowH + RowGap;
            Divider(ref y, inner);

            // --- parallax direction ---
            y = Header(font, Strings.ParallaxHeader, y, inner, false, () => Strings.TipParallaxHeader);
            var par = NewRect("Sel_Parallax", controlsPanel);
            PlaceV(par, CPad, y, inner, RowH);
            segParallax = BuildSegmented(par, font, new[] { Strings.ParForward, Strings.ParBackward },
                new Func<string>[] { () => Strings.TipParForward, () => Strings.TipParBackward },
                i => SetParallax(i == 0 ? Parallax.Forward : Parallax.Backward));
            y -= RowH + RowGap;
            Divider(ref y, inner);

            // --- extra windows on/off: independent, so check boxes ---
            y = Header(font, Strings.PanelHeader, y, inner, false, () => Strings.TipWindowsHeader);
            windowChecks.Clear();
            MakeCheck(font, Strings.WinTrueBearing, ref y, inner, () => GyroConfig.ShowTrueBearing, v => { GyroConfig.ShowTrueBearing = v; GyroConfig.Save("ShowTrueBearing", v); HideTip(); }, () => Strings.TipWinTrueBearing, controlsPanel, windowChecks);
            MakeCheck(font, Strings.WinGyros, ref y, inner, () => GyroConfig.ShowGyros, v => { GyroConfig.ShowGyros = v; GyroConfig.Save("ShowGyros", v); HideTip(); }, () => Strings.TipWinGyros, controlsPanel, windowChecks);
            MakeCheck(font, Strings.WinDials, ref y, inner, () => GyroConfig.ShowDials, v => { if (v != GyroConfig.ShowDials) ToggleDialsWindow(); }, () => Strings.TipWinDials, controlsPanel, windowChecks);
            MakeCheck(font, Strings.WinBearing, ref y, inner, () => GyroConfig.ShowBearing, v => { if (v != GyroConfig.ShowBearing) SetBearingWindow(v); }, () => Strings.TipWinBearing, controlsPanel, windowChecks);
            MakeCheck(font, Strings.WinSpread, ref y, inner, () => GyroConfig.ShowSpread, v => { if (v != GyroConfig.ShowSpread) ToggleSpreadWindow(); }, () => Strings.TipWinSpread, controlsPanel, windowChecks);
            MakeCheck(font, Strings.WinTurnRate, ref y, inner, () => GyroConfig.ShowAngularSpeed,
                v => { GyroConfig.ShowAngularSpeed = v; GyroConfig.Save("ShowAngularSpeed", v); HideTip(); },
                () => TurnRateAvailable() ? Strings.TipWinTurnRate : Strings.TipWinTurnRate + Strings.TurnRateUnavailable,
                controlsPanel, windowChecks, TurnRateAvailable); // greyed out on a TDC without the knob
            MakeCheck(font, Strings.WinSwitches, ref y, inner, () => GyroConfig.ShowSwitches, v => { if (v != GyroConfig.ShowSwitches) ToggleSwitchesWindow(); }, () => Strings.TipWinSwitches, controlsPanel, windowChecks);
            MakeCheck(font, Strings.WinDirections, ref y, inner, () => GyroConfig.ShowDirections, v => { if (v != GyroConfig.ShowDirections) ToggleDirectionsWindow(); }, () => Strings.TipWinDirections, controlsPanel, windowChecks);
            MakeCheck(font, Strings.WinTubes, ref y, inner, () => GyroConfig.ShowTubes, v => { GyroConfig.ShowTubes = v; GyroConfig.Save("ShowTubes", v); HideTip(); }, () => Strings.TipWinTubes, controlsPanel, windowChecks);
            MakeCheck(font, Strings.WinGyroSet, ref y, inner, () => GyroConfig.ShowGyroSet, v => { if (v != GyroConfig.ShowGyroSet) SetGyroSetWindow(v); }, () => Strings.TipWinGyroSet, controlsPanel, windowChecks, () => BowGroup() != null);
            MakeCheck(font, Strings.WinSternSet, ref y, inner, () => GyroConfig.ShowSternGyroSet, v => { if (v != GyroConfig.ShowSternGyroSet) SetSternSetWindow(v); }, () => Strings.TipWinSternSet, controlsPanel, windowChecks, () => SternGroup() != null);
            MakeCheck(font, Strings.WinTorpedo, ref y, inner, () => GyroConfig.ShowTorpedo, v => { GyroConfig.ShowTorpedo = v; GyroConfig.Save("ShowTorpedo", v); HideTip(); }, () => Strings.TipWinTorpedo, controlsPanel, windowChecks);
            MakeCheck(font, Strings.WinLever, ref y, inner, () => GyroConfig.ShowLever, v => { if (v != GyroConfig.ShowLever) ToggleLeverWindow(); }, () => Strings.TipWinLever, controlsPanel, windowChecks);
            MakeTransparencySlider(font, ref y, inner);
            btnResetSizes = MakeButton(controlsPanel, font, Strings.ResetSizes, ref y, inner, ResetWindowSizes, () => Strings.TipResetSizes);
            btnResetPositions = MakeButton(controlsPanel, font, Strings.ResetPositions, ref y, inner, ResetWindowPositions, () => Strings.TipResetPositions);
            Divider(ref y, inner);

            // --- settings drop-down toggle ---
            btnSettings = MakeButton(controlsPanel, font, SettingsLabel(), ref y, inner, ToggleSettings, () => Strings.TipSettings);

            controlsPanel.sizeDelta = new Vector2(inner + CPad * 2f, -y + CPad - RowGap);
            controlsFullH = controlsPanel.sizeDelta.y;
            controlsPanel.localScale = Vector3.one * GyroConfig.Scale;

            // everything under the title bar, for rolling the panel up (the drop-down is handled on its own)
            controlsBody.Clear();
            foreach (Transform child in controlsPanel)
                if (!controlsTitleObjects.Contains(child.gameObject)) controlsBody.Add(child.gameObject);

            AddDrag(controlsPanel.gameObject, true);
            BuildSettings(font);
            ApplyPanelCollapsed();
        }

        // ------------------------------------------------------------------ roll the panel up / down

        RectTransform caretArrow;
        List<GameObject> controlsTitleObjects = new List<GameObject>();
        readonly List<GameObject> controlsBody = new List<GameObject>();
        float controlsFullH, controlsCollapsedH;

        void TogglePanelCollapsed()
        {
            GyroConfig.PanelCollapsed = !GyroConfig.PanelCollapsed;
            GyroConfig.Save("PanelCollapsed", GyroConfig.PanelCollapsed);
            HideTip();
            ApplyPanelCollapsed();
            if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
        }

        /// <summary>Rolled up: only the title bar shows (and no drop-down); the caret points right, else down.</summary>
        void ApplyPanelCollapsed()
        {
            if (controlsPanel == null) return;
            bool up = GyroConfig.PanelCollapsed;
            foreach (var go in controlsBody) if (go != null && go.activeSelf == up) go.SetActive(!up);
            if (settingsPanel != null) settingsPanel.gameObject.SetActive(!up && settingsOpen);
            controlsPanel.sizeDelta = new Vector2(controlsPanel.sizeDelta.x, up ? controlsCollapsedH : controlsFullH);
            if (caretArrow != null) caretArrow.localEulerAngles = new Vector3(0f, 0f, up ? -90f : 180f);
        }

        void Divider(ref float y, float inner)
        {
            y -= 2f;
            var div = NewRect("Divider", controlsPanel);
            PlaceV(div, CPad, y, inner, 1.5f);
            var di = div.gameObject.AddComponent<Image>();
            di.color = ModernDivider;
            di.raycastTarget = false;
            y -= 1.5f + RowGap + 2f;
        }

        void ToggleDialsWindow()
        {
            GyroConfig.ShowDials = !GyroConfig.ShowDials;
            GyroConfig.Save("ShowDials", GyroConfig.ShowDials);
            if (GyroConfig.ShowDials && dialsPanel == null)
            {
                BuildDials(ResolveFont());
                RaiseOverlays(); // panel and pop-ups stay on top
            }
            HideTip();
        }

        void ToggleSwitchesWindow()
        {
            GyroConfig.ShowSwitches = !GyroConfig.ShowSwitches;
            GyroConfig.Save("ShowSwitches", GyroConfig.ShowSwitches);
            if (GyroConfig.ShowSwitches) switchesRetryAt = 0f; // built (or retried) on the next frame
            HideTip();
        }

        void ToggleDirectionsWindow()
        {
            GyroConfig.ShowDirections = !GyroConfig.ShowDirections;
            GyroConfig.Save("ShowDirections", GyroConfig.ShowDirections);
            if (GyroConfig.ShowDirections) directionsRetryAt = 0f; // built (or retried) on the next frame
            HideTip();
        }

        void ToggleLeverWindow()
        {
            GyroConfig.ShowLever = !GyroConfig.ShowLever;
            GyroConfig.Save("ShowLever", GyroConfig.ShowLever);
            HideTip();
        }

        Btn btnHotkey;
        bool capturingKey;      // waiting for the key to use as the hotkey
        static KeyCode[] allKeys;

        string HotkeyLabel()
        {
            if (capturingKey) return Strings.HotkeyPress;
            return Strings.HotkeyPrefix + (GyroConfig.ToggleKey == KeyCode.None ? Strings.HotkeyNone : GyroConfig.ToggleKey.ToString());
        }

        /// <summary>While the hotkey field waits: the next keyboard key becomes the hotkey (Backspace / Delete = none, Esc = cancel).</summary>
        void CaptureHotkey()
        {
            if (!settingsOpen || settingsPanel == null || !settingsPanel.gameObject.activeInHierarchy) { capturingKey = false; return; }
            if (!Input.anyKeyDown) return;
            if (allKeys == null) allKeys = (KeyCode[])Enum.GetValues(typeof(KeyCode));
            foreach (var k in allKeys)
            {
                if (k == KeyCode.None || k >= KeyCode.Mouse0) continue; // keyboard only (no mouse or joystick buttons)
                if (!Input.GetKeyDown(k)) continue;
                if (k == KeyCode.Escape) { }                                    // cancel: keep the old one
                else if (k == KeyCode.Backspace || k == KeyCode.Delete) GyroConfig.SaveToggleKey(KeyCode.None);
                else GyroConfig.SaveToggleKey(k);
                capturingKey = false;
                if (btnHotkey != null) btnHotkey.Label.text = HotkeyLabel();
                return;
            }
        }

        string SettingsLabel() { return (settingsOpen ? "- " : "+ ") + Strings.SettingsHeader; }

        void ToggleSettings()
        {
            settingsOpen = !settingsOpen;
            if (settingsPanel != null) settingsPanel.gameObject.SetActive(settingsOpen && !GyroConfig.PanelCollapsed);
            if (settingsOpen) RaiseOverlays(); // the drop-down over any of our windows below the panel
            if (btnSettings != null) btnSettings.Label.text = SettingsLabel();
        }

        /// <summary>Drop-down with check boxes, hanging under the control panel.</summary>
        void BuildSettings(TMP_FontAsset font)
        {
            settingsPanel = NewRect("GyroSettings", controlsPanel);
            Frame(settingsPanel, true, MenuCornerRadius);
            settingsPanel.gameObject.AddComponent<WheelGuard>(); // the wheel scrolls the list, not the scope

            // the rows sit in a content rect inside a clipping viewport; the drop-down is cut to
            // fit the screen below the control panel and scrolls (SettingsScroller)
            var view = NewRect("View", settingsPanel);
            view.anchorMin = Vector2.zero; view.anchorMax = Vector2.one;
            view.offsetMin = view.offsetMax = Vector2.zero;
            view.gameObject.AddComponent<RectMask2D>();
            settingsContent = NewRect("Content", view);
            settingsContent.anchorMin = new Vector2(0f, 1f); settingsContent.anchorMax = new Vector2(1f, 1f);
            settingsContent.pivot = new Vector2(0.5f, 1f);
            settingsContent.anchoredPosition = Vector2.zero;
            checkRowH = SetRowH; checkRowGap = SetRowGap;

            string[] labels = { Strings.OptShowReceiver, Strings.OptActiveReceiverOnly, Strings.OptShowParallax, Strings.OptAutoReceiver, Strings.OptAutoParallax, Strings.OptAutoSelectTube, Strings.OptEnhancedTubes, Strings.OptTorpedoTimers, Strings.OptMapSolution, Strings.OptAutoSpread, Strings.OptKeepScopeBearing, Strings.OptTrueOnBinoculars, Strings.OptHideStockElevator, Strings.OptTintPanels, Strings.OptRealisticTdc, Strings.OptRealisticSync, Strings.OptRealisticFire, Strings.OptTdcOperator, Strings.OptVoiceCallouts, Strings.OptCtrlDrag, Strings.HotkeyPress, Strings.HotkeyPrefix + "RightControl" };
            float inner = 0f;
            foreach (var s in labels) inner = Mathf.Max(inner, Mathf.Ceil(TextWidth(font, s, CtlFont)) + 26f);

            float y = -CPad;
            MakeCheck(font, Strings.OptShowReceiver, ref y, inner,
                () => GyroConfig.ShowReceiverAngle,
                v => { GyroConfig.ShowReceiverAngle = v; GyroConfig.Save("ShowReceiverAngle", v); },
                () => Strings.TipOptShowReceiver);
            MakeCheck(font, Strings.OptActiveReceiverOnly, ref y, inner,
                () => GyroConfig.ActiveReceiverOnly,
                v => { GyroConfig.ActiveReceiverOnly = v; GyroConfig.Save("ActiveReceiverOnly", v); },
                () => Strings.TipOptActiveReceiverOnly);
            MakeCheck(font, Strings.OptShowParallax, ref y, inner,
                () => GyroConfig.ShowParallax,
                v =>
                {
                    GyroConfig.ShowParallax = v;
                    GyroConfig.Save("ShowParallax", v);
                    Build(); // changes the row layout (sign column in every row)
                },
                () => Strings.TipOptShowParallax);
            MakeCheck(font, Strings.OptAutoReceiver, ref y, inner,
                () => GyroConfig.AutoReceiver,
                v => { GyroConfig.AutoReceiver = v; GyroConfig.Save("AutoReceiver", v); },
                () => Strings.TipOptAutoReceiver);
            MakeCheck(font, Strings.OptAutoParallax, ref y, inner,
                () => GyroConfig.AutoParallax,
                v => { GyroConfig.AutoParallax = v; GyroConfig.Save("AutoParallax", v); },
                () => Strings.TipOptAutoParallax);
            MakeCheck(font, Strings.OptAutoSelectTube, ref y, inner,
                () => GyroConfig.AutoSelectFloodedTube,
                v => { GyroConfig.AutoSelectFloodedTube = v; GyroConfig.Save("AutoSelectFloodedTube", v); },
                () => Strings.TipOptAutoSelectTube);
            MakeCheck(font, Strings.OptEnhancedTubes, ref y, inner,
                () => GyroConfig.EnhancedTubeHandling,
                v => { GyroConfig.EnhancedTubeHandling = v; GyroConfig.Save("EnhancedTubeHandling", v); },
                () => Strings.TipOptEnhancedTubes);
            MakeCheck(font, Strings.OptTorpedoTimers, ref y, inner,
                () => GyroConfig.TorpedoTimers,
                v => { GyroConfig.TorpedoTimers = v; GyroConfig.Save("TorpedoTimers", v); },
                () => Strings.TipOptTorpedoTimers);
            MakeCheck(font, Strings.OptMapSolution, ref y, inner,
                () => GyroConfig.MapSolution,
                v => { GyroConfig.MapSolution = v; GyroConfig.Save("MapSolution", v); },
                () => Strings.TipOptMapSolution);
            MakeCheck(font, Strings.OptAutoSpread, ref y, inner,
                () => GyroConfig.AutoSpread,
                v => { GyroConfig.AutoSpread = v; GyroConfig.Save("AutoSpread", v); HideTip(); },
                () => Strings.TipOptAutoSpread);
            MakeCheck(font, Strings.OptKeepScopeBearing, ref y, inner,
                () => GyroConfig.KeepScopeBearing,
                v => { GyroConfig.KeepScopeBearing = v; GyroConfig.Save("KeepScopeBearing", v); },
                () => Strings.TipOptKeepScopeBearing);
            MakeCheck(font, Strings.OptTrueOnBinoculars, ref y, inner,
                () => GyroConfig.TrueBearingOnBinoculars,
                v => { GyroConfig.TrueBearingOnBinoculars = v; GyroConfig.Save("TrueBearingOnBinoculars", v); },
                () => Strings.TipOptTrueOnBinoculars);
            MakeCheck(font, Strings.OptHideStockElevator, ref y, inner,
                () => GyroConfig.HideStockElevator,
                v => { GyroConfig.HideStockElevator = v; GyroConfig.Save("HideStockElevator", v); },
                () => Strings.TipOptHideStockElevator);
            MakeCheck(font, Strings.OptTintPanels, ref y, inner,
                () => GyroConfig.TintPanels,
                v => { GyroConfig.TintPanels = v; GyroConfig.Save("TintPanels", v); }, // the windows recolour on the next frame
                () => Strings.TipOptTintPanels);
            MakeCheck(font, Strings.OptRealisticTdc, ref y, inner,
                () => GyroConfig.RealisticTdc,
                v => { GyroConfig.RealisticTdc = v; GyroConfig.Save("RealisticTdc", v); },
                () => Strings.TipOptRealisticTdc);
            MakeCheck(font, Strings.OptRealisticSync, ref y, inner,
                () => GyroConfig.RealisticReceiverSync,
                v => { GyroConfig.RealisticReceiverSync = v; GyroConfig.Save("RealisticReceiverSync", v); },
                () => Strings.TipOptRealisticSync);
            MakeCheck(font, Strings.OptRealisticFire, ref y, inner,
                () => GyroConfig.SingleTorpedoLaunchFix,
                v => { GyroConfig.SingleTorpedoLaunchFix = v; GyroConfig.Save("SingleTorpedoLaunchFix", v); },
                () => Strings.TipOptRealisticFire);
            MakeCheck(font, Strings.OptTdcOperator, ref y, inner,
                () => GyroConfig.TdcOperatorRequired,
                v => { GyroConfig.TdcOperatorRequired = v; GyroConfig.Save("TdcOperatorRequired", v); TdcOperator.Apply(); },
                () => Strings.TipOptTdcOperator);
            MakeCheck(font, Strings.OptVoiceCallouts, ref y, inner,
                () => GyroConfig.VoiceCallouts,
                v => { GyroConfig.VoiceCallouts = v; GyroConfig.Save("VoiceCallouts", v); },
                () => Strings.TipOptVoiceCallouts);
            MakeCheck(font, Strings.OptCtrlDrag, ref y, inner,
                () => GyroConfig.CtrlDragToMove,
                v => { GyroConfig.CtrlDragToMove = v; GyroConfig.Save("CtrlDragToMove", v); },
                () => Strings.TipOptCtrlDrag);
            // the show / hide hotkey: click, then press a key (Backspace / Delete = none, Esc = cancel)
            capturingKey = false;
            btnHotkey = MakeButton(settingsContent, font, HotkeyLabel(), ref y, inner, () =>
            {
                capturingKey = !capturingKey;
                HideTip();
                if (btnHotkey != null) btnHotkey.Label.text = HotkeyLabel();
            }, () => Strings.TipHotkey);

            checkRowH = RowH; checkRowGap = RowGap;
            float fullH = -y + CPad - RowGap;
            settingsContent.sizeDelta = new Vector2(0f, fullH);
            settingsPanel.sizeDelta = new Vector2(inner + CPad * 2f, fullH);

            var bar = NewRect("ScrollBar", settingsPanel); // a thin thumb in the right padding
            bar.anchorMin = bar.anchorMax = bar.pivot = new Vector2(1f, 1f);
            var barImg = bar.gameObject.AddComponent<Image>();
            barImg.color = new Color(DialScale.r, DialScale.g, DialScale.b, 0.55f);
            barImg.raycastTarget = true;
            var scroller = settingsPanel.gameObject.AddComponent<SettingsScroller>();
            scroller.Content = settingsContent;
            scroller.Thumb = bar;
            scroller.FullH = fullH;
            scroller.MinH = (SetRowH + SetRowGap) * 5f + CPad * 2f;
            scroller.Step = (SetRowH + SetRowGap) * 2f;
            bar.gameObject.AddComponent<SettingsThumbDrag>().Scroller = scroller;
            settingsPanel.gameObject.SetActive(settingsOpen);
        }

        void MakeCheck(TMP_FontAsset font, string text, ref float y, float width, Func<bool> get, Action<bool> set, Func<string> tip,
                       RectTransform parent = null, List<Check> list = null, Func<bool> enabled = null)
        {
            var row = NewRect("Opt_" + text, parent != null ? parent : settingsContent != null ? settingsContent : settingsPanel);
            PlaceV(row, CPad, y, width, checkRowH);
            y -= checkRowH + checkRowGap;

            var bg = row.gameObject.AddComponent<Image>();
            bg.color = Color.clear;
            Round(bg, ButtonCornerRadius);
            bg.raycastTarget = true;

            // check box
            var box = NewRect("Box", row);
            box.anchorMin = box.anchorMax = new Vector2(0f, 0.5f);
            box.pivot = new Vector2(0f, 0.5f);
            box.sizeDelta = new Vector2(13f, 13f);
            box.anchoredPosition = new Vector2(3f, 0f);
            var boxImg = box.gameObject.AddComponent<Image>();
            boxImg.color = ModernInset;
            Round(boxImg, CheckCornerRadius);
            boxImg.raycastTarget = false;

            var fill = NewRect("Fill", box);
            fill.anchorMin = fill.anchorMax = fill.pivot = new Vector2(0.5f, 0.5f);
            fill.sizeDelta = new Vector2(7f, 7f);
            var fillImg = fill.gameObject.AddComponent<Image>();
            fillImg.color = ModernAccent;
            Round(fillImg, 2f);
            fillImg.raycastTarget = false;

            var label = NewText("Text", row, font, text, CtlFont, DigitLight);
            label.alignment = TextAlignmentOptions.Left;
            var lr = label.rectTransform;
            lr.anchorMin = Vector2.zero; lr.anchorMax = Vector2.one;
            lr.offsetMin = new Vector2(22f, 0f); lr.offsetMax = Vector2.zero;

            var check = new Check { Fill = fillImg, Bg = bg, Get = get, Enabled = enabled, Label = label };
            var button = row.gameObject.AddComponent<Button>();
            button.transition = Selectable.Transition.None;
            var nav = new Navigation(); nav.mode = Navigation.Mode.None;
            button.navigation = nav;
            button.targetGraphic = bg;
            button.onClick.AddListener(() =>
            {
                if (enabled != null && !enabled()) return; // greyed out
                try { set(!get()); }
                catch (Exception e) { Debug.LogException(e); }
                if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
            });
            var relay = AddTooltip(row.gameObject, tip);
            relay.OnHover = h => check.Hover = h;
            (list ?? checks).Add(check);
        }

        float Header(TMP_FontAsset font, string text, float y, float inner, bool withLamp, Func<string> tip)
        {
            var row = NewRect("Header_" + text, controlsPanel);
            PlaceV(row, CPad, y, inner, RowH - 4f);
            var hit = row.gameObject.AddComponent<Image>();
            hit.color = Color.clear;
            AddTooltip(row.gameObject, tip);

            float textX = 0f;
            if (withLamp)
            {
                followLamp = MakeLamp(row, new Vector2(0f, 0.5f), new Vector2(6f, 0f), 10f, LampBlue);
                textX = 16f;
            }
            var t = NewText("Text", row, font, text, HeaderFont, LabelColor);
            t.fontStyle = FontStyles.Bold;
            t.characterSpacing = 2f;
            t.alignment = withLamp ? TextAlignmentOptions.Left : TextAlignmentOptions.Center;
            var tr = t.rectTransform;
            tr.anchorMin = Vector2.zero; tr.anchorMax = Vector2.one;
            tr.offsetMin = new Vector2(textX, 0f); tr.offsetMax = Vector2.zero;
            return y - (RowH - 4f) - RowGap;
        }

        static float TextWidth(TMP_FontAsset font, string s, float size)
        {
            var go = new GameObject("tmp", typeof(RectTransform));
            var t = go.AddComponent<TextMeshProUGUI>();
            if (font != null) t.font = font;
            t.fontSize = size;
            t.fontStyle = FontStyles.Bold;
            float w = t.GetPreferredValues(s).x;
            Destroy(go);
            return w;
        }

        void BuildTooltip(TMP_FontAsset font)
        {
            tipPanel = NewRect("GyroTooltip", transform);
            tipPanel.anchorMin = tipPanel.anchorMax = new Vector2(0.5f, 0.5f);
            tipPanel.pivot = new Vector2(0f, 1f);
            var bg = tipPanel.gameObject.AddComponent<Image>();
            bg.color = ModernPopup;
            Round(bg, PopupCornerRadius);
            bg.raycastTarget = false;
            var cg = tipPanel.gameObject.AddComponent<CanvasGroup>();
            cg.blocksRaycasts = false;
            cg.interactable = false;

            tipText = NewText("Text", tipPanel, font, "", 13f, DigitLight);
            tipText.enableWordWrapping = true;
            tipText.richText = true;
            tipText.alignment = TextAlignmentOptions.TopLeft;
            var r = tipText.rectTransform;
            r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one;
            r.offsetMin = new Vector2(8f, 6f); r.offsetMax = new Vector2(-8f, -6f);
            tipPanel.gameObject.SetActive(false);
        }

        /// <summary>The menu's and the counters' background: the Ships in Sight! panel, rounded, no edge line.</summary>
        static void Frame(RectTransform r, bool raycast, float radius)
        {
            var frame = r.gameObject.AddComponent<Image>();
            frame.color = ModernPanel;
            Round(frame, radius);
            frame.raycastTarget = raycast;
        }

        // the boat's control boxes are painted off-white: the dial and lever windows match
        static readonly Color BoxColor = new Color(0.85f, 0.84f, 0.80f, 0.97f);
        static readonly Color BoxEdge = new Color(0.52f, 0.51f, 0.48f, 1f);
        static readonly Color BoxInk = new Color(0.12f, 0.12f, 0.12f, 1f);   // lettering straight on the box

        /// <summary>Off-white window background with a darker edge, like the boat's switch boxes.</summary>
        static void BoxFrame(RectTransform r)
        {
            var frame = r.gameObject.AddComponent<Image>();
            frame.sprite = RoundedBoxSprite();
            frame.type = Image.Type.Sliced;   // corners keep their size whatever the window size
            var c = BoxColor * InteriorTint();
            c.a = BoxAlpha; // the PANEL section's transparency
            frame.color = c;
            frame.raycastTarget = true;
            var edge = r.gameObject.AddComponent<Outline>();
            edge.effectColor = BoxEdge;
            edge.effectDistance = new Vector2(1.5f, -1.5f);
            boxFrames.Add(frame);
        }

        const float BoxCornerRadius = 12f;
        static Sprite roundedBoxSprite;

        /// <summary>A white rounded rectangle, nine-sliced so only the middle stretches.</summary>
        static Sprite RoundedBoxSprite()
        {
            if (roundedBoxSprite != null) return roundedBoxSprite;
            const int n = 64;
            float rad = BoxCornerRadius, lo = rad, hi = n - rad;
            var shape = MakeShapeSprite(n, n, (x, y) =>
            {
                // distance into a corner square decides; elsewhere it's inside
                float cx = x < lo ? lo : x > hi ? hi : x;
                float cy = y < lo ? lo : y > hi ? hi : y;
                float dx = x - cx, dy = y - cy;
                return dx * dx + dy * dy <= rad * rad;
            });
            float b = rad + 2f; // border covers the curve
            roundedBoxSprite = Sprite.Create(shape.texture, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), 100f, 0,
                                             SpriteMeshType.FullRect, new Vector4(b, b, b, b));
            return roundedBoxSprite;
        }

        const float ValueBoxCornerRadius = 3f;
        static Sprite valueBoxSprite;

        /// <summary>
        /// A white rectangle with small rounded corners (3 px), nine-sliced: the black value boxes
        /// under the controls, their typing field and the time-to-impact housing.
        /// </summary>
        static Sprite ValueBoxSprite()
        {
            if (valueBoxSprite != null) return valueBoxSprite;
            const int n = 16;
            float rad = ValueBoxCornerRadius, lo = rad, hi = n - rad;
            var shape = MakeShapeSprite(n, n, (x, y) =>
            {
                float cx = x < lo ? lo : x > hi ? hi : x;
                float cy = y < lo ? lo : y > hi ? hi : y;
                float dx = x - cx, dy = y - cy;
                return dx * dx + dy * dy <= rad * rad;
            });
            float b = rad + 1f;
            valueBoxSprite = Sprite.Create(shape.texture, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), 100f, 0,
                                           SpriteMeshType.FullRect, new Vector4(b, b, b, b));
            return valueBoxSprite;
        }

        /// <summary>Gives an image the small rounded value-box shape.</summary>
        static void RoundValueBox(Image img)
        {
            img.sprite = ValueBoxSprite();
            img.type = Image.Type.Sliced;
        }

        void MakeDrum(CounterRow row, Transform parent, TMP_FontAsset font, float x, bool inverse)
        {
            var digits = new TextMeshProUGUI[11];
            var cell = NewRect("Drum", parent);
            PlaceH(cell, x, DigitW, DigitH);
            var bg = cell.gameObject.AddComponent<Image>();
            bg.color = inverse ? DrumWhite : DrumBlack;
            bg.raycastTarget = false;
            cell.gameObject.AddComponent<RectMask2D>();

            var strip = NewRect("Strip", cell);
            strip.anchorMin = new Vector2(0f, 1f);
            strip.anchorMax = new Vector2(1f, 1f);
            strip.pivot = new Vector2(0.5f, 1f);
            strip.sizeDelta = new Vector2(0f, DigitH * 11f);
            strip.anchoredPosition = Vector2.zero;

            for (int i = 0; i <= 10; i++)
            {
                var t = NewText("D" + i, strip, font, (i % 10).ToString(), DigitH * 0.8f, inverse ? DigitDark : DigitLight);
                t.alignment = TextAlignmentOptions.Center;
                var r = t.rectTransform;
                r.anchorMin = new Vector2(0f, 1f);
                r.anchorMax = new Vector2(1f, 1f);
                r.pivot = new Vector2(0.5f, 1f);
                r.sizeDelta = new Vector2(0f, DigitH);
                r.anchoredPosition = new Vector2(0f, -i * DigitH);
                digits[i] = t;
            }

            Shade(cell, true);
            Shade(cell, false);
            row.AddDrum(strip, digits);
        }

        static void Shade(RectTransform cell, bool top)
        {
            var s = NewRect(top ? "ShadeTop" : "ShadeBottom", cell);
            s.anchorMin = new Vector2(0f, top ? 1f : 0f);
            s.anchorMax = new Vector2(1f, top ? 1f : 0f);
            s.pivot = new Vector2(0.5f, top ? 1f : 0f);
            s.sizeDelta = new Vector2(0f, DigitH * 0.2f);
            s.anchoredPosition = Vector2.zero;
            var img = s.gameObject.AddComponent<Image>();
            img.color = new Color(0f, 0f, 0f, 0.45f);
            img.raycastTarget = false;
        }

        // ------------------------------------------------------------------ lamps

        sealed class Lamp
        {
            public Image Glow, Core;
            public Color OnColor;
            int state = -1;

            public void Set(bool lit, Color color)
            {
                int s = lit ? (color == LampGreen ? 1 : color == LampRed ? 2 : 3) : 0;
                if (s == state) return;
                state = s;
                if (lit)
                {
                    Core.color = color;
                    Glow.color = new Color(color.r, color.g, color.b, 0.55f);
                }
                else
                {
                    Color c = OnColor;
                    Core.color = new Color(c.r * 0.22f, c.g * 0.22f, c.b * 0.22f, 1f);
                    Glow.color = new Color(0f, 0f, 0f, 0f);
                }
            }
        }

        static Lamp MakeLamp(RectTransform parent, Vector2 anchor, Vector2 pos, float size, Color onColor)
        {
            var holder = NewRect("Lamp", parent);
            holder.anchorMin = holder.anchorMax = anchor;
            holder.pivot = new Vector2(0.5f, 0.5f);
            holder.sizeDelta = new Vector2(size, size);
            holder.anchoredPosition = pos;

            var glow = Disc("Glow", holder, GlowSprite(), size * 2.1f, Color.clear);
            Disc("Bezel", holder, CircleSprite(), size + 2.5f, new Color(0.03f, 0.03f, 0.03f, 1f));
            var core = Disc("Core", holder, CircleSprite(), size, onColor);
            var hl = Disc("Highlight", holder, CircleSprite(), size * 0.35f, new Color(1f, 1f, 1f, 0.35f));
            hl.rectTransform.anchoredPosition = new Vector2(-size * 0.18f, size * 0.18f);

            var lamp = new Lamp { Glow = glow, Core = core, OnColor = onColor };
            lamp.Set(false, onColor);
            return lamp;
        }

        static Image Disc(string name, RectTransform parent, Sprite sprite, float size, Color color)
        {
            var r = NewRect(name, parent);
            r.anchorMin = r.anchorMax = r.pivot = new Vector2(0.5f, 0.5f);
            r.sizeDelta = new Vector2(size, size);
            var img = r.gameObject.AddComponent<Image>();
            img.sprite = sprite;
            img.color = color;
            img.raycastTarget = false;
            return img;
        }

        static Sprite CircleSprite()
        {
            if (circleSprite == null) circleSprite = MakeRadialSprite(false);
            return circleSprite;
        }

        static Sprite GlowSprite()
        {
            if (glowSprite == null) glowSprite = MakeRadialSprite(true);
            return glowSprite;
        }

        static Sprite MakeRadialSprite(bool soft)
        {
            const int s = 64;
            var tex = new Texture2D(s, s, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.hideFlags = HideFlags.HideAndDontSave;
            float r = s * 0.5f;
            var px = new Color[s * s];
            for (int y = 0; y < s; y++)
                for (int x = 0; x < s; x++)
                {
                    float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(r, r));
                    float a = soft ? Mathf.Pow(Mathf.Clamp01(1f - d / r), 2f) : Mathf.Clamp01(r - d);
                    px[y * s + x] = new Color(1f, 1f, 1f, a);
                }
            tex.SetPixels(px);
            tex.Apply();
            var sp = Sprite.Create(tex, new Rect(0, 0, s, s), new Vector2(0.5f, 0.5f), 100f);
            sp.hideFlags = HideFlags.HideAndDontSave;
            return sp;
        }

        // ------------------------------------------------------------------ buttons

        sealed class Btn
        {
            public Button Button;
            public Image Bg;
            public TextMeshProUGUI Label;
            public bool Hover;

            public void Paint(bool selected, bool available)
            {
                Button.interactable = available;
                Bg.color = selected ? ModernPressed : (Hover && available ? ModernHover : ModernButton);
                Color txt = DigitLight;
                if (!available) txt.a = 0.35f;
                Label.color = txt;
            }
        }

        Btn MakeButton(RectTransform parent, TMP_FontAsset font, string text, ref float y, float width,
                       UnityEngine.Events.UnityAction onClick, Func<string> tip)
        {
            var r = NewRect("Btn_" + text, parent);
            PlaceV(r, CPad, y, width, checkRowH);
            y -= checkRowH + checkRowGap;
            return BuildButton(r, font, text, CtlFont, onClick, tip);
        }

        /// <summary>Turns an already placed rect into a button with a centred label.</summary>
        Btn BuildButton(RectTransform r, TMP_FontAsset font, string text, float fontSize,
                        UnityEngine.Events.UnityAction onClick, Func<string> tip)
        {
            var bg = r.gameObject.AddComponent<Image>();
            bg.color = ModernButton;
            Round(bg, ButtonCornerRadius);
            bg.raycastTarget = true;

            var label = NewText("Text", r, font, text, fontSize, DigitLight);
            label.fontStyle = FontStyles.Bold;
            label.alignment = TextAlignmentOptions.Center;
            var lr = label.rectTransform;
            lr.anchorMin = Vector2.zero; lr.anchorMax = Vector2.one;
            lr.offsetMin = lr.offsetMax = Vector2.zero;

            var button = r.gameObject.AddComponent<Button>();
            button.transition = Selectable.Transition.None;
            var nav = new Navigation(); nav.mode = Navigation.Mode.None;
            button.navigation = nav;
            button.targetGraphic = bg;

            var btn = new Btn { Button = button, Bg = bg, Label = label };
            button.onClick.AddListener(() =>
            {
                try { onClick(); }
                catch (Exception e) { Debug.LogException(e); }
                // drop keyboard focus so Space/Enter in the scope don't re-press it
                if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
            });
            var relay = AddTooltip(r.gameObject, tip);
            relay.OnHover = h => btn.Hover = h;
            return btn;
        }

        // ------------------------------------------------------------------ tooltips & dragging

        sealed class HoverRelay : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
        {
            public GyroCounterUI Owner;
            public Func<string> Tip;
            public Action<bool> OnHover;
            public bool Hovered;

            public void OnPointerEnter(PointerEventData e)
            {
                Hovered = true;
                if (OnHover != null) OnHover(true);
                if (Owner == null || Tip == null) return;
                // Unity also sends "enter" to every parent; only the innermost element
                // under the pointer (e.g. the receiver row, not the TDC row) shows its tip
                var innermost = e.pointerEnter != null ? e.pointerEnter.GetComponentInParent<HoverRelay>() : null;
                if (innermost != null && innermost != this) return;
                Owner.RequestTip(Tip, this);
            }

            public void OnPointerExit(PointerEventData e)
            {
                Hovered = false;
                if (OnHover != null) OnHover(false);
                if (Owner == null || Tip == null) return;
                Owner.ReleaseTip(Tip);
                // back onto a parent element that is still hovered (e.g. lamp -> counter)
                var parent = transform.parent != null ? transform.parent.GetComponentInParent<HoverRelay>() : null;
                if (parent != null && parent.Hovered && parent.Tip != null) Owner.RequestTip(parent.Tip, parent);
            }

            // hidden or destroyed under the pointer: no "exit" comes, so drop its pop-up here
            void OnDisable()
            {
                Hovered = false;
                if (OnHover != null) OnHover(false);
                if (Owner != null && Tip != null) Owner.ReleaseTip(Tip);
            }
        }

        sealed class DragRelay : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
        {
            public GyroCounterUI Owner;
            public bool Controls;
            public bool Dials;   // the TDC dial window
            public bool Switches; // the fire-control switch box window
            public bool Lever;    // the launch lever window
            public bool Directions; // the direction selector window
            public bool Torpedo;  // the torpedo settings window
            public bool Spread;   // the salvo spread window
            public bool TurnRate; // the own angular speed window
            public bool Tubes;    // the torpedo tube indicator
            public bool Bearing;  // the TDC target bearing window
            public bool TrueBearing; // the TRUE bearing counter
            public bool Counter;  // a gyro angle counter row (TDC, parallax, bow / stern): they move together
            public bool GyroSet;  // the bow gyro setting panel
            public bool SternGyroSet; // the stern gyro setting panel
            bool dragging;

            static bool CtrlHeld { get { return Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl); } }

            public void OnBeginDrag(PointerEventData e)
            {
                dragging = CtrlHeld || !GyroConfig.CtrlDragToMove; // setting off: a plain drag on the background moves it
                if (TrueBearing && GyroConfig.TrueLocked) dragging = false; // "Lock position" from its menu
                if (Counter && GyroConfig.GyrosLocked) dragging = false;   // the gyro counters' "Lock position"
                if (!dragging) { e.pointerDrag = null; return; }
                if (Owner != null) Owner.HideTip();
            }

            public void OnDrag(PointerEventData e)
            {
                if (!dragging || Owner == null) return;
                float k = Owner.canvas != null && Owner.canvas.scaleFactor > 0f ? Owner.canvas.scaleFactor : 1f;
                Move(e.delta / k);
            }

            public bool Dragging { get { return dragging; } }

            /// <summary>Moves the window by d (canvas units), as a drag does; SaveMove stores it.</summary>
            public void Move(Vector2 d)
            {
                if (Tubes) { GyroConfig.TubesOffsetX += d.x; GyroConfig.TubesOffsetY += d.y; }
                else if (Bearing) { GyroConfig.BearingOffsetX += d.x; GyroConfig.BearingOffsetY += d.y; }
                else if (TrueBearing) { if (Owner != null) Owner.MoveTrue(d); } // its own spot, not tied to the gyro counters
                else if (GyroSet) { GyroConfig.GyroSetOffsetX += d.x; GyroConfig.GyroSetOffsetY += d.y; }
                else if (SternGyroSet) { GyroConfig.SternSetOffsetX += d.x; GyroConfig.SternSetOffsetY += d.y; }
                else if (TurnRate) DragAnchorable(AnchoredWindow.TurnRate, d);
                else if (Spread) DragAnchorable(AnchoredWindow.Spread, d);
                else if (Torpedo) { GyroConfig.TorpedoOffsetX += d.x; GyroConfig.TorpedoOffsetY += d.y; }
                else if (Directions) { GyroConfig.DirectionsOffsetX += d.x; GyroConfig.DirectionsOffsetY += d.y; }
                else if (Lever) { GyroConfig.LeverOffsetX += d.x; GyroConfig.LeverOffsetY += d.y; }
                else if (Switches) DragAnchorable(AnchoredWindow.Switches, d);
                else if (Dials) { GyroConfig.DialsOffsetX += d.x; GyroConfig.DialsOffsetY += d.y; }
                else if (Controls) { GyroConfig.ControlsOffsetX += d.x; GyroConfig.ControlsOffsetY += d.y; }
                else { GyroConfig.OffsetX += d.x; GyroConfig.OffsetY += d.y; }
            }

            public void OnEndDrag(PointerEventData e)
            {
                if (!dragging) return;
                dragging = false;
                SaveMove();
            }

            public void SaveMove()
            {
                if (Tubes) { GyroConfig.Save("TubesOffsetX", GyroConfig.TubesOffsetX); GyroConfig.Save("TubesOffsetY", GyroConfig.TubesOffsetY); }
                else if (Bearing) { GyroConfig.Save("BearingOffsetX", GyroConfig.BearingOffsetX); GyroConfig.Save("BearingOffsetY", GyroConfig.BearingOffsetY); }
                else if (TrueBearing) { if (Owner != null) Owner.SaveTruePos(InBinoculars()); }
                else if (GyroSet) { GyroConfig.Save("GyroSetOffsetX", GyroConfig.GyroSetOffsetX); GyroConfig.Save("GyroSetOffsetY", GyroConfig.GyroSetOffsetY); }
                else if (SternGyroSet) { GyroConfig.Save("SternSetOffsetX", GyroConfig.SternSetOffsetX); GyroConfig.Save("SternSetOffsetY", GyroConfig.SternSetOffsetY); }
                else if (TurnRate) SaveAnchoring(AnchoredWindow.TurnRate);
                else if (Spread) SaveAnchoring(AnchoredWindow.Spread);
                else if (Torpedo)
                {
                    GyroConfig.Save("TorpedoOffsetX", GyroConfig.TorpedoOffsetX);
                    GyroConfig.Save("TorpedoOffsetY", GyroConfig.TorpedoOffsetY);
                }
                else if (Directions)
                {
                    GyroConfig.Save("DirectionsOffsetX", GyroConfig.DirectionsOffsetX);
                    GyroConfig.Save("DirectionsOffsetY", GyroConfig.DirectionsOffsetY);
                }
                else if (Lever)
                {
                    GyroConfig.Save("LeverOffsetX", GyroConfig.LeverOffsetX);
                    GyroConfig.Save("LeverOffsetY", GyroConfig.LeverOffsetY);
                }
                else if (Switches) SaveAnchoring(AnchoredWindow.Switches);
                else if (Dials)
                {
                    GyroConfig.Save("DialsOffsetX", GyroConfig.DialsOffsetX);
                    GyroConfig.Save("DialsOffsetY", GyroConfig.DialsOffsetY);
                }
                else if (Controls)
                {
                    GyroConfig.Save("ControlsOffsetX", GyroConfig.ControlsOffsetX);
                    GyroConfig.Save("ControlsOffsetY", GyroConfig.ControlsOffsetY);
                }
                else
                {
                    GyroConfig.Save("OffsetX", GyroConfig.OffsetX);
                    GyroConfig.Save("OffsetY", GyroConfig.OffsetY);
                }
            }
        }

        HoverRelay AddTooltip(GameObject go, Func<string> tip)
        {
            var h = go.AddComponent<HoverRelay>();
            h.Owner = this;
            h.Tip = tip;
            return h;
        }

        DragRelay AddDrag(GameObject go, bool controls)
        {
            var d = go.AddComponent<DragRelay>();
            d.Owner = this;
            d.Controls = controls;
            return d;
        }

        void RequestTip(Func<string> tip, HoverRelay source)
        {
            if (!GyroConfig.Tooltips) return;
            pendingTip = tip;
            tipSource = source;
            pendingTipTime = Time.unscaledTime + TipDelay;
            if (tipShown) ShowTipNow(); // moving between elements: switch immediately
        }

        void ReleaseTip(Func<string> tip)
        {
            if (pendingTip == tip) HideTip();
        }

        void HideTip()
        {
            pendingTip = null;
            tipSource = null;
            tipShown = false;
            if (tipPanel != null) tipPanel.gameObject.SetActive(false);
        }

        void ShowTipNow()
        {
            if (tipPanel == null || pendingTip == null) return;
            string text = pendingTip();
            tipText.text = text;
            float w = Mathf.Min(tipText.GetPreferredValues(text).x + 1f, TipMaxWidth - 16f);
            float h = tipText.GetPreferredValues(text, w, 0f).y;
            tipPanel.sizeDelta = new Vector2(w + 16f, h + 12f);
            tipPanel.gameObject.SetActive(true);
            tipPanel.SetAsLastSibling();
            tipShown = true;
            PositionTip();
        }

        void PositionTip()
        {
            Vector2 local;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(canvasRect, Input.mousePosition, null, out local)) return;
            Rect cr = canvasRect.rect;
            Vector2 size = tipPanel.sizeDelta;
            float x = local.x + 16f;
            float y = local.y - 18f;
            if (x + size.x > cr.xMax - 4f) x = local.x - 12f - size.x;   // flip to the left near the right edge
            if (y - size.y < cr.yMin + 4f) y = local.y + 12f + size.y;   // flip above near the bottom
            tipPanel.anchoredPosition = new Vector2(x, y);
        }

        // ------------------------------------------------------------------ helpers

        static RectTransform NewRect(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = 5; // UI
            var r = (RectTransform)go.transform;
            r.SetParent(parent, false);
            return r;
        }

        static TextMeshProUGUI NewText(string name, Transform parent, TMP_FontAsset font, string text, float size, Color color)
        {
            var r = NewRect(name, parent);
            var t = r.gameObject.AddComponent<TextMeshProUGUI>();
            if (font != null) t.font = font;
            t.text = text;
            t.fontSize = size;
            t.color = color;
            t.enableWordWrapping = false;
            t.overflowMode = TextOverflowModes.Overflow;
            t.raycastTarget = false;
            return t;
        }

        /// <summary>Horizontal layout: left-anchored, vertically centred.</summary>
        static void PlaceH(RectTransform r, float x, float w, float h)
        {
            r.anchorMin = r.anchorMax = new Vector2(0f, 0.5f);
            r.pivot = new Vector2(0f, 0.5f);
            r.sizeDelta = new Vector2(w, h);
            r.anchoredPosition = new Vector2(x, 0f);
        }

        /// <summary>Vertical layout: top-left anchored, y counts down from the top (negative).</summary>
        static void PlaceV(RectTransform r, float x, float y, float w, float h)
        {
            r.anchorMin = r.anchorMax = new Vector2(0f, 1f);
            r.pivot = new Vector2(0f, 1f);
            r.sizeDelta = new Vector2(w, h);
            r.anchoredPosition = new Vector2(x, y);
        }

        static void ResolveFields()
        {
            if (fieldsResolved) return;
            fieldsResolved = true;
            tdcField = TryRef<PeriscopeUI, TorpedoCalculator>("torpedoCalculator");
            fontSourceField = TryRef<PeriscopeUI, TextMeshProUGUI>("shipNameLabel");
            followToggleField = TryRef<PeriscopeUI, Toggle>("bearingFollowUpToggle");
            bowReceiverField = TryRef<TorpedoFireControlBoxes, TorpedoLauncherGroup>("bowReceiver");
            sternReceiverField = TryRef<TorpedoFireControlBoxes, TorpedoLauncherGroup>("sternReceiver");
            uzoField = TryRef<TorpedoFireControlBoxes, Periscope>("uzo");
            obsScopeField = TryRef<TorpedoFireControlBoxes, Periscope>("observationPeriscope");
            attackScopeField = TryRef<TorpedoFireControlBoxes, Periscope>("attackPeriscope");
            elevatorUpField = AccessTools.Field(typeof(PeriscopeUI), "elevatorUp");
            elevatorDownField = AccessTools.Field(typeof(PeriscopeUI), "elevatorDown");
            followUpMethod = AccessTools.Method(typeof(PeriscopeUI), "OnBearingFollowUpChanged", new[] { typeof(bool) });
            if (followUpMethod == null) Debug.LogWarning(ScopeTdcControlsMod.Tag + " PeriscopeUI.OnBearingFollowUpChanged not found; follow-up buttons will set the TDC directly.");
        }

        static AccessTools.FieldRef<TObj, TField> TryRef<TObj, TField>(string name) where TObj : class
        {
            try { return AccessTools.FieldRefAccess<TObj, TField>(name); }
            catch (Exception e)
            {
                Debug.LogWarning(ScopeTdcControlsMod.Tag + " field " + typeof(TObj).Name + "." + name + " not found: " + e.Message);
                return null;
            }
        }

        static TMP_FontAsset ResolveFont()
        {
            ResolveFields();
            try
            {
                if (periscopeUI != null && fontSourceField != null)
                {
                    var src = fontSourceField(periscopeUI);
                    if (src != null && src.font != null) return src.font;
                }
            }
            catch { }
            return TMP_Settings.defaultFontAsset;
        }

        // ------------------------------------------------------------------ game state

        static T Get<T>() where T : class
        {
            try
            {
                var fw = InjectionFramework.Instance;
                return fw != null ? fw.GetInstance<T>() : null;
            }
            catch { return null; }
        }

        static bool GameUiHidden()
        {
            var ui = Get<GameUI>();
            return ui != null && ui.CurrentMode == GameUI.Mode.Disabled;
        }

        static TorpedoCalculator Tdc()
        {
            ResolveFields();
            TorpedoCalculator tdc = null;
            try
            {
                if (periscopeUI != null && tdcField != null) tdc = tdcField(periscopeUI);
                if (tdc == null)
                {
                    var ship = Get<PlayerShip>();
                    if (ship != null) tdc = ship.GetEquipment<TorpedoCalculator>();
                }
            }
            catch { }
            return tdc;
        }

        static TorpedoFireControlBoxes Boxes()
        {
            try
            {
                var ship = Get<PlayerShip>();
                return ship != null ? ship.GetEquipment<TorpedoFireControlBoxes>() : null;
            }
            catch { return null; }
        }

        static void SetFollowUp(bool on)
        {
            var tdc = Tdc();
            if (tdc == null) return;
            if (periscopeUI != null && followUpMethod != null)
            {
                // vanilla handler: sets the TDC, picks the bearing transmitter
                // for this scope/UZO and has the crew call it out
                followUpMethod.Invoke(periscopeUI, new object[] { on });
                if (followToggleField != null)
                {
                    var t = followToggleField(periscopeUI);
                    if (t != null) t.SetIsOnWithoutNotify(on);
                }
            }
            else
            {
                tdc.BearingFollowUpEnabled = on;
                FollowUpOverride.UserSet(on);
            }
        }

        static bool HasScope(TorpedoFireControlBoxes boxes, AccessTools.FieldRef<TorpedoFireControlBoxes, Periscope> field)
        {
            if (boxes == null) return false;
            if (field == null) return true; // can't tell: allow
            return field(boxes) != null;
        }

        static void SetTransmitter(BearingTransmitter value)
        {
            TransmitterOverride.SetManual(Boxes(), value);
        }

        static void SetParallax(float direction)
        {
            if (GyroConfig.AutoParallax) return; // buttons are indicators only while auto is on
            Parallax.Set(Tdc(), direction);
        }

        static void SetReceiver(GyroAngleReceiverSetting setting)
        {
            var boxes = Boxes();
            if (boxes == null) return;
            ReceiverOverride.SetManual(boxes, setting); // keeps the periscope torpedo panel from overriding it
            boxes.GyroAngleReceiver = setting;
        }

        // ------------------------------------------------------------------ runtime

        bool visibleWanted;   // attached and not hidden by the user
        bool suppressed;      // the game is loading or quitting: draw nothing
        static bool quitting;
        static bool quitHooked;
        static UBOAT.Game.UI.Loading.LoadingUIController loadingUi;
        static float loadingUiLookupAt;

        void SetVisible(bool v)
        {
            visibleWanted = v;
            if (canvas != null) canvas.enabled = v && !suppressed;
            SyncElevatorLayer();
        }

        /// <summary>The player confirmed quitting the game: hide at once (the game fades out before it really quits).</summary>
        public static void OnGameQuitting()
        {
            if (!quitting) Debug.Log(ScopeTdcControlsMod.Tag + " leaving the game: overlay hidden");
            quitting = true;
            if (instance != null)
            {
                instance.HideTip();
                if (instance.canvas != null) instance.canvas.enabled = false;
                instance.SyncElevatorLayer();
            }
        }

        static GameUI gameUi;
        static float menuLookupAt;
        static GameUI.Mode loggedMode = (GameUI.Mode)(-1);
        static string loggedMenu;
        static readonly List<GameObject> menuObjects = new List<GameObject>();

        // the game's full-screen windows (each switches the UI to a full-screen mode when it opens)
        static readonly string[] MenuTypes =
        {
            "UBOAT.Game.UI.EscapeMenu",
            // the save / load screens: hooked themselves, not only learnt from the escape menu as
            // it opens (its fields can still be empty then, and they open in other ways too)
            "UBOAT.Game.UI.LoadGameStateUI",
            "UBOAT.Game.UI.SaveGameStateUI",
            "UBOAT.Game.Scene.UI.MainMenu.SettingsMenu",
            "UBOAT.Game.UI.CrewListUI",
            "UBOAT.Game.UI.CrewSpecializationsUI",
            "UBOAT.Game.UI.JournalUI",
            "UBOAT.Game.UI.Overviews.OverviewUI",
            "UBOAT.Game.UI.TaskManagementUI",
            "UBOAT.Game.UI.TimeManagementUI",
            "UBOAT.Game.UI.AssignmentManagementUI",
            "UBOAT.Game.UI.BoatManagementUI",
            "UBOAT.Game.UI.RecruitmentListUI",
            "UBOAT.Game.UI.ReputationPurchasesListUI",
            "UBOAT.Game.UI.EquipmentUpgradeListUI",
            "UBOAT.Game.UI.CampaignSummaryUI",
            "UBOAT.Game.UI.PortActivitiesUI"
        };
        // screens the escape menu opens next to itself (it may be switched off while they show)
        static readonly string[] EscapeMenuScreens = { "settingsUI", "loadGameStateUI", "saveGameStateUI", "quitConfirmationUI" };

        /// <summary>
        /// Learn the game's menu windows as they open: a postfix on each window type's
        /// OnEnable adds its object to the list GameMenuOpen checks. No searching the scene
        /// (Resources.FindObjectsOfTypeAll is slow enough to make the game stutter).
        /// </summary>
        public static void HookMenus(Harmony harmony)
        {
            var postfix = new HarmonyMethod(AccessTools.Method(typeof(GyroCounterUI), nameof(MenuEnabled)));
            int hooked = 0;
            foreach (var name in MenuTypes)
            {
                try
                {
                    var type = AccessTools.TypeByName(name);
                    var onEnable = type != null ? AccessTools.DeclaredMethod(type, "OnEnable") : null;
                    if (onEnable == null) continue;
                    harmony.Patch(onEnable, postfix: postfix);
                    hooked++;
                }
                catch (Exception e)
                {
                    if (GyroConfig.DebugLog) Debug.LogWarning(ScopeTdcControlsMod.Tag + " menu hook " + name + ": " + e.Message);
                }
            }
            if (GyroConfig.DebugLog) Debug.Log(ScopeTdcControlsMod.Tag + " menu windows hooked: " + hooked);
        }

        static void MenuEnabled(object __instance)
        {
            try
            {
                var c = __instance as Component;
                if (c == null) return;
                AddMenuObject(c.gameObject);
                if (c.GetType().FullName != "UBOAT.Game.UI.EscapeMenu") return;
                foreach (var field in EscapeMenuScreens)
                {
                    var v = AccessTools.Field(c.GetType(), field)?.GetValue(c);
                    AddMenuObject(v as GameObject ?? (v as Component)?.gameObject);
                }
            }
            catch { }
        }

        static void AddMenuObject(GameObject go)
        {
            if (go == null) return;
            menuObjects.RemoveAll(o => o == null); // destroyed with an old scene
            if (menuObjects.Contains(go)) return;
            menuObjects.Add(go);
            if (GyroConfig.DebugLog) Debug.Log(ScopeTdcControlsMod.Tag + " menu window learnt: " + go.name);
        }

        /// <summary>
        /// One of the game's menus or full-screen windows is up: the escape menu (and the
        /// settings / load / save screens opened from it), the overviews, crew, journal, map,
        /// headquarters, dialogue and the like. Our overlay must not sit on top of those.
        /// Checked two ways: the windows themselves being shown, and the game's UI mode
        /// (the scope view runs in DeviceManualMode, never one of the modes below).
        /// </summary>
        static bool GameMenuOpen()
        {
            try
            {
                if (gameUi == null && Time.unscaledTime >= menuLookupAt)
                {
                    menuLookupAt = Time.unscaledTime + 5f;
                    gameUi = Get<GameUI>();
                }
                string open = null;
                for (int i = 0; i < menuObjects.Count; i++)
                {
                    var go = menuObjects[i];
                    if (go != null && go.activeInHierarchy) { open = go.name; break; }
                }

                if (open == null && gameUi != null)
                {
                    var mode = gameUi.CurrentMode;
                    if (GyroConfig.DebugLog && mode != loggedMode)
                    {
                        loggedMode = mode;
                        Debug.Log(ScopeTdcControlsMod.Tag + " game UI mode: " + mode);
                    }
                    switch (mode)
                    {
                        case GameUI.Mode.FullscreenUI:
                        case GameUI.Mode.FullscreenHighBarUI:
                        case GameUI.Mode.Map:
                        case GameUI.Mode.MapCutscene:
                        case GameUI.Mode.Headquarters:
                        case GameUI.Mode.Dialogue:
                        case GameUI.Mode.StoryPlayerUI:
                        case GameUI.Mode.PortActivitiesUI:
                            open = "mode " + mode;
                            break;
                    }
                }
                if (GyroConfig.DebugLog && open != loggedMenu)
                {
                    loggedMenu = open;
                    Debug.Log(ScopeTdcControlsMod.Tag + (open != null ? " game menu open (" + open + "): overlay hidden" : " game menu closed"));
                }
                return open != null;
            }
            catch (Exception e)
            {
                if (GyroConfig.DebugLog) Debug.LogWarning(ScopeTdcControlsMod.Tag + " menu check failed: " + e.Message);
                return false;
            }
        }

        /// <summary>The game's loading screen is up (loading a save, going back to the menu).</summary>
        static bool GameLoading()
        {
            try
            {
                if (loadingUi == null && Time.unscaledTime >= loadingUiLookupAt)
                {
                    loadingUiLookupAt = Time.unscaledTime + 1f;
                    loadingUi = Get<UBOAT.Game.UI.Loading.LoadingUIController>();
                    if (loadingUi == null)
                    {
                        var all = Resources.FindObjectsOfTypeAll<UBOAT.Game.UI.Loading.LoadingUIController>();
                        if (all != null && all.Length > 0) loadingUi = all[0];
                    }
                }
                return loadingUi != null && loadingUi.IsLoading;
            }
            catch { return false; }
        }

        /// <summary>
        /// Keep our overlay out of the game's loading screens and its shutdown: hidden
        /// while the game is loading (so it doesn't appear before the game itself) and
        /// gone the moment the game starts quitting (so it isn't the last thing left).
        /// </summary>
        void UpdateSuppression()
        {
            if (!quitHooked)
            {
                quitHooked = true;
                Application.quitting += () =>
                {
                    quitting = true;
                    if (instance != null && instance.canvas != null) instance.canvas.enabled = false;
                    if (instance != null) instance.SyncElevatorLayer();
                };
            }
            bool s = quitting || GameLoading() || GameMenuOpen();
            if (s == suppressed) return;
            suppressed = s;
            if (s) HideTip();
            if (canvas != null) canvas.enabled = visibleWanted && !suppressed;
            SyncElevatorLayer();
        }

        void Update()
        {
            UpdateSuppression();
            if (ScopeAim.Active)
            {
                if (periscopeUI == null) ScopeAim.Stop();
                else ScopeAim.Tick(Tdc());
            }
            PeriscopeTravel.Tick();
            VoiceCallouts.Tick();
            MapSolutionPreview.Tick();
            TickTypedEntries();

            if (capturingKey) { CaptureHotkey(); return; } // the next key pressed becomes the hotkey

            // the hotkey does what the sidebar button does: panel, windows and counters hide, the
            // raise / lower fully buttons stay
            if (GyroConfig.ToggleKey != KeyCode.None && periscopeUI != null && !Typing && Input.GetKeyDown(GyroConfig.ToggleKey))
                OnSidebarButton(!GyroConfig.ControlsVisible);

            // safety net: the element is gone, hidden, or its window is: no pop-up left behind
            if (pendingTip != null && (tipSource == null || !tipSource.isActiveAndEnabled || canvas == null || !canvas.enabled)) HideTip();
            if (pendingTip != null)
            {
                if (!tipShown && Time.unscaledTime >= pendingTipTime) ShowTipNow();
                else if (tipShown) PositionTip();
            }
        }

        void OnDestroy() { SuppressStandalone(false); }

        void LateUpdate()
        {
            LateUpdateLayout();
            KeepOnScreen(); // after every window has been placed this frame
        }

        void LateUpdateLayout()
        {
            SyncElevatorLayer(); // follows our canvas on and off, wherever that was switched
            if (canvas == null || !canvas.enabled || counterPanel == null) { SuppressStandalone(false); return; }
            if (periscopeUI == null || !periscopeUI.isActiveAndEnabled) { SetVisible(false); SuppressStandalone(false); return; }

            bool uiHidden = GameUiHidden();
            var tdc = Tdc();
            bool binoculars = InBinoculars();
            SidebarButton.SetHidden(binoculars); // our sidebar button too
            bool show = tdc != null && !(uiHidden && GyroConfig.HideWithGameUI) && !binoculars; // nothing of ours on the bridge binoculars
            counterPanel.gameObject.SetActive(show && GyroConfig.ShowGyros && GyroConfig.ControlsVisible); // hidden with the sidebar button too
            UpdateBearingIconHover();
            // the TRUE bearing counter: with the other windows, or alone on the binoculars if that setting is on
            bool trueOn = trueRow != null && (GyroConfig.ControlsVisible || GyroConfig.TrueAlways) // "Show always": also with our windows hidden
                          && (binoculars ? GyroConfig.TrueBearingOnBinoculars && !(uiHidden && GyroConfig.HideWithGameUI)
                                         : show && GyroConfig.ShowTrueBearing);
            // while our windows (or our TRUE counter) are up, the True Bearing on Periscope mod's counter stays hidden
            SuppressStandalone((show && GyroConfig.ControlsVisible) || trueOn);
            if (trueRow != null && trueRow.Panel.gameObject.activeSelf != trueOn) trueRow.Panel.gameObject.SetActive(trueOn);
            if (controlsPanel != null)
            {
                bool panel = show && GyroConfig.ControlsVisible;
                if (controlsPanel.gameObject.activeSelf != panel) controlsPanel.gameObject.SetActive(panel);
            }
            bool dialsOn = show && GyroConfig.ControlsVisible && GyroConfig.ShowDials && dialsPanel != null;
            if (dialsPanel != null && dialsPanel.gameObject.activeSelf != dialsOn) dialsPanel.gameObject.SetActive(dialsOn);
            bool spreadOn = show && GyroConfig.ControlsVisible && spreadPanel != null && SpreadWanted();
            if (spreadPanel != null && spreadPanel.gameObject.activeSelf != spreadOn) spreadPanel.gameObject.SetActive(spreadOn);
            bool turnOn = show && GyroConfig.ControlsVisible && turnPanel != null && TurnRateWanted();
            if (turnPanel != null && turnPanel.gameObject.activeSelf != turnOn) turnPanel.gameObject.SetActive(turnOn);
            bool gyroSetOn = show && GyroConfig.ControlsVisible && GyroConfig.ShowGyroSet && gyroSetPanel != null && BowGroup() != null;
            if (gyroSetPanel != null && gyroSetPanel.gameObject.activeSelf != gyroSetOn) gyroSetPanel.gameObject.SetActive(gyroSetOn);
            bool sternSetOn = show && GyroConfig.ControlsVisible && GyroConfig.ShowSternGyroSet && sternSetPanel != null && SternGroup() != null;
            if (sternSetPanel != null && sternSetPanel.gameObject.activeSelf != sternSetOn) sternSetPanel.gameObject.SetActive(sternSetOn);
            bool bearingOn = show && GyroConfig.ControlsVisible && GyroConfig.ShowBearing && bearingPanel != null;
            if (bearingPanel != null && bearingPanel.gameObject.activeSelf != bearingOn) bearingPanel.gameObject.SetActive(bearingOn);
            if (show && GyroConfig.ControlsVisible && GyroConfig.ShowTubes) ValidateTubes();
            bool tubesOn = show && GyroConfig.ControlsVisible && GyroConfig.ShowTubes && tubesPanel != null;
            if (tubesPanel != null && tubesPanel.gameObject.activeSelf != tubesOn) tubesPanel.gameObject.SetActive(tubesOn);
            if (show && GyroConfig.ControlsVisible) ValidateSwitches();
            bool switchesOn = show && GyroConfig.ControlsVisible && GyroConfig.ShowSwitches && switchesPanel != null;
            if (switchesPanel != null && switchesPanel.gameObject.activeSelf != switchesOn) switchesPanel.gameObject.SetActive(switchesOn);
            bool leverOn = show && GyroConfig.ControlsVisible && GyroConfig.ShowLever && leverPanel != null;
            if (leverPanel != null && leverPanel.gameObject.activeSelf != leverOn) leverPanel.gameObject.SetActive(leverOn);
            if (show && GyroConfig.ControlsVisible) ValidateDirections();
            bool directionsOn = show && GyroConfig.ControlsVisible && GyroConfig.ShowDirections && directionsPanel != null;
            if (directionsPanel != null && directionsPanel.gameObject.activeSelf != directionsOn) directionsPanel.gameObject.SetActive(directionsOn);
            ValidateTorpedo(show && GyroConfig.ControlsVisible); // shown only while a checked tube holds a torpedo
            SetStockElevatorHidden(GyroConfig.HideStockElevator);
            UpdateElevatorButtons(uiHidden || binoculars || GyroConfig.HideStockElevator);
            if (!show)
            {
                HideTip();
                if (trueOn) // binoculars: only the TRUE bearing counter, in the gyro angle counter's place
                {
                    PositionCounter(uiHidden);
                    UpdateTrueBearing();
                    PositionTrueBearing(true);
                }
                return;
            }

            SlewTdcBearing(tdc); // a bearing set on the target bearing dials, driven there smoothly (even with the window closed)
            UpdateCounter(tdc);
            UpdateControls(tdc);
            UpdateBoxTint(); // off-white windows follow the boat's interior light colour
            PositionCounter(uiHidden);
            if (trueOn)
            {
                UpdateTrueBearing();
                PositionTrueBearing(false); // after the counter: it sits above it
            }
            PositionControls(uiHidden);
            if (dialsOn)
            {
                UpdateDials(tdc, IsTdcManned(tdc));
                PositionDials();
            }
            if (spreadOn)
            {
                UpdateSpread(tdc, IsTdcManned(tdc));
                PositionSpread(); // after the dials: it sits beside them
            }
            if (turnOn)
            {
                UpdateTurnRate(tdc, IsTdcManned(tdc));
                PositionTurnRate(); // after the dials: it sits beside them
            }
            PaintIconToggles();
            if (gyroSetOn)
            {
                UpdateGyroSet();
                PositionGyroSet();
            }
            if (sternSetOn)
            {
                UpdateSternGyroSet();
                PositionSternGyroSet();
            }
            if (bearingOn)
            {
                UpdateBearing(tdc, IsTdcManned(tdc));
                PositionBearing();
            }
            if (tubesOn)
            {
                UpdateTubes();
                PositionTubes();
            }
            if (switchesOn)
            {
                UpdateSwitches();
                PositionSwitches();
            }
            if (leverOn)
            {
                UpdateLever();
                PositionLever();
            }
            if (directionsOn)
            {
                UpdateDirections();
                PositionDirections();
            }
        }

        /// <summary>
        /// Looking through binoculars: they open the same scope view, but none of this mod's windows
        /// belong there. Two kinds, which the game's own scope screen treats alike (PeriscopeUI):
        ///   "Binocular"        - your own, from first person with the B key;
        ///   "Observation Spot" - the watch officer's on the bridge (manning the observation post).
        /// The UZO ("Targeting Sight") is also a binocular-type sight but keeps them.
        /// </summary>
        static bool InBinoculars()
        {
            try
            {
                var ctrl = ScopeAim.CurrentController();
                var scope = ctrl != null ? ctrl.Periscope : null;
                if (scope == null || !scope.IsBinocular || scope.name == null) return false;
                return scope.name.StartsWith("Binocular", StringComparison.Ordinal)
                    || scope.name.StartsWith("Observation Spot", StringComparison.Ordinal);
            }
            catch { return false; }
        }

        /// <summary>Same test the game uses for the TDC station: someone working at its Interactable.</summary>
        bool IsTdcManned(TorpedoCalculator tdc)
        {
            if (!GyroConfig.TdcOperatorRequired) return true; // works without an operator: never shown as unmanned
            if (!ReferenceEquals(tdc, stationTdc))
            {
                stationTdc = tdc;
                tdcStation = tdc != null ? tdc.GetComponent<Interactable>() : null;
                if (tdcStation == null && tdc != null) tdcStation = tdc.GetComponentInParent<Interactable>();
            }
            if (tdcStation == null) return true; // can't tell: treat as manned
            var list = tdcStation.InteractingCharacters;
            return list != null && list.Count > 0;
        }

        void UpdateCounter(TorpedoCalculator tdc)
        {
            Drive(tdcRow, tdc.GyroAngle);

            // TDC not manned: grey TDC counter + note, every other row hidden
            bool manned = IsTdcManned(tdc);
            if (unmannedVeil.gameObject.activeSelf == manned)
            {
                unmannedVeil.gameObject.SetActive(!manned);
                unmannedNote.gameObject.SetActive(!manned);
                unmannedVeil.transform.SetAsLastSibling(); // over the drums and lamp of the TDC row
            }

            // parallax readout
            float y = -RowStackGap;
            if (parRow != null)
            {
                parRow.Panel.gameObject.SetActive(manned);
                if (manned)
                {
                    parRow.Panel.anchoredPosition = new Vector2(0f, y);
                    y -= parRow.Panel.sizeDelta.y + RowStackGap;
                    Render(parRow, Parallax.CorrectionDegrees(tdc)); // the TDC's parallax motor already smooths it
                }
            }

            // receiver readouts: the gyro angle actually set on the tube groups
            var group = tdc.GyroAngleReceiver;
            TorpedoLauncherGroup bow, stern;
            ReceiverGroups(out bow, out stern);

            TorpedoLauncherGroup groupA = null, groupB = null;
            if (GyroConfig.ShowReceiverAngle && manned)
            {
                if (GyroConfig.ActiveReceiverOnly) groupA = group; // only the selected one, none while off
                else { groupA = bow; groupB = stern; }             // every receiver the boat has, even while off
                if (groupA == null && groupB != null) { groupA = groupB; groupB = null; }
            }
            ShowReceiverRow(rcvRowA, groupA, group, ref y);
            ShowReceiverRow(rcvRowB, groupB, group, ref y);

            // TDC row: blue follow lamp, lit while the TDC is NOT following the bearing
            if (tdcRow.RowLamp != null) tdcRow.RowLamp.Set(!tdc.BearingFollowUpEnabled, LampBlue);
        }

        static void ReceiverGroups(out TorpedoLauncherGroup bow, out TorpedoLauncherGroup stern)
        {
            bow = stern = null;
            var boxes = Boxes();
            if (boxes == null) return;
            if (bowReceiverField != null) bow = bowReceiverField(boxes);
            if (sternReceiverField != null) stern = sternReceiverField(boxes);
        }

        void ShowReceiverRow(CounterRow row, TorpedoLauncherGroup shown, TorpedoLauncherGroup active, ref float y)
        {
            bool visible = shown != null;
            if (row.Panel.gameObject.activeSelf != visible)
            {
                row.Panel.gameObject.SetActive(visible);
                row.Displayed = float.NaN; // jump straight to the value when it reappears
            }
            if (!visible) return;

            row.Panel.anchoredPosition = new Vector2(0f, y);
            y -= row.Panel.sizeDelta.y + RowStackGap;
            row.ShownGroup = shown;

            bool stern = IsSternGroup(shown);
            string label = stern ? Strings.Stern : Strings.Bow;
            if (row.Label.text != label) row.Label.text = label;
            // with all receivers shown, the one receiving the TDC angle has the bright label
            bool isActive = ReferenceEquals(shown, active);
            row.Label.color = isActive || GyroConfig.ActiveReceiverOnly ? LabelColor : new Color(LabelColor.r, LabelColor.g, LabelColor.b, 0.45f);
            Drive(row, shown.SetGyroAngle);

            // gyro-set lamp on the selected receiver's row only (none while the receiver is off)
            if (row.LampSlot != null)
            {
                if (row.LampSlot.activeSelf != isActive) row.LampSlot.SetActive(isActive);
                if (isActive)
                {
                    bool synced = Mathf.Abs(Mathf.DeltaAngle(shown.SetGyroAngle, shown.ReceivedGyroAngle)) < SyncTolerance;
                    row.RowLamp.Set(true, synced ? LampGreen : LampRed);
                }
            }
        }

        static void Drive(CounterRow row, float target)
        {
            if (row == null || float.IsNaN(target) || float.IsInfinity(target)) return;
            if (float.IsNaN(row.Displayed) || GyroConfig.RollSpeed <= 0f)
                row.Displayed = target;
            else
                row.Displayed = Mathf.MoveTowardsAngle(row.Displayed, target, GyroConfig.RollSpeed * Time.unscaledDeltaTime);
            Render(row, Normalize(row.Displayed));
        }

        static bool IsSternGroup(TorpedoLauncherGroup group)
        {
            var boxes = Boxes();
            if (boxes != null)
            {
                if (sternReceiverField != null && ReferenceEquals(sternReceiverField(boxes), group)) return true;
                if (bowReceiverField != null && ReferenceEquals(bowReceiverField(boxes), group)) return false;
                if (boxes.GyroAngleReceiver == GyroAngleReceiverSetting.Stern) return true;
            }
            return !group.name.Contains("Bow");
        }

        void UpdateControls(TorpedoCalculator tdc)
        {
            if (controlsPanel == null) return;

            // parallax direction: indicator only while auto is on
            bool fwd = Parallax.IsForward(tdc);
            bool manualPar = !GyroConfig.AutoParallax;
            if (segParallax != null) { segParallax.Set(fwd ? 0 : 1); segParallax.Interactable = manualPar; }

            bool follow = tdc.BearingFollowUpEnabled;
            if (followLamp != null) followLamp.Set(!follow, LampBlue); // blue = NOT following, dark = following
            if (segFollow != null) segFollow.Set(follow ? 0 : 1);
            if (btnResetSizes != null) btnResetSizes.Paint(false, true);
            if (btnResetPositions != null) btnResetPositions.Paint(false, true);
            if (btnSettings != null) btnSettings.Paint(settingsOpen, true);
            if (btnHotkey != null && settingsOpen) btnHotkey.Paint(capturingKey, true);
            PaintChecks(windowChecks);
            if (settingsOpen) PaintChecks(checks);
        }

        static void PaintChecks(List<Check> list)
        {
            foreach (var c in list)
            {
                bool on = c.Enabled == null || c.Enabled();
                c.Fill.enabled = c.Get();
                c.Fill.color = on ? ModernAccent : new Color(ModernAccent.r, ModernAccent.g, ModernAccent.b, 0.35f);
                if (c.Label != null) c.Label.color = on ? DigitLight : new Color(DigitLight.r, DigitLight.g, DigitLight.b, 0.38f);
                c.Bg.color = c.Hover && on ? new Color(ModernHover.r, ModernHover.g, ModernHover.b, 0.6f) : Color.clear;
            }
        }

        static float Normalize(float a)
        {
            a %= 360f;
            if (a < 0f) a += 360f;
            return a;
        }

        /// <summary>Odometer logic: lowest drum turns smoothly, higher drums only roll during carry.</summary>
        static void Render(CounterRow row, float angle)
        {
            bool tenths = row.Tenths;
            float value = angle;
            float wrapLimit = 360f;

            if (row.Signed)
            {
                // signed small angle (parallax): +/- sign and the magnitude
                value = Mathf.Min(Mathf.Abs(angle), 999f);
                wrapLimit = float.MaxValue;
                if (row.Side != null)
                    row.Side.text = value < 0.05f ? "" : (angle < 0f ? "-" : "+");
            }
            else if (GyroConfig.LeftRight && !row.Absolute)
            {
                float signed = angle > 180f ? angle - 360f : angle;
                value = Mathf.Abs(signed);
                wrapLimit = float.MaxValue; // 0..180, no wrap
                if (row.Side != null)
                    row.Side.text = value < (tenths ? 0.05f : 0.5f) ? "" : (signed < 0f ? "L" : "R");
            }

            double unit = tenths ? 10.0 : 1.0;
            double n = value * unit;
            double nLimit = wrapLimit * unit;
            var strips = row.Strips;
            int count = strips.Count;

            // final step before 360 (the lowest drum passing its last digit): every drum rolls
            // over to 0 together with it (359 -> 000), using that step's fraction. The normal
            // carry rule only covers drums whose right-hand neighbours all show 9 (the tens),
            // not the hundreds, which sit on 59.
            bool wrapping = n > nLimit - 1.0;
            double wrapRoll = wrapping ? n - Math.Floor(n) : 0.0;

            for (int k = 0; k < count; k++)
            {
                int idx = count - 1 - k;
                double p = Math.Pow(10.0, k);
                double pos;
                int patch = -1;
                if (k == 0)
                {
                    pos = n % 10.0;
                }
                else
                {
                    // a drum turns while every drum to its right is passing 9 -> 0
                    double digit = Math.Floor(n / p) % 10.0;
                    double rem = n % p;
                    double roll = rem - (p - 1.0);
                    if (wrapping) roll = wrapRoll;
                    pos = digit + (roll > 0.0 ? roll : 0.0);
                    if (wrapping && roll > 0.0) patch = (int)digit + 1; // that slot shows "0" while rolling over
                }
                SetWrapPatch(row, idx, patch);
                row.Strips[idx].anchoredPosition = new Vector2(0f, (float)(pos * DigitH));
            }
        }

        /// <summary>Relabels one slot of a drum as "0" (or restores it), for the 359 -> 000 roll-over.</summary>
        static void SetWrapPatch(CounterRow row, int drum, int slot)
        {
            if (row.Patched[drum] == slot) return;
            var digits = row.Digits[drum];
            int old = row.Patched[drum];
            if (old >= 0 && old < digits.Length) digits[old].text = (old % 10).ToString();
            if (slot >= 0 && slot < digits.Length) digits[slot].text = "0";
            row.Patched[drum] = slot;
        }

        // ------------------------------------------------------------------ positioning

        bool ScreenRect(RectTransform rt, out Vector2 min, out Vector2 max)
        {
            rt.GetWorldCorners(corners);
            var c = rt.GetComponentInParent<Canvas>();
            Canvas rc = c != null ? c.rootCanvas : null;
            Camera cam = (rc == null || rc.renderMode == RenderMode.ScreenSpaceOverlay) ? null : rc.worldCamera;
            min = new Vector2(float.MaxValue, float.MaxValue);
            max = new Vector2(float.MinValue, float.MinValue);
            for (int i = 0; i < 4; i++)
            {
                Vector2 p = RectTransformUtility.WorldToScreenPoint(cam, corners[i]);
                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
            }
            return max.x > min.x && max.y > min.y;
        }

        Vector2 ToLocal(Vector2 screen)
        {
            Vector2 local;
            RectTransformUtility.ScreenPointToLocalPointInRectangle(canvasRect, screen, null, out local);
            return local;
        }

        /// <summary>Store where the bearing tape is (screen fraction): the counter's fixed spot from then on.</summary>
        static void RememberTapeAnchor(Vector2 screenPoint)
        {
            if (Screen.width <= 0 || Screen.height <= 0) return;
            float fx = screenPoint.x / Screen.width, fy = screenPoint.y / Screen.height;
            bool known = !float.IsNaN(GyroConfig.TapeAnchorX) && !float.IsNaN(GyroConfig.TapeAnchorY);
            if (known && Mathf.Abs(fx - GyroConfig.TapeAnchorX) < 0.001f && Mathf.Abs(fy - GyroConfig.TapeAnchorY) < 0.001f) return;
            GyroConfig.TapeAnchorX = fx;
            GyroConfig.TapeAnchorY = fy;
            GyroConfig.SavePrecise("TapeAnchorX", fx);
            GyroConfig.SavePrecise("TapeAnchorY", fy);
        }

        void PositionCounter(bool uiHidden)
        {
            Vector2 pivot = new Vector2(0.5f, GyroConfig.Above ? 0f : 1f);
            Vector2 gap = new Vector2(0f, GyroConfig.Above ? GyroConfig.Gap : -GyroConfig.Gap);
            bool anchorKnown = !float.IsNaN(GyroConfig.TapeAnchorX) && !float.IsNaN(GyroConfig.TapeAnchorY);

            // first start (no spot saved yet): take it from the bearing tape, only while the game UI
            // is in its normal state, and only once the tape has held still for a moment (it may
            // still be laid out or sliding in). After that the counter stays put: the tape, another
            // compass on screen or another mod moving things no longer shifts it; only a drag does.
            bool provisional = false;
            if (GyroConfig.AnchorToCompass && !anchorKnown)
            {
                bool compassFresh = lastCompass != null && lastCompass.isActiveAndEnabled && Time.frameCount - lastCompassFrame <= 5;
                Vector2 mn, mx;
                if (compassFresh && !uiHidden && ScreenRect(lastCompass.rectTransform, out mn, out mx))
                {
                    float cx = (mn.x + mx.x) * 0.5f;
                    Vector2 edge = GyroConfig.Above ? new Vector2(cx, mx.y) : new Vector2(cx, mn.y);
                    if (tapeStableSince < 0f || (edge - tapeCandidate).sqrMagnitude > 1f)
                    {
                        tapeCandidate = edge;
                        tapeStableSince = Time.unscaledTime;
                    }
                    else if (Time.unscaledTime - tapeStableSince >= TapeSettleTime)
                    {
                        RememberTapeAnchor(edge);
                        anchorKnown = true;
                        Debug.Log(ScopeTdcControlsMod.Tag + " counter placed under bearing tape '" + lastCompass.name
                                  + "'; it keeps this spot from now on (TapeAnchorX/Y in the config)");
                    }
                }
                provisional = !anchorKnown && tapeStableSince >= 0f;
            }

            Vector2 basePos;
            if (GyroConfig.AnchorToCompass && anchorKnown)
                basePos = ToLocal(new Vector2(Screen.width * GyroConfig.TapeAnchorX, Screen.height * GyroConfig.TapeAnchorY)) + gap;
            else if (provisional)
                basePos = ToLocal(tapeCandidate) + gap; // under the tape until its spot is settled
            else
                basePos = ToLocal(new Vector2(Screen.width * GyroConfig.FallbackX, Screen.height * GyroConfig.FallbackY));

            // above the tape: leave room for the rows hanging underneath, always the
            // most there can be, so the TDC row doesn't jump when rows appear/disappear
            float reserve = 0f;
            if (GyroConfig.Above && rcvRowA != null)
            {
                float rowH = rcvRowA.Panel.sizeDelta.y + RowStackGap;
                if (parRow != null) reserve += parRow.Panel.sizeDelta.y + RowStackGap;
                if (GyroConfig.ShowReceiverAngle)
                {
                    int rows = 1;
                    if (!GyroConfig.ActiveReceiverOnly)
                    {
                        TorpedoLauncherGroup b, s;
                        ReceiverGroups(out b, out s);
                        rows = (b != null && s != null) ? 2 : 1;
                    }
                    reserve += rows * rowH;
                }
                reserve *= GyroConfig.Scale;
            }

            counterPanel.pivot = pivot;
            counterPanel.anchoredPosition = basePos + new Vector2(GyroConfig.OffsetX, GyroConfig.OffsetY + reserve);
        }

        void PositionControls(bool uiHidden)
        {
            if (controlsPanel == null) return;

            if (GyroConfig.ControlsAtElevator && !uiHidden)
            {
                Vector2 mn, mx;
                if (ElevatorRect(out mn, out mx))
                {
                    Vector2 lmin = ToLocal(mn), lmax = ToLocal(mx);
                    float panelW = controlsPanel.sizeDelta.x * GyroConfig.Scale;
                    float halfW = canvasRect.rect.width * 0.5f;
                    float cy = (lmin.y + lmax.y) * 0.5f;
                    if (lmax.x + GyroConfig.ControlsGap + panelW <= halfW - 4f)
                    {
                        controlsLatch = new Vector2(lmax.x + GyroConfig.ControlsGap, cy);
                        controlsLatchPivot = new Vector2(0f, 0.5f);
                    }
                    else
                    {
                        // no room on the right edge of the screen: sit on the left of the control
                        controlsLatch = new Vector2(lmin.x - GyroConfig.ControlsGap, cy);
                        controlsLatchPivot = new Vector2(1f, 0.5f);
                    }
                    if (!loggedControlsAnchor)
                    {
                        loggedControlsAnchor = true;
                        Debug.Log(ScopeTdcControlsMod.Tag + " controls anchored " + (controlsLatchPivot.x == 0f ? "right" : "left") + " of the periscope raise/lower control");
                    }
                    hasControlsLatch = true;
                }
            }

            Vector2 basePos;
            Vector2 pivot;
            if (GyroConfig.ControlsAtElevator && hasControlsLatch)
            {
                basePos = controlsLatch;
                pivot = controlsLatchPivot;
            }
            else
            {
                basePos = ToLocal(new Vector2(Screen.width * GyroConfig.ControlsX, Screen.height * GyroConfig.ControlsY));
                pivot = new Vector2(0.5f, 0.5f);
            }
            controlsPanel.pivot = pivot;
            controlsPanel.anchoredPosition = basePos + new Vector2(GyroConfig.ControlsOffsetX, GyroConfig.ControlsOffsetY)
                + new Vector2(0f, (controlsFullH - controlsPanel.sizeDelta.y) * (1f - pivot.y) * GyroConfig.Scale); // rolled up: the title bar stays put

            PlaceSettingsBeside(); // to the left of the menu in the right half of the screen, else to its right
        }

        /// <summary>Screen bounds of the periscope raise/lower buttons (vanilla PeriscopeUI).</summary>
        bool ElevatorRect(out Vector2 min, out Vector2 max)
        {
            min = new Vector2(float.MaxValue, float.MaxValue);
            max = new Vector2(float.MinValue, float.MinValue);
            bool any = false;
            ResolveFields();
            foreach (var f in new[] { elevatorUpField, elevatorDownField })
            {
                if (f == null || periscopeUI == null) continue;
                var comp = f.GetValue(periscopeUI) as Component;
                if (comp == null || !comp.gameObject.activeInHierarchy) continue;
                var rt = comp.transform as RectTransform;
                if (rt == null) continue;
                Vector2 a, b;
                if (!ScreenRect(rt, out a, out b)) continue;
                min = Vector2.Min(min, a);
                max = Vector2.Max(max, b);
                any = true;
            }
            return any;
        }
    }
}
