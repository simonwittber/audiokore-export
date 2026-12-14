using System;
using System.Collections.Generic;
using System.Linq;
using Dffrnt.AudioKore.Dsp;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // Draws a ModMatrix as one row per route slot: the source it reads, the target it moves, and how far (the depth).
    // The source and target lists come from the modulation catalog, so every node that publishes one appears here.
    [CustomPropertyDrawer(typeof(ModMatrix.Params))]
    public class ModMatrixParamsDrawer : PropertyDrawer
    {
        const string k_None = "None";

        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var root = new VisualElement { style = { paddingTop = 4f, paddingBottom = 4f } };
            root.Add(new Label("Modulation matrix") { style = { unityFontStyleAndWeight = FontStyle.Bold } });

            // Rows are built once. External or undo changes flow back in through per-field
            // tracking (SetValueWithoutNotify), so a slider drag never rebuilds and loses its pointer.
            for (var slot = 0; slot < ModMatrix.Slots; slot++)
            {
                var route = property.FindPropertyRelative(SlotName(slot));
                if (route == null)
                {
                    root.Add(new Label("The routes cannot be shown.") { style = { unityFontStyleAndWeight = FontStyle.Italic } });
                    break;
                }
                root.Add(RouteRow(property, slot));
            }
            return root;
        }

        static string SlotName(int slot) => "slot" + slot;

        static VisualElement RouteRow(SerializedProperty property, int slot)
        {
            var catalog = ModCatalog.Shared;
            var route = property.FindPropertyRelative(SlotName(slot));
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, marginTop = 2f } };

            // The lists are sorted by name, so the popups read alphabetically. The stored ids still come from the catalog.
            var sources = ByName(catalog.Sources, ModLabels.Source);
            var targets = ByName(catalog.Targets, ModLabels.Target);

            // The stored source and target are id + 1, so a route that was never set reads as None.
            var sourceProp = route.FindPropertyRelative(nameof(ModRoute.source));
            var targetProp = route.FindPropertyRelative(nameof(ModRoute.target));
            var depthProp = route.FindPropertyRelative(nameof(ModRoute.depth));

            var source = new PopupField<string>(Choices(sources, ModLabels.Source), IndexOf(sources, sourceProp.intValue - 1));
            EqualColumn(source);
            source.RegisterValueChangedCallback(_ => Write(route, nameof(ModRoute.source), IdAt(sources, source.index) + 1));
            source.TrackPropertyValue(sourceProp, p => { var index = IndexOf(sources, p.intValue - 1); if (source.index != index) source.index = index; });
            row.Add(source);

            var target = new PopupField<string>(Choices(targets, ModLabels.Target), IndexOf(targets, targetProp.intValue - 1));
            EqualColumn(target);
            target.RegisterValueChangedCallback(_ => Write(route, nameof(ModRoute.target), IdAt(targets, target.index) + 1));
            target.TrackPropertyValue(targetProp, p => { var index = IndexOf(targets, p.intValue - 1); if (target.index != index) target.index = index; });
            row.Add(target);

            var depth = new Slider { lowValue = -1f, highValue = 1f, value = depthProp.floatValue };
            EqualColumn(depth);
            depth.RegisterValueChangedCallback(evt => WriteDepth(route, evt.newValue));
            depth.TrackPropertyValue(depthProp, p => depth.SetValueWithoutNotify(p.floatValue));
            row.Add(depth);

            return row;
        }

        // Every column takes an equal third of the row, whatever it holds, so the columns line up from row to row.
        static void EqualColumn(VisualElement column)
        {
            column.style.flexGrow = 1f;
            column.style.flexShrink = 1f;
            column.style.flexBasis = 0f;
            column.style.minWidth = 0f;
        }

        // The endpoints in alphabetical order of their names.
        static List<ModEndpoint> ByName(IReadOnlyList<ModEndpoint> endpoints, Func<int, string> nameOf) =>
            endpoints.OrderBy(endpoint => nameOf(endpoint.id) ?? "", StringComparer.CurrentCulture).ToList();

        // "None" first, then every endpoint in the order given.
        static List<string> Choices(IReadOnlyList<ModEndpoint> endpoints, Func<int, string> nameOf)
        {
            var choices = new List<string> { k_None };
            foreach (var endpoint in endpoints) choices.Add(nameOf(endpoint.id));
            return choices;
        }

        // The popup index of an id: 0 for None, otherwise the endpoint's place in the list plus one.
        static int IndexOf(IReadOnlyList<ModEndpoint> endpoints, int id)
        {
            for (var i = 0; i < endpoints.Count; i++)
            {
                if (endpoints[i].id == id) return i + 1;
            }
            return 0;
        }

        // The id for a popup index: the inverse of IndexOf. None gives ModMatrix.Empty.
        static int IdAt(IReadOnlyList<ModEndpoint> endpoints, int index)
        {
            return index <= 0 || index > endpoints.Count ? ModMatrix.Empty : endpoints[index - 1].id;
        }

        static int Read(SerializedProperty route, string field) => route.FindPropertyRelative(field).intValue;

        static void Write(SerializedProperty route, string field, int value)
        {
            route.serializedObject.Update();
            route.FindPropertyRelative(field).intValue = value;
            route.serializedObject.ApplyModifiedProperties();
        }

        static void WriteDepth(SerializedProperty route, float value)
        {
            route.serializedObject.Update();
            route.FindPropertyRelative(nameof(ModRoute.depth)).floatValue = value;
            route.serializedObject.ApplyModifiedProperties();
        }
    }
}
