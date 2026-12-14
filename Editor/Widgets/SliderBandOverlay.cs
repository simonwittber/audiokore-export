using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // A click-through overlay laid over a slider's track, showing modulation: a translucent band for the swing range and a
    // marker (or, for range sliders, a strip) for the live value. Positions are 0..1 of the slider's travel.
    // Attach with AttachTo once the slider has been built; it then follows the track's size automatically.
    public class SliderBandOverlay : VisualElement
    {
        const float k_Overhang = 5f; // how far the band reaches above and below the thin track

        bool m_HasBand;
        float m_BandLow, m_BandHigh;
        bool m_HasLive;
        float m_LiveLow, m_LiveHigh;

        // On a min/max slider the overlay sits above the range bar (not inside the track, which the bar covers) and spans the
        // widget's full height, following the track's horizontal position.
        VisualElement m_Track;

        public WidgetPalette Palette { get; set; } = WidgetPalette.Default;

        public SliderBandOverlay()
        {
            pickingMode = PickingMode.Ignore;
            style.position = Position.Absolute;
            style.left = 0f;
            style.right = 0f;
            style.top = -k_Overhang;
            style.bottom = -k_Overhang;
            generateVisualContent += Draw;
        }

        // Finds the slider track inside 'field' (a Slider or MinMaxSlider, possibly inside a PropertyField) and lays the
        // overlay over it. Returns false if the slider has not been built yet; call again later.
        public bool AttachTo(VisualElement field)
        {
            if (field == null) return false;
            if (field is HorizontalValueSlider) // a plain widget: the whole width is the track
            {
                field.Add(this);
                return true;
            }
            var tracker = UQueryExtensions.Q(field, className: "unity-base-slider__tracker");
            if (tracker != null)
            {
                tracker.style.overflow = Overflow.Visible;
                tracker.Add(this);
                return true;
            }

            tracker = UQueryExtensions.Q(field, className: "unity-min-max-slider__tracker");
            if (tracker == null || tracker.parent == null) return false;
            m_Track = tracker;
            style.top = 0f;
            style.bottom = 0f;
            style.right = StyleKeyword.Auto;
            tracker.parent.Add(this); // last child, so it draws above the range bar
            tracker.RegisterCallback<GeometryChangedEvent>(_ => FollowTrack());
            FollowTrack();
            return true;
        }

        void FollowTrack()
        {
            if (m_Track == null) return;
            var r = m_Track.layout;
            if (float.IsNaN(r.width)) return;
            style.left = r.x;
            style.width = r.width;
        }

        public void SetBand(bool show, float low, float high)
        {
            if (show == m_HasBand && Mathf.Approximately(low, m_BandLow) && Mathf.Approximately(high, m_BandHigh)) return;
            m_HasBand = show;
            m_BandLow = low;
            m_BandHigh = high;
            MarkDirtyRepaint();
        }

        // Live value: a single marker when low == high, a strip for a live range; show = false hides it.
        public void SetLive(bool show, float low, float high)
        {
            if (show == m_HasLive && Mathf.Approximately(low, m_LiveLow) && Mathf.Approximately(high, m_LiveHigh)) return;
            m_HasLive = show;
            m_LiveLow = low;
            m_LiveHigh = high;
            MarkDirtyRepaint();
        }

        void Draw(MeshGenerationContext context)
        {
            var rect = contentRect;
            if (rect.width <= 0f || rect.height <= 0f) return;
            var painter = context.painter2D;
            var palette = Palette;

            if (m_HasBand && m_BandHigh > m_BandLow)
            {
                var band = palette.accent;
                band.a = 0.3f;
                FillRect(painter, new Rect(m_BandLow * rect.width, 0f, (m_BandHigh - m_BandLow) * rect.width, rect.height), band);
            }

            if (m_HasLive)
            {
                var live = new Color(1f, 0.6f, 0.2f); // same orange as the performance cursor
                if (m_LiveHigh - m_LiveLow > 0.002f)
                {
                    // Live range: a light tint plus full-height lines at both ends, so it shows over a min/max slider's bar.
                    var tint = live;
                    tint.a = 0.2f;
                    FillRect(painter, new Rect(m_LiveLow * rect.width, 0f, (m_LiveHigh - m_LiveLow) * rect.width, rect.height), tint);
                    FillRect(painter, new Rect(m_LiveLow * rect.width - 1f, 0f, 2f, rect.height), live);
                    FillRect(painter, new Rect(m_LiveHigh * rect.width - 1f, 0f, 2f, rect.height), live);
                }
                else
                {
                    FillRect(painter, new Rect(m_LiveLow * rect.width - 1f, 0f, 2f, rect.height), live);
                }
            }
        }

        static void FillRect(Painter2D painter, Rect r, Color colour)
        {
            if (r.width <= 0f) return;
            painter.fillColor = colour;
            painter.BeginPath();
            painter.MoveTo(new Vector2(r.xMin, r.yMin));
            painter.LineTo(new Vector2(r.xMax, r.yMin));
            painter.LineTo(new Vector2(r.xMax, r.yMax));
            painter.LineTo(new Vector2(r.xMin, r.yMax));
            painter.ClosePath();
            painter.Fill();
        }
    }
}
