using System;
using System.Collections.Generic;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Editor.Tools
{
    // Pure sample math for joining clips: resampling, channel conversion and equal-power crossfades.
    // Works on interleaved float arrays only, so it has no asset or importer dependencies and is easy to test.
    public static class ClipConcatenator
    {
        // One decoded input clip.
        public struct Source
        {
            public float[] samples; // interleaved
            public int channels;
            public int sampleRate;
        }

        // Peak level each clip is scaled to when normalizing.
        public const float NormalizeTargetDb = -1f;

        // Resamples and converts every source to the output format, then joins them in order.
        // When normalize is set, each converted clip is scaled so its peak sits at NormalizeTargetDb.
        // Each join overlaps by up to crossfadeFrames frames (clamped so it never runs past either side),
        // with gapFrames of silence inserted after each fade-out.
        public static float[] Build(IReadOnlyList<Source> sources, int channels, int sampleRate, int crossfadeFrames, bool normalize = false, int gapFrames = 0)
        {
            var targetPeak = math.pow(10f, NormalizeTargetDb / 20f);
            var converted = new List<float[]>(sources.Count);
            foreach (var s in sources)
            {
                var resampled = Resample(s.samples, s.channels, s.sampleRate, sampleRate);
                var clip = ToChannels(resampled, s.channels, channels);
                converted.Add(normalize ? NormalizePeak(clip, targetPeak) : clip);
            }
            return Concatenate(converted, channels, crossfadeFrames, gapFrames);
        }

        // How far either side of a requested cut point to search for a zero crossing.
        public const float SnapRadiusSeconds = 0.005f;

        // Returns frames [startFrame, endFrame) of a source as a new source.
        public static Source Trim(Source source, int startFrame, int endFrame)
        {
            var frames = source.samples.Length / source.channels;
            startFrame = math.clamp(startFrame, 0, frames);
            endFrame = math.clamp(endFrame, startFrame, frames);

            var trimmed = new float[(endFrame - startFrame) * source.channels];
            Array.Copy(source.samples, startFrame * source.channels, trimmed, 0, trimmed.Length);
            return new Source { samples = trimmed, channels = source.channels, sampleRate = source.sampleRate };
        }

        // Moves a cut point (a frame boundary) to the nearest place the signal crosses zero, so the cut doesn't click.
        // A boundary f counts as a crossing when frames f-1 and f have opposite signs, using the sum of all channels.
        // The search stays inside the clip and within radiusFrames; if nothing is found the boundary is returned unchanged.
        public static int SnapToZeroCrossing(float[] interleaved, int channels, int frame, int radiusFrames)
        {
            var frames = interleaved.Length / channels;
            frame = math.clamp(frame, 0, frames);
            for (var d = 0; d <= radiusFrames; d++)
            {
                if (IsCrossing(interleaved, channels, frames, frame - d)) return frame - d;
                if (IsCrossing(interleaved, channels, frames, frame + d)) return frame + d;
            }
            return frame;
        }

        // Snaps both ends of a range, keeping at least one frame between them.
        // If snapping would collapse the range, the unsnapped values are kept.
        public static void SnapRange(in Source source, ref int startFrame, ref int endFrame)
        {
            var frames = source.samples.Length / source.channels;
            startFrame = math.clamp(startFrame, 0, math.max(0, frames - 1));
            endFrame = math.clamp(endFrame, startFrame + 1, frames);

            var radius = math.max(1, (int)(source.sampleRate * SnapRadiusSeconds));
            var start = SnapToZeroCrossing(source.samples, source.channels, startFrame, radius);
            var end = SnapToZeroCrossing(source.samples, source.channels, endFrame, radius);
            if (start < end)
            {
                startFrame = start;
                endFrame = end;
            }
        }

        static bool IsCrossing(float[] interleaved, int channels, int frames, int boundary)
        {
            if (boundary < 1 || boundary >= frames) return false;
            var before = FrameSum(interleaved, channels, boundary - 1);
            var after = FrameSum(interleaved, channels, boundary);
            return (before < 0f) != (after < 0f);
        }

        static float FrameSum(float[] interleaved, int channels, int frame)
        {
            var sum = 0f;
            for (var c = 0; c < channels; c++) sum += interleaved[frame * channels + c];
            return sum;
        }

        // Returns a copy scaled so the largest absolute sample equals targetPeak.
        // A silent clip is returned unchanged, since there is nothing to scale.
        public static float[] NormalizePeak(float[] samples, float targetPeak)
        {
            var peak = 0f;
            foreach (var s in samples) peak = math.max(peak, math.abs(s));
            if (peak <= 0f) return samples;

            var gain = targetPeak / peak;
            var output = new float[samples.Length];
            for (var i = 0; i < samples.Length; i++) output[i] = samples[i] * gain;
            return output;
        }

        // Converts interleaved audio between channel counts.
        // Mono to stereo copies the channel to both sides.
        // Anything else to mono averages all channels.
        // More than 2 channels to stereo averages down to mono first, then copies to both sides.
        public static float[] ToChannels(float[] interleaved, int srcChannels, int dstChannels)
        {
            if (srcChannels == dstChannels) return interleaved;

            var frames = interleaved.Length / srcChannels;
            var output = new float[frames * dstChannels];
            var scale = 1f / srcChannels;
            for (var f = 0; f < frames; f++)
            {
                var sum = 0f;
                for (var c = 0; c < srcChannels; c++)
                    sum += interleaved[f * srcChannels + c];
                var mono = sum * scale;
                for (var c = 0; c < dstChannels; c++)
                    output[f * dstChannels + c] = mono;
            }
            return output;
        }

        // Linear-interpolation resampler.
        // Output length is the source length scaled by the rate ratio, rounded to the nearest frame.
        public static float[] Resample(float[] interleaved, int channels, int srcRate, int dstRate)
        {
            if (srcRate == dstRate) return interleaved;

            var srcFrames = interleaved.Length / channels;
            if (srcFrames == 0) return Array.Empty<float>();

            var dstFrames = (int)math.max(1L, (long)math.round((double)srcFrames * dstRate / srcRate));
            var output = new float[dstFrames * channels];
            var step = (double)srcRate / dstRate;
            var last = srcFrames - 1;
            for (var f = 0; f < dstFrames; f++)
            {
                var pos = f * step;
                var i0 = math.min((int)pos, last);
                var i1 = math.min(i0 + 1, last);
                var frac = (float)(pos - i0);
                for (var c = 0; c < channels; c++)
                {
                    var a = interleaved[i0 * channels + c];
                    var b = interleaved[i1 * channels + c];
                    output[f * channels + c] = a + (b - a) * frac;
                }
            }
            return output;
        }

        // Joins clips that already share a channel count and sample rate.
        // At each join the output's last n frames fade out and the next clip's first n frames fade in, with equal-power gains.
        // n is crossfadeFrames clamped to the frames available on both sides.
        // When gapFrames is positive the clips no longer overlap: the outgoing side fades to silence over n frames,
        // gapFrames of silence are inserted, and the incoming side fades back in over n frames.
        // The gap-mode ramps reach exactly zero, so the silence is click-free.
        public static float[] Concatenate(IReadOnlyList<float[]> clips, int channels, int crossfadeFrames, int gapFrames = 0)
        {
            var gapSamples = math.max(0, gapFrames) * channels;
            var total = 0;
            foreach (var clip in clips) total += clip.Length;

            var output = new List<float>(total + Math.Max(0, clips.Count - 1) * gapSamples);
            foreach (var clip in clips)
            {
                var clipFrames = clip.Length / channels;
                var outFrames = output.Count / channels;
                var n = math.max(0, math.min(crossfadeFrames, math.min(outFrames, clipFrames)));

                var outStart = (outFrames - n) * channels;
                if (gapSamples > 0 && outFrames > 0)
                {
                    // Fade the outgoing side down to silence; with one frame there is nothing to ramp, so it becomes silence.
                    // The gain is per frame, so every channel of the last faded frame lands on zero.
                    for (var s = 0; s < n * channels; s++)
                        output[outStart + s] *= n > 1 ? 1f - (float)(s / channels) / (n - 1) : 0f;
                    for (var i = 0; i < gapSamples; i++)
                        output.Add(0f);
                }
                else
                {
                    for (var f = 0; f < n; f++)
                    {
                        EqualPowerGains(f, n, out var gainOut, out var gainIn);
                        for (var c = 0; c < channels; c++)
                        {
                            var o = outStart + f * channels + c;
                            output[o] = output[o] * gainOut + clip[f * channels + c] * gainIn;
                        }
                    }
                }

                // In crossfade mode the first n frames were already mixed into the output; in gap mode they are appended with a fade-in.
                var firstAppended = (gapSamples > 0 && outFrames > 0) ? 0 : n * channels;
                for (var i = firstAppended; i < clipFrames * channels; i++)
                {
                    var sample = clip[i];
                    // Fade the incoming side up from silence, reaching full level on the last faded frame.
                    // The gain is per frame, so every channel of the last faded frame lands on full level.
                    if (i < n * channels)
                        sample *= n > 1 ? (float)(i / channels) / (n - 1) : 1f;
                    output.Add(sample);
                }
            }
            return output.ToArray();
        }

        // Gains for frame f of an n-frame crossfade, sampled at the frame centre.
        // gainOut squared plus gainIn squared is always 1, so unrelated material keeps a steady loudness.
        public static void EqualPowerGains(int f, int n, out float gainOut, out float gainIn)
        {
            var t = (f + 0.5f) / n * (math.PI * 0.5f);
            gainOut = math.cos(t);
            gainIn = math.sin(t);
        }
    }
}
