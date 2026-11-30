using UnityEditor;
using UnityEngine;

namespace Doji.AI.ModelHub.Sandbox.Editor
{
    /// <summary>
    /// Shows a <see cref="PopupWindowContent"/> in a plain window, so <see cref="DocScreenshots"/> can capture it. A real
    /// popup needs a click to open and closes when it loses focus. The content's buttons that close the popup do nothing
    /// here.
    /// </summary>
    internal sealed class DocPopupHost : EditorWindow
    {
        public static DocPopupHost Show(PopupWindowContent content)
        {
            var host = CreateInstance<DocPopupHost>();
            host.titleContent = new GUIContent("Popup");
            host.rootVisualElement.Add(content.CreateGUI());
            var size = content.GetWindowSize();
            host.ShowUtility();
            host.position = new Rect(200f, 200f, size.x, size.y);
            return host;
        }
    }
}
