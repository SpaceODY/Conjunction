using UnityEngine;
using UnityEngine.UI;

namespace Conjunction
{
    /// <summary>
    /// Stock popups are see-through: over the busy Administration screen its text showed behind ours (in-game test 2026-12-07).
    /// Puts a dark, nearly opaque panel inside the dialog's window, behind its contents: first child of the dialog's root (which
    /// carries the window Image), so it draws after that background and before everything else. Sizes are not laid out yet when
    /// SpawnPopupDialog returns (all rects 0), so the root is used, not the largest Image. The root is a VerticalLayoutGroup:
    /// the panel ignores layout or it would become a row.
    /// </summary>
    public static class SolidPopup
    {
        public static readonly Color Back = new Color(0.07f, 0.09f, 0.12f, 0.96f);

        public static PopupDialog Apply(PopupDialog d)
        {
            if (d == null) return d;
            var win = d.GetComponent<Image>();
            if (win == null || win.transform.Find("ConjSolidBack") != null) return d;
            var go = new GameObject("ConjSolidBack", typeof(RectTransform), typeof(LayoutElement));
            go.GetComponent<LayoutElement>().ignoreLayout = true;
            var rt = (RectTransform)go.transform;
            rt.SetParent(win.transform, false); rt.SetAsFirstSibling();
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one; rt.offsetMin = new Vector2(3, 3); rt.offsetMax = new Vector2(-3, -3);
            var back = go.AddComponent<Image>(); back.color = Back; back.raycastTarget = false;
            return d;
        }
    }
}
