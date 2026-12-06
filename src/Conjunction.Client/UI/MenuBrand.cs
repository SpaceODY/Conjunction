using System;
using System.Collections;
using UnityEngine;

namespace Conjunction
{
    /// <summary>
    /// Original "CONJUNCTION" wordmark under the stock KSP logo on the main menu. The logo itself is not touched.
    /// Made from a copy of the Start Game button with its button and collider removed, so it is plain 3D text.
    /// </summary>
    [KSPAddon(KSPAddon.Startup.MainMenu, false)]
    public class MenuBrand : MonoBehaviour
    {
        private const float Offset = 1f;   // button spacings above Start Game
        private const float Size = 0.8f;   // of the button text size

        private void Start() { StartCoroutine(Place()); }

        private IEnumerator Place()
        {
            yield return null; // let MainMenu finish its own Start
            try
            {
                var menu = FindObjectOfType<MainMenu>();
                if (menu == null || menu.startBtn == null || menu.settingBtn == null) { Debug.LogWarning("[Conjunction] Menu wordmark: main menu buttons not found"); yield break; }
                var start = menu.startBtn.transform;
                var copy = Instantiate(menu.startBtn.gameObject, start.parent);
                copy.name = "ConjunctionWordmark";
                foreach (var b in copy.GetComponentsInChildren<TextProButton3D>(true)) DestroyImmediate(b);
                foreach (var c in copy.GetComponentsInChildren<Collider>(true)) DestroyImmediate(c);
                copy.transform.localRotation = start.localRotation;
                copy.transform.localScale = start.localScale;
                copy.transform.position = start.position + (start.position - menu.settingBtn.transform.position) * Offset;

                Component tmp = null;
                foreach (var c in copy.GetComponentsInChildren<Component>(true))
                    if (c != null && c.GetType().Name == "TextMeshPro") { tmp = c; break; }
                if (tmp == null) { Debug.LogWarning("[Conjunction] Menu wordmark: no TextMeshPro on the copy"); yield break; }
                var t = tmp.GetType();
                t.GetProperty("text").SetValue(tmp, "CONJUNCTION", null);
                t.GetProperty("color").SetValue(tmp, new Color(0.31f, 0.66f, 1f), null);
                var fs = t.GetProperty("fontSize");
                fs.SetValue(tmp, (float)fs.GetValue(tmp, null) * Size, null);
                copy.SetActive(true);
            }
            catch (Exception e) { Debug.LogWarning("[Conjunction] Menu wordmark: " + e.Message); }
        }
    }
}
