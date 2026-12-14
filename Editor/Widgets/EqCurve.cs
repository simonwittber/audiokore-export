using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    public enum EqCurveBandType
    {
        Off = 0,
        Bell = 1,
        LowShelf = 2,
        HighShelf = 3
    }

    [Serializable]
    public struct EqCurveBand
    {
        public EqCurveBandType type;
        public float frequencyHz;
        public float gainDb;
        public float q;

        public EqCurveBand(EqCurveBandType type, float frequencyHz, float gainDb, float q)
        {
            this.type = type;
            this.frequencyHz = frequencyHz;
            this.gainDb = gainDb;
            this.q = q;
        }
    }

    public class EqCurve : VisualElement
    {
        public const int BandCount = 4;
        public const float DefaultHeight = 160f;

        const float k_HandleRadius = 6f;
        const float k_GrabRadius = 12f;
        const int k_CurveResolution = 160;

        readonly EqCurveBand[] m_Bands = new EqCurveBand[BandCount];
        readonly Vector2[] m_HandlePixels = new Vector2[BandCount];

        // Optional read-only overlays (never edited by dragging): the live EQ curve and a frequency spectrum.
        readonly EqCurveBand[] m_LiveBands = new EqCurveBand[BandCount];
        bool m_HasLive;
        readonly float[] m_Spectrum = new float[k_CurveResolution + 1];
        bool m_HasSpectrum;

        // Spectrum levels are drawn on their own scale, bottom (SpectrumMinDb) to top (0 dBFS).
        public const float SpectrumMinDb = -90f;
        public const int SpectrumPoints = k_CurveResolution + 1;

        int m_Dragging = -1;
        int m_Hovered = -1;

        float m_MinHz = 20f;
        float m_MaxHz = 20000f;
        float m_MinDb = -18f;
        float m_MaxDb = 18f;
        float m_SampleRate = 48000f;

        public event Action<EqCurveBand[]> changed;

        public WidgetPalette Palette { get; set; } = WidgetPalette.Default;

        // Frequency labels are child Labels (the painter has no text API), parked at the
        // grid lines and above each handle. They never take pointer events, so dragging
        // a handle still works with a label over it. Text and positions are applied only
        // from geometry and pointer callbacks: UI Toolkit forbids mutating the tree while
        // rendering, so Draw must never touch them.
        static readonly string[] s_BandNames = { "low", "lowMid", "highMid", "high" };
        static readonly float[] s_TicksHz = new[] { 100f, 1000f, 10000f };
        Label m_Caption;
        readonly Label[] m_TickLabels = new Label[s_TicksHz.Length];
        readonly Label[] m_BandLabels = new Label[BandCount];

        public float MinHz
        {
            get => m_MinHz;
            set { m_MinHz = Mathf.Max(1f, value); RefreshLabels(); MarkDirtyRepaint(); }
        }

        public float MaxHz
        {
            get => m_MaxHz;
            set { m_MaxHz = Mathf.Max(m_MinHz + 1f, value); RefreshLabels(); MarkDirtyRepaint(); }
        }

        public float MinDb
        {
            get => m_MinDb;
            set { m_MinDb = value; RefreshLabels(); MarkDirtyRepaint(); }
        }

        public float MaxDb
        {
            get => m_MaxDb;
            set { m_MaxDb = value; RefreshLabels(); MarkDirtyRepaint(); }
        }

        public float QWheelStep { get; set; } = 1.15f;

        public EqCurveBand[] Value
        {
            get
            {
                var copy = new EqCurveBand[BandCount];
                Array.Copy(m_Bands, copy, BandCount);
                return copy;
            }
        }

        public EqCurve()
        {
            style.height = DefaultHeight;
            style.minHeight = DefaultHeight;
            style.flexGrow = 1f;

            m_Bands[0] = new EqCurveBand(EqCurveBandType.LowShelf, 120f, 0f, 0.7f);
            m_Bands[1] = new EqCurveBand(EqCurveBandType.Bell, 400f, 0f, 0.7f);
            m_Bands[2] = new EqCurveBand(EqCurveBandType.Bell, 2500f, 0f, 0.7f);
            m_Bands[3] = new EqCurveBand(EqCurveBandType.HighShelf, 8000f, 0f, 0.7f);

            m_Caption = new Label("Hz") { style = { position = UnityEngine.UIElements.Position.Absolute, display = DisplayStyle.None } };
            this.Add(m_Caption);
            for (var i = 0; i < s_TicksHz.Length; i++)
            {
                m_TickLabels[i] = new Label(HzLabel(s_TicksHz[i])) { style = { position = UnityEngine.UIElements.Position.Absolute, display = DisplayStyle.None } };
                this.Add(m_TickLabels[i]);
            }
            for (var i = 0; i < BandCount; i++)
            {
                m_BandLabels[i] = new Label { style = { position = UnityEngine.UIElements.Position.Absolute, fontSize = 10f, display = DisplayStyle.None } };
                this.Add(m_BandLabels[i]);
            }

            generateVisualContent += Draw;

            RegisterCallback<GeometryChangedEvent>(_ => RefreshLabels());
            RegisterCallback<PointerDownEvent>(OnPointerDown);
            RegisterCallback<PointerMoveEvent>(OnPointerMove);
            RegisterCallback<PointerUpEvent>(OnPointerUp);
            RegisterCallback<WheelEvent>(OnWheel);
            RegisterCallback<PointerLeaveEvent>(_ => { m_Hovered = -1; MarkDirtyRepaint(); });
        }

        public void SetValue(EqCurveBand[] bands)
        {
            Assign(bands);
            RefreshLabels();
            MarkDirtyRepaint();
            changed?.Invoke(Value);
        }

        public void SetValueWithoutNotify(EqCurveBand[] bands)
        {
            Assign(bands);
            RefreshLabels();
            MarkDirtyRepaint();
        }

        // Shows (or with null, hides) a read-only line for the EQ as it currently sounds.
        public void SetLiveBands(EqCurveBand[] bands)
        {
            m_HasLive = bands != null;
            if (m_HasLive)
                for (var i = 0; i < BandCount && i < bands.Length; i++) m_LiveBands[i] = bands[i];
            MarkDirtyRepaint();
        }

        // Shows (or with null, hides) a spectrum fill: SpectrumPoints levels in dBFS, evenly spaced across the log-frequency axis.
        public void SetSpectrum(float[] levelsDb)
        {
            m_HasSpectrum = levelsDb != null;
            if (m_HasSpectrum)
                for (var i = 0; i < m_Spectrum.Length && i < levelsDb.Length; i++) m_Spectrum[i] = levelsDb[i];
            MarkDirtyRepaint();
        }

        // The frequency at spectrum point i (0..SpectrumPoints-1), on the same log axis the curve uses.
        public float SpectrumPointHz(int i) => XToHz(i / (float)k_CurveResolution);

        public void CopyTo(EqCurveBand[] destination)
        {
            if (destination == null) return;

            var count = Mathf.Min(destination.Length, BandCount);
            Array.Copy(m_Bands, destination, count);
        }

        public EqCurveBand BandAt(int index) =>
            index >= 0 && index < BandCount ? m_Bands[index] : default;

        public void SetSampleRate(float sampleRate)
        {
            m_SampleRate = Mathf.Max(8000f, sampleRate);
            MarkDirtyRepaint();
        }

        void Assign(EqCurveBand[] bands)
        {
            var count = Mathf.Min(bands?.Length ?? 0, BandCount);
            for (var i = 0; i < count; i++) m_Bands[i] = bands[i];
        }

        void OnPointerDown(PointerDownEvent evt)
        {
            if (evt.button != 0) return;

            var index = HandleAt(evt.localPosition);
            if (index < 0) return;

            m_Dragging = index;
            this.CapturePointer(evt.pointerId);
            Drag(evt.localPosition);
            evt.StopPropagation();
        }

        void OnPointerMove(PointerMoveEvent evt)
        {
            if (m_Dragging >= 0)
            {
                Drag(evt.localPosition);
                return;
            }

            var hovered = HandleAt(evt.localPosition);
            if (hovered != m_Hovered)
            {
                m_Hovered = hovered;
                MarkDirtyRepaint();
            }
        }

        void OnPointerUp(PointerUpEvent evt)
        {
            if (m_Dragging < 0) return;

            m_Dragging = -1;
            this.ReleasePointer(evt.pointerId);
            evt.StopPropagation();
        }

        void OnWheel(WheelEvent evt)
        {
            var index = m_Dragging >= 0 ? m_Dragging : HandleAt(evt.localMousePosition);
            if (index < 0) return;

            ref var band = ref m_Bands[index];

            var factor = evt.delta.y < 0f ? QWheelStep : 1f / QWheelStep;
            band.q = Mathf.Clamp(band.q * factor, 0.05f, 12f);

            MarkDirtyRepaint();
            changed?.Invoke(Value);
            evt.StopPropagation();
        }

        void Drag(Vector2 local)
        {
            var plot = Plot();
            if (plot.width <= 0f || plot.height <= 0f) return;

            ref var band = ref m_Bands[m_Dragging];

            var x = Mathf.Clamp01((local.x - plot.xMin) / plot.width);
            var y = Mathf.Clamp01((local.y - plot.yMin) / plot.height);

            band.frequencyHz = XToHz(x);
            band.gainDb = Mathf.Lerp(m_MaxDb, m_MinDb, y);

            if (band.type == EqCurveBandType.Off && Mathf.Abs(band.gainDb) > 1e-3f)
                band.type = DefaultTypeFor(m_Dragging);

            MarkDirtyRepaint();
            changed?.Invoke(Value);
            RefreshLabels();
        }

        int HandleAt(Vector2 local)
        {
            var best = -1;
            var bestDistance = k_GrabRadius * k_GrabRadius;

            for (var i = 0; i < BandCount; i++)
            {
                var d = (m_HandlePixels[i] - local).sqrMagnitude;
                if (d <= bestDistance)
                {
                    bestDistance = d;
                    best = i;
                }
            }

            return best;
        }

        static EqCurveBandType DefaultTypeFor(int index) => index switch
        {
            0 => EqCurveBandType.LowShelf,
            3 => EqCurveBandType.HighShelf,
            _ => EqCurveBandType.Bell
        };

        Rect Plot()
        {
            var rect = contentRect;
            const float pad = 8f;
            return new Rect(pad, pad, Mathf.Max(0f, rect.width - pad * 2f), Mathf.Max(0f, rect.height - pad * 2f));
        }

        float HzToX(float hz)
        {
            var lo = Mathf.Log10(m_MinHz);
            var hi = Mathf.Log10(m_MaxHz);
            return Mathf.Clamp01((Mathf.Log10(Mathf.Clamp(hz, m_MinHz, m_MaxHz)) - lo) / (hi - lo));
        }

        float XToHz(float x)
        {
            var lo = Mathf.Log10(m_MinHz);
            var hi = Mathf.Log10(m_MaxHz);
            return Mathf.Pow(10f, Mathf.Lerp(lo, hi, Mathf.Clamp01(x)));
        }

        float DbToY01(float db) => Mathf.Clamp01((m_MaxDb - db) / (m_MaxDb - m_MinDb));

        float ResponseDb(EqCurveBand[] bands, float hz)
        {
            var total = 0f;
            for (var i = 0; i < BandCount; i++)
                total += BandResponseDb(bands[i], hz);

            return total;
        }

        float BandResponseDb(in EqCurveBand band, float hz)
        {
            if (band.type == EqCurveBandType.Off || Mathf.Abs(band.gainDb) <= 1e-3f) return 0f;

            var rate = Mathf.Max(1f, m_SampleRate);
            var frequency = Mathf.Clamp(band.frequencyHz, 10f, rate * 0.45f);
            var q = Mathf.Max(0.05f, band.q);
            var a = Mathf.Pow(10f, band.gainDb / 40f);

            var w0 = 2f * Mathf.PI * frequency / rate;
            var cos = Mathf.Cos(w0);
            var sin = Mathf.Sin(w0);
            var alpha = sin / (2f * q);

            float b0, b1, b2, a0, a1, a2;

            if (band.type == EqCurveBandType.Bell)
            {
                b0 = 1f + alpha * a;
                b1 = -2f * cos;
                b2 = 1f - alpha * a;
                a0 = 1f + alpha / a;
                a1 = -2f * cos;
                a2 = 1f - alpha / a;
            }
            else
            {
                var root = 2f * Mathf.Sqrt(a) * alpha;

                if (band.type == EqCurveBandType.LowShelf)
                {
                    b0 = a * ((a + 1f) - (a - 1f) * cos + root);
                    b1 = 2f * a * ((a - 1f) - (a + 1f) * cos);
                    b2 = a * ((a + 1f) - (a - 1f) * cos - root);
                    a0 = (a + 1f) + (a - 1f) * cos + root;
                    a1 = -2f * ((a - 1f) + (a + 1f) * cos);
                    a2 = (a + 1f) + (a - 1f) * cos - root;
                }
                else
                {
                    b0 = a * ((a + 1f) + (a - 1f) * cos + root);
                    b1 = -2f * a * ((a - 1f) + (a + 1f) * cos);
                    b2 = a * ((a + 1f) + (a - 1f) * cos - root);
                    a0 = (a + 1f) - (a - 1f) * cos + root;
                    a1 = 2f * ((a - 1f) - (a + 1f) * cos);
                    a2 = (a + 1f) - (a - 1f) * cos - root;
                }
            }

            var inverse = 1f / a0;
            b0 *= inverse;
            b1 *= inverse;
            b2 *= inverse;
            a1 *= inverse;
            a2 *= inverse;

            var w = 2f * Mathf.PI * Mathf.Clamp(hz, 1f, rate * 0.5f) / rate;
            var cosW = Mathf.Cos(w);
            var sinW = Mathf.Sin(w);
            var cos2W = Mathf.Cos(2f * w);
            var sin2W = Mathf.Sin(2f * w);

            var numRe = b0 + b1 * cosW + b2 * cos2W;
            var numIm = -(b1 * sinW + b2 * sin2W);
            var denRe = 1f + a1 * cosW + a2 * cos2W;
            var denIm = -(a1 * sinW + a2 * sin2W);

            var numMagSq = numRe * numRe + numIm * numIm;
            var denMagSq = denRe * denRe + denIm * denIm;
            if (denMagSq <= 1e-20f) denMagSq = 1e-20f;

            var mag = Mathf.Sqrt(numMagSq / denMagSq);
            return 20f * Mathf.Log10(Mathf.Max(mag, 1e-6f));
        }

        void Draw(MeshGenerationContext context)
        {
            var rect = contentRect;
            if (rect.width <= 0f || rect.height <= 0f) return;

            var plot = Plot();
            if (plot.width <= 0f || plot.height <= 0f) return;

            var painter = context.painter2D;
            var palette = Palette;

            FillRect(painter, new Rect(0f, 0f, rect.width, rect.height), palette.background);

            DrawGrid(painter, plot, palette);
            if (m_HasSpectrum) DrawSpectrum(painter, plot, palette);
            DrawZeroLine(painter, plot, palette);
            if (m_HasLive) DrawResponse(painter, plot, m_LiveBands, palette.highlight, 1.5f);
            DrawResponse(painter, plot, m_Bands, palette.accent, 2f);
            DrawHandles(painter, plot, palette);
        }

        void DrawGrid(Painter2D painter, Rect plot, WidgetPalette palette)
        {
            painter.strokeColor = palette.line;
            painter.lineWidth = 1f;

            foreach (var hz in s_TicksHz)
            {
                if (hz < m_MinHz || hz > m_MaxHz) continue;

                var x = plot.xMin + HzToX(hz) * plot.width;
                painter.BeginPath();
                painter.MoveTo(new Vector2(x, plot.yMin));
                painter.LineTo(new Vector2(x, plot.yMax));
                painter.Stroke();
            }

            for (var db = m_MinDb; db <= m_MaxDb + 0.001f; db += 6f)
            {
                if (Mathf.Approximately(db, 0f)) continue;

                var y = plot.yMin + DbToY01(db) * plot.height;
                painter.BeginPath();
                painter.MoveTo(new Vector2(plot.xMin, y));
                painter.LineTo(new Vector2(plot.xMax, y));
                painter.Stroke();
            }
        }

        void DrawZeroLine(Painter2D painter, Rect plot, WidgetPalette palette)
        {
            var y = plot.yMin + DbToY01(0f) * plot.height;
            painter.strokeColor = palette.muted;
            painter.lineWidth = 1f;
            painter.BeginPath();
            painter.MoveTo(new Vector2(plot.xMin, y));
            painter.LineTo(new Vector2(plot.xMax, y));
            painter.Stroke();
        }

        // Filled spectrum from the bottom of the plot, on its own dBFS scale.
        void DrawSpectrum(Painter2D painter, Rect plot, WidgetPalette palette)
        {
            var fill = palette.muted;
            fill.a *= 0.45f;
            painter.fillColor = fill;
            painter.BeginPath();
            painter.MoveTo(new Vector2(plot.xMin, plot.yMax));
            for (var i = 0; i <= k_CurveResolution; i++)
            {
                var level = Mathf.Clamp01((m_Spectrum[i] - SpectrumMinDb) / -SpectrumMinDb);
                painter.LineTo(new Vector2(plot.xMin + i / (float)k_CurveResolution * plot.width, plot.yMax - level * plot.height));
            }
            painter.LineTo(new Vector2(plot.xMax, plot.yMax));
            painter.ClosePath();
            painter.Fill();
        }

        void DrawResponse(Painter2D painter, Rect plot, EqCurveBand[] bands, Color colour, float width)
        {
            painter.strokeColor = colour;
            painter.lineWidth = width;
            painter.BeginPath();

            for (var i = 0; i <= k_CurveResolution; i++)
            {
                var t = i / (float)k_CurveResolution;
                var hz = XToHz(t);
                var db = ResponseDb(bands, hz);

                var px = plot.xMin + t * plot.width;
                var py = plot.yMin + DbToY01(db) * plot.height;

                var point = new Vector2(px, py);
                if (i == 0) painter.MoveTo(point);
                else painter.LineTo(point);
            }

            painter.Stroke();
        }

        void DrawHandles(Painter2D painter, Rect plot, WidgetPalette palette)
        {
            for (var i = 0; i < BandCount; i++)
            {
                var band = m_Bands[i];

                var x = plot.xMin + HzToX(band.frequencyHz) * plot.width;
                var y = plot.yMin + DbToY01(band.type == EqCurveBandType.Off ? 0f : band.gainDb) * plot.height;
                m_HandlePixels[i] = new Vector2(x, y);

                var off = band.type == EqCurveBandType.Off;
                var active = i == m_Dragging || i == m_Hovered;

                var fill = off ? palette.muted : (active ? palette.highlight : palette.accent);

                painter.fillColor = fill;
                painter.BeginPath();
                painter.Arc(m_HandlePixels[i], active ? k_HandleRadius + 1.5f : k_HandleRadius, 0f, 360f);
                painter.Fill();

                painter.strokeColor = palette.background;
                painter.lineWidth = 1.5f;
                painter.BeginPath();
                painter.Arc(m_HandlePixels[i], active ? k_HandleRadius + 1.5f : k_HandleRadius, 0f, 360f);
                painter.Stroke();
            }
        }

        // Reposition/retarget the child Labels. Runs only outside the render pass: from the
        // geometry callback (first layout and resizes) and from drag/set-value entry points.
        void RefreshLabels()
        {
            var rect = contentRect;
            if (rect.width <= 0f || rect.height <= 0f) { HideLabels(); return; }

            var plot = Plot();
            if (plot.width <= 0f || plot.height <= 0f) { HideLabels(); return; }

            var palette = Palette;
            var top = plot.yMin + 1f;

            m_Caption.text = "Hz";
            m_Caption.style.display = DisplayStyle.Flex;
            m_Caption.style.fontSize = 10f;
            m_Caption.style.color = palette.muted;
            m_Caption.style.left = plot.xMax - 22f;
            m_Caption.style.top = top;

            for (var i = 0; i < s_TicksHz.Length; i++)
            {
                var label = m_TickLabels[i];
                var hz = s_TicksHz[i];
                if (hz < m_MinHz || hz > m_MaxHz) { label.style.display = DisplayStyle.None; continue; }

                var x = plot.xMin + HzToX(hz) * plot.width;
                label.text = HzLabel(hz);
                label.style.display = DisplayStyle.Flex;
                label.style.fontSize = 10f;
                label.style.color = palette.muted;
                label.style.left = Mathf.Max(plot.xMin, x - label.text.Length * 3f);
                label.style.top = top;
            }

            for (var i = 0; i < BandCount; i++)
            {
                var band = m_Bands[i];
                var label = m_BandLabels[i];

                var x = plot.xMin + HzToX(band.frequencyHz) * plot.width;
                var y = plot.yMin + DbToY01(band.type == EqCurveBandType.Off ? 0f : band.gainDb) * plot.height;

                label.text = HzLabel(band.frequencyHz);
                label.tooltip = s_BandNames[i] + ": " + label.text + " at " + ((int)Math.Round(band.gainDb)) + " dB";
                label.style.display = DisplayStyle.Flex;
                label.style.color = band.type == EqCurveBandType.Off ? palette.muted : palette.accent;
                label.style.left = Mathf.Clamp(x + 9f, plot.xMin, plot.xMax - label.text.Length * 5.5f);
                label.style.top = y - 15f < top ? y + 8f : y - 15f;
            }
        }

        void HideLabels()
        {
            m_Caption.style.display = DisplayStyle.None;
            foreach (var label in m_TickLabels) label.style.display = DisplayStyle.None;
            foreach (var label in m_BandLabels) label.style.display = DisplayStyle.None;
        }

        // Compact Hz readout: 120 Hz, 2.5 kHz, 10 kHz (no trailing .0).
        static string HzLabel(float hz)
        {
            if (hz < 1000f) return ((int)Math.Round(hz)) + " Hz";
            var k = hz / 1000f;
            if (k >= 100f) return ((int)Math.Round(k)) + " kHz";
            var t = (int)Math.Round(k * 10.0);
            var whole = t / 10;
            var frac = t % 10;
            return frac == 0 ? whole + " kHz" : whole + "." + frac + " kHz";
        }

        static void FillRect(Painter2D painter, Rect rect, Color colour)
        {
            painter.fillColor = colour;
            painter.BeginPath();
            painter.MoveTo(new Vector2(rect.xMin, rect.yMin));
            painter.LineTo(new Vector2(rect.xMax, rect.yMin));
            painter.LineTo(new Vector2(rect.xMax, rect.yMax));
            painter.LineTo(new Vector2(rect.xMin, rect.yMax));
            painter.ClosePath();
            painter.Fill();
        }
    }
}
