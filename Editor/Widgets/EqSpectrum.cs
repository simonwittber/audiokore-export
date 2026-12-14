using Dffrnt.AudioKore.Dsp;
using Dffrnt.AudioKore.Generation;
using Unity.Collections;
using UnityEngine;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    // Feeds an EqCurve's spectrum background: the picked driver's capture ring -> the last
    // FftSize samples (stereo averaged to mono) -> Hann window -> FFT -> SpectrumPoints levels
    // in dBFS, one per point of the curve's own log-frequency axis (20 Hz .. 20 kHz). The window's
    // mean is removed before the FFT (DC blocking: a DC offset never shows as phantom low-end
    // content), and the DC bin itself is never displayed — the spectrum starts at the first real
    // bin, so the lowest frequencies are exactly as resolved as the FFT allows. Rises show
    // at once; falls glide down k_FallDbPerPoll per poll, so the fill reads as a trace rather
    // than flickering. The drawer schedules Poll at ~30 fps; nothing here draws — the levels ride
    // behind EqCurve's response curve.
    public sealed class EqSpectrum
    {
        const int k_FftSize = 2048;
        const float k_FallDbPerPoll = 3f; // how fast the fill falls between polls (~90 dB/s at 30 fps)
        const float k_FloorDb = EqCurve.SpectrumMinDb;

        // The analysis window's Hann coefficients, once.
        static readonly float[] k_Hann = MakeHann();

        readonly EqCurve m_Curve;
        readonly float[] m_LevelsDb = new float[EqCurve.SpectrumPoints];
        readonly float[] m_Window = new float[k_FftSize];
        float m_SampleRate = 48000f;
        bool m_Silenced = true;

        public EqSpectrum(EqCurve curve)
        {
            m_Curve = curve;
            for (var i = 0; i < m_LevelsDb.Length; i++) m_LevelsDb[i] = k_FloorDb;
        }

        // One poll. Cheap early-out once the curve has left its panel (the window closed), so a
        // stale schedule costs nothing.
        public void Poll()
        {
            if (m_Curve == null || m_Curve.panel == null) return;

            var driver = InstrumentWindow.PickedDriver as SpaceInstrumentDriver;
            var ring = driver != null ? driver.CaptureRing : default;
            var head = driver != null ? driver.CaptureHead : default;
            if (driver == null || !driver.IsMetering || !ring.IsCreated || head.frames <= 0 || head.ring <= 0)
            {
                Silence();
                return;
            }

            m_SampleRate = Mathf.Max(8000f, driver.OutputSampleRate);
            ComputeLevels(ring, head);
            m_Curve.SetSpectrum(m_LevelsDb);
            m_Silenced = false;
        }

        // Drops every level to the floor (nothing is playing, or no driver is picked).
        void Silence()
        {
            if (m_Silenced) return;
            m_Silenced = true;
            for (var i = 0; i < m_LevelsDb.Length; i++) m_LevelsDb[i] = k_FloorDb;
            m_Curve.SetSpectrum(m_LevelsDb);
        }

        static float[] MakeHann()
        {
            var w = new float[k_FftSize];
            for (var i = 0; i < k_FftSize; i++)
                w[i] = 0.5f * (1f - Mathf.Cos(2f * Mathf.PI * i / k_FftSize));
            return w;
        }

        // The window -> the curve's SpectrumPoints levels (dBFS, smoothed). Point p covers the FFT
        // bins between the previous point's frequency and its own, so every point owns a slice of
        // the spectrum and no bin is missed; at the low end several points share a bin (a flat
        // stretch, which is honest — the resolution isn't there).
        void ComputeLevels(NativeArray<float> ring, CaptureHead head)
        {
            // The last k_FftSize captured frames, oldest first, stereo averaged; before the ring has
            // filled a window the front is silent, so the trace grows in from the right.
            var n = Mathf.Min(k_FftSize, (int)head.frames);
            var pad = k_FftSize - n;
            for (var j = 0; j < pad; j++) m_Window[j] = 0f;
            for (var j = 0; j < n; j++)
            {
                var w = (int)(((head.write - n + j) % head.ring + head.ring) % head.ring);
                m_Window[pad + j] = (ring[w] + ring[head.ring + w]) * 0.5f;
            }

            // DC blocking: the window's mean comes out before the FFT, so a DC offset in the
            // captured audio never shows up as phantom low-end content (and never leaks into
            // the first real bin through the window's DC response). The zero padding stays silent.
            var mean = 0f;
            for (var j = pad; j < k_FftSize; j++) mean += m_Window[j];
            mean /= Mathf.Max(1, n);
            for (var j = pad; j < k_FftSize; j++) m_Window[j] -= mean;

            var real = new NativeArray<float>(k_FftSize, Allocator.Temp);
            var imag = new NativeArray<float>(k_FftSize, Allocator.Temp);
            try
            {
                for (var i = 0; i < k_FftSize; i++) real[i] = m_Window[i] * k_Hann[i];
                Fft.Transform(real, imag, false);

                var half = k_FftSize / 2;
                var binHz = m_SampleRate / (float)k_FftSize;
                for (var p = 0; p < m_LevelsDb.Length; p++)
                {
                    var kHi = Mathf.Clamp(Mathf.CeilToInt(m_Curve.SpectrumPointHz(p) / binHz), 1, half);
                    // The DC bin (bin 0) never feeds the display: a spectrum starts at the first
                    // real bin. A point whose slice would be empty (its frequency sits below the
                    // first bin) reads the floor — the resolution simply isn't there.
                    var kLo = p == 0
                        ? 1
                        : Mathf.Clamp(Mathf.FloorToInt(m_Curve.SpectrumPointHz(p - 1) / binHz), 1, kHi);

                    var peakSq = 0f;
                    for (var k = kLo; k < kHi; k++)
                    {
                        var re = real[k];
                        var im = imag[k];
                        var magSq = re * re + im * im;
                        if (magSq > peakSq) peakSq = magSq;
                    }

                    // A full-scale sine at a bin centre reads 0 dBFS (its Hann-windowed peak is
                    // N/4); the floor hides the noise between polls.
                    var db = peakSq <= 0f
                        ? k_FloorDb
                        : Mathf.Max(k_FloorDb, 20f * Mathf.Log10(Mathf.Sqrt(peakSq) * 4f / k_FftSize));
                    m_LevelsDb[p] = db >= m_LevelsDb[p] ? db : Mathf.Max(db, m_LevelsDb[p] - k_FallDbPerPoll);
                }
            }
            finally
            {
                real.Dispose();
                imag.Dispose();
            }
        }
    }
}