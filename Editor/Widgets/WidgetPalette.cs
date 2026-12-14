using UnityEditor;
using UnityEngine;

namespace Dffrnt.AudioKore.Editor.Widgets
{
        public struct WidgetPalette
        {
            public Color background;
            public Color line;
            public Color muted;
            public Color accent;
            public Color highlight;
            public Color text;
            public Color faded;

        public static WidgetPalette Default => EditorGUIUtility.isProSkin ? Dark : Light;

        public static WidgetPalette Dark => new WidgetPalette
        {
                background = new Color(0.16f, 0.16f, 0.17f),
                line = new Color(1f, 1f, 1f, 0.06f),
                muted = new Color(1f, 1f, 1f, 0.14f),
                accent = new Color(0.55f, 0.78f, 0.95f),
                highlight = new Color(1f, 0.85f, 0.40f, 0.85f),
                text = new Color(1f, 1f, 1f, 0.75f),
            faded = new Color(1f, 1f, 1f, 0.45f)
        };

        public static WidgetPalette Light => new WidgetPalette
        {
                background = new Color(0.82f, 0.82f, 0.84f),
                line = new Color(0f, 0f, 0f, 0.06f),
                muted = new Color(0f, 0f, 0f, 0.14f),
                accent = new Color(0.18f, 0.42f, 0.70f),
                highlight = new Color(0.80f, 0.50f, 0f, 0.85f),
                text = new Color(0f, 0f, 0f, 0.75f),
            faded = new Color(0f, 0f, 0f, 0.45f)
        };
    }

    public struct RingPalette
    {
        public Color outerFill;
        public Color innerFill;
        public Color sounding;
        public Color selected;
        public Color available;
        public Color edge;
        public Color marked;
        public Color scaleTint;
        public Color labelCircle;

        public static RingPalette Default => new RingPalette
        {
            outerFill = new Color(0.20f, 0.20f, 0.22f),
            innerFill = new Color(0.17f, 0.17f, 0.19f),
            sounding = new Color(0.95f, 0.75f, 0.25f),
            selected = new Color(0.42f, 0.34f, 0.55f),
            available = new Color(0.60f, 0.78f, 0.95f),
            edge = new Color(0.12f, 0.12f, 0.13f),
            marked = new Color(0.40f, 0.86f, 0.76f),
            scaleTint = new Color(0.24f, 0.34f, 0.30f),
            labelCircle = new Color(0.94f, 0.94f, 0.96f, 0.85f)
        };
    }
}
