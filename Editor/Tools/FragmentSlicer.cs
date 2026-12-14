using System;
using Unity.Collections;
using Unity.Mathematics;
using Dffrnt.AudioKore.Generation;

namespace Dffrnt.AudioKore.Editor.Tools
{
    // Finds interesting moments in a long recording and cuts fixed-length fragments out of them.
    //
    // Interest is a weighted mix of five per-window features (2048-sample FFT window, 1024 hop):
    //   energy      - loudness (RMS)
    //   flux        - spectral flux: how fast the spectrum is rising (transients, "drops")
    //   centroid    - spectral centroid: timbre brightness shifts
    //   periodicity - how tonal the window is (YIN-style autocorrelation clarity)
    //   pitchChange - how far the dominant pitch moved from the previous window
    // Each feature is min-max normalised over the whole track and combined into a 0..1 salience
    // curve. Fragments are picked as the strongest local maxima of that curve, with a minimum
    // time separation and a feature-space diversity constraint, so the output is a collage
    // of distinct moments rather than several copies of the same one.
    public static class FragmentSlicer
    {
        public const int FftWindow = 2048;
        public const int Hop = 1024;

        public struct Settings
        {
            public int fragmentFrames;
            public int pickCount;
            public int minSeparationFrames;
            public float wEnergy;
            public float wFlux;
            public float wCentroid;
            public float wPeriodicity;
            public float wPitchChange;

            public static Settings Default => new Settings
            {
                fragmentFrames = 44100 / 2,
                pickCount = 8,
                minSeparationFrames = 44100,
                wEnergy = 1f,
                wFlux = 1f,
                wCentroid = 0.5f,
                wPeriodicity = 0.5f,
                wPitchChange = 0.5f
            };
        }

        public struct Pick
        {
            public int startFrame;
            public int endFrame;
            public float salience;
        }

        public struct Analysis
        {
            public int frames;
            public float[] salience;
            public float[] energy;
            public float[] flux;
            public float[] centroid;
            public float[] periodicity;
            public float[] pitchChange;
            public float[][] normalized; // the five features, each min-max scaled to 0..1
        }

        // Scans a mono buffer and returns the per-hop features plus the combined salience curve.
        // progress (if given) receives a value from 0 to 1.
        public static Analysis Analyse(float[] mono, int sampleRate, in Settings s, Action<float> progress = null)
        {
            var frames = mono?.Length ?? 0;
            var hops = frames >= FftWindow ? (frames - FftWindow) / Hop + 1 : 0;
            var a = new Analysis
            {
                frames = frames,
                salience = new float[hops],
                energy = new float[hops],
                flux = new float[hops],
                centroid = new float[hops],
                periodicity = new float[hops],
                pitchChange = new float[hops]
            };
            if (hops == 0) return a;

            var real = new NativeArray<float>(FftWindow, Allocator.Temp);
            var imaginary = new NativeArray<float>(FftWindow, Allocator.Temp);
            var binCount = FftWindow / 2;
            var mag = new float[binCount];
            var prevMag = new float[binCount];
            var hzPerBin = (double)sampleRate / FftWindow;
            var sub = new float[FftWindow / 4];
            var d = new float[FftWindow / 4];

            var min = new float[5];
            var max = new float[5];
            for (var f = 0; f < 5; f++) { min[f] = float.MaxValue; max[f] = -float.MaxValue; }

            var prevLag = -1;
            var feature = new float[5];
            for (var h = 0; h < hops; h++)
            {
                var start = h * Hop;

                var energy = 0f;
                for (var i = 0; i < FftWindow; i++)
                {
                    var sample = mono[start + i];
                    energy += sample * sample;
                }
                a.energy[h] = (float)System.Math.Sqrt(energy / FftWindow);

                for (var i = 0; i < FftWindow; i++)
                {
                    real[i] = mono[start + i];
                    imaginary[i] = 0f;
                }
                Fft.Transform(real, imaginary, false);

                var magSum = 0f;
                var centroidNum = 0f;
                var flux = 0f;
                for (var k = 0; k < binCount; k++)
                {
                    var m = math.sqrt(real[k] * real[k] + imaginary[k] * imaginary[k]);
                    mag[k] = m;
                    magSum += m;
                    centroidNum += m * (float)(k * hzPerBin);
                    flux += math.max(0f, m - prevMag[k]);
                    prevMag[k] = m;
                }
                a.flux[h] = flux;
                a.centroid[h] = magSum > 1e-8f ? centroidNum / magSum : 0f;

                Periodicity(mono, start, sampleRate, sub, d, out var clarity, out var lag);
                a.periodicity[h] = clarity;
                a.pitchChange[h] = prevLag >= 0 && lag >= 0
                    ? math.min(1f, math.abs(lag - prevLag) / 128f)
                    : 0f;
                prevLag = lag;

                feature[0] = a.energy[h];
                feature[1] = a.flux[h];
                feature[2] = a.centroid[h];
                feature[3] = a.periodicity[h];
                feature[4] = a.pitchChange[h];
                for (var f = 0; f < 5; f++)
                {
                    if (feature[f] < min[f]) min[f] = feature[f];
                    if (feature[f] > max[f]) max[f] = feature[f];
                }

                if (progress != null && (h & 127) == 0) progress(h / (float)hops);
            }

            // Min-max normalise each feature into 0..1, then combine by weight.
            var w = new float[5] { s.wEnergy, s.wFlux, s.wCentroid, s.wPeriodicity, s.wPitchChange };
            var wSum = 0f;
            for (var f = 0; f < 5; f++) wSum += w[f];
            if (wSum <= 0f) wSum = 1f;

            a.normalized = new float[5][];
            for (var f = 0; f < 5; f++)
            {
                var range = max[f] - min[f];
                a.normalized[f] = new float[hops];
                for (var h = 0; h < hops; h++)
                    a.normalized[f][h] = range > 1e-12f ? (new[] { a.energy[h], a.flux[h], a.centroid[h], a.periodicity[h], a.pitchChange[h] }[f] - min[f]) / range : 0.5f;
            }
            for (var h = 0; h < hops; h++)
            {
                var salience = 0f;
                for (var f = 0; f < 5; f++) salience += a.normalized[f][h] * w[f];
                a.salience[h] = salience / wSum;
            }

            real.Dispose();
            imaginary.Dispose();
            if (progress != null) progress(1f);
            return a;
        }

        // Picks the strongest salience peaks as fragment positions.
        // A candidate is a local maximum of the lightly-smoothed salience that sits above 0.1 on
        // the 0..1 salience scale. Candidates are taken in order of strength; one is accepted when it is at least
        // minSeparationFrames from every accepted peak in time AND further than 0.55 (Euclidean, over the
        // five normalised features) from every accepted peak in feature space, so similar-sounding
        // material is not picked twice.
        public static Pick[] PickFragments(in Analysis a, in Settings s)
        {
            var n = a.salience.Length;
            if (n < 6 || s.pickCount <= 0 || s.fragmentFrames <= 0) return System.Array.Empty<Pick>();

            var smooth = new float[n];
            for (var h = 0; h < n; h++)
            {
                var sum = 0f;
                var c = 0;
                for (var dH = -1; dH <= 1; dH++)
                {
                    var i = h + dH;
                    if (i >= 0 && i < n) { sum += a.salience[i]; c++; }
                }
                smooth[h] = sum / c;
            }

            var candidates = new System.Collections.Generic.List<(int hop, float value)>();
            for (var h = 1; h < n - 1; h++)
            {
                if (smooth[h] < 0.1f) continue;
                if (smooth[h] < smooth[h - 1] || smooth[h] <= smooth[h + 1]) continue;
                candidates.Add((h, smooth[h]));
            }
            candidates.Sort((x, y) => y.value.CompareTo(x.value));

            var minSep = math.max(0, s.minSeparationFrames);
            var accepted = new System.Collections.Generic.List<Pick>();
            var acceptedHops = new System.Collections.Generic.List<int>();
            var acceptedFeatures = new System.Collections.Generic.List<float[]>();

            foreach (var cand in candidates)
            {
                if (accepted.Count >= s.pickCount) break;

                var ok = true;
                for (var i = 0; i < accepted.Count; i++)
                {
                    if (math.abs(cand.hop - acceptedHops[i]) * Hop < minSep) { ok = false; break; }
                    if (FeatureDistance(Feature(a, cand.hop), acceptedFeatures[i]) <= 0.55f) { ok = false; break; }
                }
                if (!ok) continue;

                var peakFrame = cand.hop * Hop;
                var start = math.clamp(peakFrame - s.fragmentFrames / 2, 0, math.max(0, a.frames - s.fragmentFrames));
                accepted.Add(new Pick { startFrame = start, endFrame = start + s.fragmentFrames, salience = cand.value });
                acceptedHops.Add(cand.hop);
                acceptedFeatures.Add(Feature(a, cand.hop));
            }

            accepted.Sort((x, y) => x.startFrame.CompareTo(y.startFrame));
            return accepted.ToArray();
        }

        static float[] Feature(in Analysis a, int hop) =>
            new[] { a.normalized[0][hop], a.normalized[1][hop], a.normalized[2][hop], a.normalized[3][hop], a.normalized[4][hop] };

        static float FeatureDistance(float[] x, float[] y)
        {
            var sum = 0f;
            for (var i = 0; i < x.Length; i++)
            {
                var d = x[i] - y[i];
                sum += d * d;
            }
            return (float)System.Math.Sqrt(sum);
        }

        // YIN-style tonality check on a 4x downsampled window.
        // clarity is 0 for noise/silence and approaches 1 for a clear tone; lag is the dominant
        // pitch lag in downsampled frames, or -1 for a silent window (noise still gets its argmax lag).
        static void Periodicity(float[] mono, int start, int sampleRate, float[] sub, float[] d, out float clarity, out int lag)
        {
            var subLen = FftWindow / 4;
            var rate = sampleRate / 4;
            var total = 0f;
            for (var i = 0; i < subLen; i++)
            {
                var v = (mono[start + i * 4] + mono[start + i * 4 + 1] + mono[start + i * 4 + 2] + mono[start + i * 4 + 3]) * 0.25f;
                sub[i] = v;
                total += v * v;
            }
            if (total < 1e-10f) { clarity = 0f; lag = -1; return; }

            var tauMin = math.max(2, rate / 1000);
            var tauMax = math.min(subLen / 2, rate / 40);
            var prefix = 0f;
            var best = 0f;
            lag = -1;
            for (var tau = tauMin; tau <= tauMax; tau++)
            {
                var sum = 0f;
                for (var i = 0; i < subLen - tau; i++)
                {
                    var delta = sub[i] - sub[i + tau];
                    sum += delta * delta;
                }
                d[tau] = sum;
                prefix += sum;
                var cmn = prefix / tau;
                if (cmn <= 1e-12f) cmn = 1e-12f;
                var score = d[tau] / cmn;
                var clarityThis = math.clamp(1f / (1f + score), 0f, 1f);
                if (clarityThis > best) { best = clarityThis; lag = tau; }
            }
            clarity = math.clamp((best - 0.5f) * 2f, 0f, 1f);
        }
    }
}
