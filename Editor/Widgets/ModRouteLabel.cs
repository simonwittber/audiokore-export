using System.Collections.Generic;
using Dffrnt.AudioKore.Dsp;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // A line for a modulation source's card that names the targets its routes move, such as "Routes to: Filter Cutoff (+50%)".
    // The routes live in the library's matrix, the top-level field "modMatrix" that every preset's texture copies from.
    public static class ModRouteLabel
    {
        // The label for the source at 'source' (a field of the preset's texture). It stays up to date as the matrix changes.
        public static Label Create(SerializedProperty source, int sourceId)
        {
            var label = new Label
            {
                style = { fontSize = 10f, unityFontStyleAndWeight = FontStyle.Italic, marginTop = 2f, whiteSpace = WhiteSpace.Normal }
            };
            Refresh(label, Matrix(source), sourceId);
            label.TrackSerializedObjectValue(source.serializedObject, _ => Refresh(label, Matrix(source), sourceId));
            return label;
        }

        // The library's matrix, at the root of the same object as the source.
        static SerializedProperty Matrix(SerializedProperty source) => source.serializedObject.FindProperty(nameof(GranularTexture.Params.modMatrix));

        static void Refresh(Label label, SerializedProperty matrix, int sourceId)
        {
            if (matrix == null)
            {
                label.text = "";
                return;
            }

            var names = new List<string>();
            for (var slot = 0; slot < ModMatrix.Slots; slot++)
            {
                var route = matrix.FindPropertyRelative("slot" + slot);
                if (route == null) continue;

                // The stored source and target are id + 1, so a route that was never set reads as -1 and matches nothing.
                if (route.FindPropertyRelative(nameof(ModRoute.source)).intValue - 1 != sourceId) continue;
                var target = TargetNamed(route.FindPropertyRelative(nameof(ModRoute.target)).intValue - 1);
                if (target == null) continue;

                var depth = route.FindPropertyRelative(nameof(ModRoute.depth)).floatValue;
                names.Add($"{target}  ({depth * 100f:+0;-0;0}%)");
            }

            label.text = names.Count == 0 ? "Routes to: none" : "Routes to: " + string.Join(", ", names);
        }

        // The name of the target with this id, or null when no node publishes it.
        static string TargetNamed(int id) => ModLabels.Target(id);
    }
}
