using UnityEngine;
using UnityEngine.UI;

namespace ScopeTdcControls
{
    public partial class GyroCounterUI
    {
        // The menu, its settings and the digital counters (gyro angle, parallax, receivers, true
        // bearing) share the look of the Ships in Sight! panel: a dark see-through panel with
        // rounded corners and no edge line, plain grey buttons that turn gold when on. The dial
        // windows keep the boat's painted-box look (BoxFrame).
        static readonly Color ModernPanel = new Color(0.08f, 0.09f, 0.10f, 0.86f);
        static readonly Color ModernButton = new Color(0.22f, 0.24f, 0.26f, 1f);
        static readonly Color ModernHover = new Color(0.30f, 0.32f, 0.35f, 1f);
        static readonly Color ModernPressed = new Color(0.55f, 0.42f, 0.16f, 1f);
        static readonly Color ModernInset = new Color(0.20f, 0.21f, 0.23f, 0.90f);
        static readonly Color ModernAccent = new Color(0.86f, 0.74f, 0.48f, 1f);
        static readonly Color ModernDivider = new Color(0.92f, 0.90f, 0.84f, 0.14f);
        static readonly Color ModernPopup = new Color(0.08f, 0.09f, 0.10f, 0.96f); // tooltips and the tube menu: nearly solid

        const float MenuCornerRadius = 10f;    // the menu and its settings panel
        const float CounterCornerRadius = 4f;  // the counters: smaller windows, smaller corners
        const float ButtonCornerRadius = 4f;
        const float CheckCornerRadius = 3f;
        const float PopupCornerRadius = 6f;    // tooltips and the tube menu

        /// <summary>
        /// Gives an image rounded corners of about this radius (UI units): the box frames' rounded
        /// sprite, nine-sliced, its corners shrunk by the pixels-per-unit multiplier.
        /// </summary>
        static void Round(Image img, float radius)
        {
            img.sprite = RoundedBoxSprite();
            img.type = Image.Type.Sliced;
            img.pixelsPerUnitMultiplier = BoxCornerRadius / Mathf.Max(0.5f, radius);
        }
    }
}
