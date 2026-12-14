using UnityEngine;

namespace Dffrnt.AudioKore.Dsp
{
    public static class AudioClipLoader
    {
        public static float[] ReadAsMono(AudioClip clip, int sampleRate)
        {
            if (clip == null || clip.samples == 0 || sampleRate <= 0) return null;

            var channels = clip.channels;
            var interleaved = new float[clip.samples * channels];
            if (!clip.GetData(interleaved, 0))
            {
                Debug.LogWarning($"[audiokore] could not read {clip.name}. Set its import Load Type to Decompress On Load.");
                return null;
            }

            var source = new float[clip.samples];
            for (var i = 0; i < clip.samples; i++)
            {
                var sum = 0f;
                for (var c = 0; c < channels; c++) sum += interleaved[i * channels + c];
                source[i] = sum / channels;
            }

            var ratio = (double)clip.frequency / sampleRate;
            var outputFrames = Mathf.FloorToInt((float)(clip.samples / ratio));
            if (outputFrames <= 0) return null;

            var mono = ratio > 1.0
                ? ResampleBandLimited(source, ratio, outputFrames)
                : ResampleLinear(source, ratio, outputFrames);

            NormalisePeak(mono);
            return mono;
        }

        static float[] ResampleLinear(float[] source, double ratio, int outputFrames)
        {
            var mono = new float[outputFrames];
            var last = source.Length - 1;

            for (var i = 0; i < outputFrames; i++)
            {
                var sourceFrame = i * ratio;
                var frame0 = (int)sourceFrame;
                var frame1 = Mathf.Min(frame0 + 1, last);
                var fraction = (float)(sourceFrame - frame0);

                mono[i] = Mathf.Lerp(source[frame0], source[frame1], fraction);
            }

            return mono;
        }

        static float[] ResampleBandLimited(float[] source, double ratio, int outputFrames)
        {
            var mono = new float[outputFrames];
            var last = source.Length - 1;

            var cutoff = 0.5 / ratio;
            const int zeroCrossings = 16;
            var halfWidth = (int)System.Math.Ceiling(zeroCrossings / (2.0 * cutoff));

            for (var i = 0; i < outputFrames; i++)
            {
                var center = i * ratio;
                var first = (int)System.Math.Floor(center) - halfWidth;
                var lastTap = (int)System.Math.Floor(center) + halfWidth;

                var sum = 0.0;
                var weightSum = 0.0;

                for (var s = first; s <= lastTap; s++)
                {
                    var clamped = s < 0 ? 0 : s > last ? last : s;

                    var x = s - center;
                    var w = BlackmanSinc(x, cutoff, halfWidth);

                    sum += source[clamped] * w;
                    weightSum += w;
                }

                mono[i] = weightSum != 0.0 ? (float)(sum / weightSum) : 0f;
            }

            return mono;
        }

        static double BlackmanSinc(double x, double cutoff, int halfWidth)
        {
            var phase = 2.0 * System.Math.PI * cutoff * x;
            var sinc = x == 0.0 ? 2.0 * cutoff : System.Math.Sin(phase) / (System.Math.PI * x);

            var n = x + halfWidth;
            var span = 2.0 * halfWidth;
            if (n < 0.0 || n > span) return 0.0;
            var t = n / span;
            var window = 0.42 - 0.5 * System.Math.Cos(2.0 * System.Math.PI * t) + 0.08 * System.Math.Cos(4.0 * System.Math.PI * t);

            return sinc * window;
        }

        static void NormalisePeak(float[] buffer)
        {
            if (buffer == null) return;

            var peak = 0f;
            for (var i = 0; i < buffer.Length; i++) peak = Mathf.Max(peak, Mathf.Abs(buffer[i]));
            if (peak < 0.0001f) return;

            var scale = 0.9f / peak;
            for (var i = 0; i < buffer.Length; i++) buffer[i] *= scale;
        }
    }
}
