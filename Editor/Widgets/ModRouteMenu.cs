using System;
using System.Linq;
using Dffrnt.AudioKore.Dsp;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // A dropdown checklist under a modulation source's card: one tick per target, so the source can move several targets.
    // Ticking a target puts a route for this source in the first empty matrix slot, and unticking clears that slot.
    // The routes live in the library's matrix (the top-level field "modMatrix"), the same place ModRouteLabel reads.
    public static class ModRouteMenu
    {
        // A route made by ticking a target starts at this depth. The matrix editor can change it afterwards.
        const float k_DefaultDepth = 0.5f;

        // The menu for the source at 'sourceId', or null when the card has no library matrix (the blend view).
        public static ToolbarMenu Create(SerializedProperty source, int sourceId)
        {
            var so = source.serializedObject;
            if (so.FindProperty(nameof(GranularTexture.Params.modMatrix)) == null) return null;

            var menu = new ToolbarMenu { text = "Routes", tooltip = "Tick the targets this source moves", style = { marginTop = 2f, alignSelf = Align.FlexStart } };
            foreach (var endpoint in ByName(ModCatalog.Shared.Targets))
            {
                var targetId = endpoint.id;
                menu.menu.AppendAction(
                    ModLabels.Target(targetId) ?? "Target " + targetId,
                    _ => Toggle(so, sourceId, targetId),
                    _ => SlotOf(so.FindProperty(nameof(GranularTexture.Params.modMatrix)), sourceId, targetId) >= 0 ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            }

            // The button shows how many targets this source moves.
            menu.text = CountText(so, sourceId);
            menu.TrackSerializedObjectValue(so, _ => menu.text = CountText(so, sourceId));
            return menu;
        }

        // The targets are listed in alphabetical order of their names.
        static System.Collections.Generic.List<ModEndpoint> ByName(System.Collections.Generic.IReadOnlyList<ModEndpoint> endpoints) =>
            endpoints.OrderBy(endpoint => ModLabels.Target(endpoint.id) ?? "", StringComparer.CurrentCulture).ToList();

        static string CountText(SerializedObject so, int sourceId)
        {
            var matrix = so.FindProperty(nameof(GranularTexture.Params.modMatrix));
            var count = 0;
            for (var slot = 0; slot < ModMatrix.Slots; slot++)
                if (IsRoute(Route(matrix, slot), sourceId)) count++;
            return $"Routes ({count})";
        }

        // Ticks or unticks one target for the source, with the matrix written through its serialized object.
        static void Toggle(SerializedObject so, int sourceId, int targetId)
        {
            so.Update();
            var matrix = so.FindProperty(nameof(GranularTexture.Params.modMatrix));
            var slot = SlotOf(matrix, sourceId, targetId);
            if (slot >= 0)
            {
                var route = Route(matrix, slot);
                route.FindPropertyRelative(nameof(ModRoute.source)).intValue = 0;
                route.FindPropertyRelative(nameof(ModRoute.target)).intValue = 0;
                route.FindPropertyRelative(nameof(ModRoute.depth)).floatValue = 0f;
            }
            else
            {
                var empty = EmptySlot(matrix);
                if (empty < 0) return; // every slot is in use

                var route = Route(matrix, empty);
                route.FindPropertyRelative(nameof(ModRoute.source)).intValue = sourceId + 1;
                route.FindPropertyRelative(nameof(ModRoute.target)).intValue = targetId + 1;
                route.FindPropertyRelative(nameof(ModRoute.depth)).floatValue = k_DefaultDepth;
            }
            so.ApplyModifiedProperties();
        }

        // The slot holding the route from this source to this target, or -1 when there is none.
        static int SlotOf(SerializedProperty matrix, int sourceId, int targetId)
        {
            for (var slot = 0; slot < ModMatrix.Slots; slot++)
            {
                var route = Route(matrix, slot);
                if (IsRoute(route, sourceId) && route.FindPropertyRelative(nameof(ModRoute.target)).intValue - 1 == targetId) return slot;
            }
            return -1;
        }

        // The first slot with no source in it, or -1 when every slot is in use.
        static int EmptySlot(SerializedProperty matrix)
        {
            for (var slot = 0; slot < ModMatrix.Slots; slot++)
                if (Route(matrix, slot).FindPropertyRelative(nameof(ModRoute.source)).intValue <= 0) return slot;
            return -1;
        }

        // The stored source is id + 1, so an empty slot (0) matches no source.
        static bool IsRoute(SerializedProperty route, int sourceId) => route.FindPropertyRelative(nameof(ModRoute.source)).intValue - 1 == sourceId;

        static SerializedProperty Route(SerializedProperty matrix, int slot) => matrix.FindPropertyRelative("slot" + slot);
    }
}
