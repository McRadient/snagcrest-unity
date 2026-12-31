using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;
using UObject = UnityEngine.Object;

namespace SnagCrestSdk
{
    // Finds text fields (to black them out) and names clicked buttons. uGUI and TextMeshPro
    // are looked up by name, so games without them still compile.
    public sealed partial class SnagCrest
    {
        static readonly Type InputFieldType = Type.GetType("UnityEngine.UI.InputField, UnityEngine.UI");
        static readonly Type TmpInputType = Type.GetType("TMPro.TMP_InputField, Unity.TextMeshPro");
        static readonly Type SelectableType = Type.GetType("UnityEngine.UI.Selectable, UnityEngine.UI");

        static Rect ScreenRect(RectTransform rt)
        {
            var canvas = rt.GetComponentInParent<Canvas>();
            Camera cam = null;
            if (canvas != null && canvas.rootCanvas.renderMode != RenderMode.ScreenSpaceOverlay)
                cam = canvas.rootCanvas.worldCamera != null ? canvas.rootCanvas.worldCamera : Camera.main;
            var corners = new Vector3[4];
            rt.GetWorldCorners(corners);
            Vector2 min = RectTransformUtility.WorldToScreenPoint(cam, corners[0]), max = min;
            foreach (var c in corners)
            {
                var p = RectTransformUtility.WorldToScreenPoint(cam, c);
                min = Vector2.Min(min, p); max = Vector2.Max(max, p);
            }
            return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        }

        // Screen pixels, origin bottom-left.
        List<Rect> PrivateAreas()
        {
            var areas = new List<Rect>();
            foreach (var type in new[] { InputFieldType, TmpInputType, typeof(SnagCrestPrivate) })
            {
                if (type == null) continue;
                foreach (var found in UObject.FindObjectsOfType(type))
                    if (found is Component c && c.transform is RectTransform rt) areas.Add(ScreenRect(rt));
            }
            foreach (var doc in UObject.FindObjectsOfType<UIDocument>())
            {
                var root = doc.rootVisualElement;
                if (root == null || !(root.worldBound.width > 0)) continue;
                var scale = Screen.width / root.worldBound.width;
                root.Query<VisualElement>(className: "unity-base-text-field").ForEach(f =>
                {
                    var b = f.worldBound;
                    areas.Add(new Rect(b.x * scale, Screen.height - b.yMax * scale, b.width * scale, b.height * scale));
                });
            }
            return areas;
        }

        // Only button labels are read, never the contents of a field.
        static string Caption(Vector2 position)
        {
            if (SelectableType == null) return "Click";
            Component hit = null;
            var best = float.MaxValue;
            foreach (var found in UObject.FindObjectsOfType(SelectableType))
            {
                if (!(found is Component c) || !(c.transform is RectTransform rt)) continue;
                var r = ScreenRect(rt);
                if (r.Contains(position) && r.width * r.height < best) { hit = c; best = r.width * r.height; }
            }
            if (hit == null) return "Click";
            var kind = hit.GetType().Name;
            if (kind.Contains("InputField")) return "Click (text field)";
            if (!kind.Contains("Button")) return "Click (" + kind + ")";
            foreach (var child in hit.GetComponentsInChildren<Component>())
            {
                if (child == null) continue;
                var name = child.GetType().Name;
                if (name != "Text" && !name.StartsWith("TextMeshPro", StringComparison.Ordinal)) continue;
                var label = child.GetType().GetProperty("text")?.GetValue(child) as string;
                if (string.IsNullOrWhiteSpace(label)) continue;
                label = label.Trim();
                return "Click \"" + (label.Length > 40 ? label.Substring(0, 40) : label) + "\" (Button)";
            }
            return "Click (Button)";
        }
    }
}
