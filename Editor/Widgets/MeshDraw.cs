using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // Writes solid-colour shapes straight into a UI Toolkit mesh, rather than through
    // Painter2D (which tessellates and allocates on every repaint). Each shape comes as
    // a Count/writer pair: sum the counts, Allocate once, then write.
    //
    // Vendored from com.dffrnt.widgets to keep AudioKore self-contained.
    public static class MeshDraw
    {
        public const int CornerSegments = 8;

        static readonly float k_Z = Vertex.nearZ;

        public static void RectCounts(out int vertices, out int indices)
        {
            vertices = 4;
            indices = 6;
        }

        public static void Rect(MeshWriteData mesh, ref ushort baseVertex, Rect rect, Color32 colour)
        {
            var start = baseVertex;

            Point(mesh, rect.xMin, rect.yMin, colour);
            Point(mesh, rect.xMax, rect.yMin, colour);
            Point(mesh, rect.xMax, rect.yMax, colour);
            Point(mesh, rect.xMin, rect.yMax, colour);

            mesh.SetNextIndex((ushort)(start + 0));
            mesh.SetNextIndex((ushort)(start + 1));
            mesh.SetNextIndex((ushort)(start + 2));
            mesh.SetNextIndex((ushort)(start + 0));
            mesh.SetNextIndex((ushort)(start + 2));
            mesh.SetNextIndex((ushort)(start + 3));

            baseVertex = (ushort)(start + 4);
        }

        public static void RoundedRectCounts(out int vertices, out int indices)
        {
            var ring = 4 * (CornerSegments + 1);
            vertices = ring + 1;
            indices = ring * 3;
        }

        public static void RoundedRect(MeshWriteData mesh, ref ushort baseVertex, Rect rect, float radius, Color32 colour)
        {
            var r = Mathf.Max(0f, Mathf.Min(radius, Mathf.Min(rect.width, rect.height) * 0.5f));

            var centre = baseVertex;
            Point(mesh, rect.center.x, rect.center.y, colour);

            var ringStart = (ushort)(centre + 1);
            var written = EmitOutlineRing(mesh, rect, r, colour);

            for (var i = 0; i < written; i++)
            {
                var current = (ushort)(ringStart + i);
                var next = (ushort)(ringStart + (i + 1) % written);

                mesh.SetNextIndex(centre);
                mesh.SetNextIndex(current);
                mesh.SetNextIndex(next);
            }

            baseVertex = (ushort)(ringStart + written);
        }

        public static void RoundedRectOutlineCounts(out int vertices, out int indices)
        {
            var ring = 4 * (CornerSegments + 1);
            vertices = ring * 2;
            indices = ring * 6;
        }

        public static void RoundedRectOutline(MeshWriteData mesh, ref ushort baseVertex, Rect rect, float radius, float width, Color32 colour)
        {
            var w = Mathf.Max(0f, width);
            var r = Mathf.Max(0f, Mathf.Min(radius, Mathf.Min(rect.width, rect.height) * 0.5f));

            var inner = UnityEngine.Rect.MinMaxRect(rect.xMin + w, rect.yMin + w, rect.xMax - w, rect.yMax - w);
            var innerRadius = Mathf.Max(0f, r - w);

            var outerStart = baseVertex;
            var outerCount = EmitOutlineRing(mesh, rect, r, colour);

            var innerStart = (ushort)(outerStart + outerCount);
            var innerCount = EmitOutlineRing(mesh, inner, innerRadius, colour);

            for (var i = 0; i < outerCount; i++)
            {
                var oCurrent = (ushort)(outerStart + i);
                var oNext = (ushort)(outerStart + (i + 1) % outerCount);
                var iCurrent = (ushort)(innerStart + i);
                var iNext = (ushort)(innerStart + (i + 1) % innerCount);

                mesh.SetNextIndex(oCurrent);
                mesh.SetNextIndex(oNext);
                mesh.SetNextIndex(iNext);

                mesh.SetNextIndex(oCurrent);
                mesh.SetNextIndex(iNext);
                mesh.SetNextIndex(iCurrent);
            }

            baseVertex = (ushort)(innerStart + innerCount);
        }

        static int EmitOutlineRing(MeshWriteData mesh, Rect rect, float radius, Color32 colour)
        {
            var left = rect.xMin;
            var right = rect.xMax;
            var top = rect.yMin;
            var bottom = rect.yMax;

            var count = 0;
            count += EmitArc(mesh, new Vector2(left + radius, top + radius), radius, 180f, 270f, colour);
            count += EmitArc(mesh, new Vector2(right - radius, top + radius), radius, 270f, 360f, colour);
            count += EmitArc(mesh, new Vector2(right - radius, bottom - radius), radius, 0f, 90f, colour);
            count += EmitArc(mesh, new Vector2(left + radius, bottom - radius), radius, 90f, 180f, colour);

            return count;
        }

        static int EmitArc(MeshWriteData mesh, Vector2 centre, float radius, float fromDegrees, float toDegrees, Color32 colour)
        {
            var from = fromDegrees * Mathf.Deg2Rad;
            var to = toDegrees * Mathf.Deg2Rad;

            for (var s = 0; s <= CornerSegments; s++)
            {
                var angle = Mathf.Lerp(from, to, s / (float)CornerSegments);
                Point(mesh, centre.x + Mathf.Cos(angle) * radius, centre.y + Mathf.Sin(angle) * radius, colour);
            }

            return CornerSegments + 1;
        }

        static void Point(MeshWriteData mesh, float x, float y, Color32 colour) =>
            mesh.SetNextVertex(new Vertex { position = new Vector3(x, y, k_Z), tint = colour });
    }
}
