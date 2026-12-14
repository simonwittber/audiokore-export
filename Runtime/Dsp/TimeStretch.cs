using Dffrnt.AudioKore.Notes;
using Dffrnt.AudioKore.Sources;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Dsp
{
    // Granular overlap-add time stretcher (and pitch shifter).
    //
    // Unlike Granular (a stochastic texture cloud), this is DETERMINISTIC: a small set of
    // evenly phase-staggered grains march through the source, overlap-added with a Hann
    // window for unity gain. Two independent axes:
    //   timeRate      - how fast the read pointer advances through the source. 1 = normal,
    //                   0.1 = 10x slower, 0.01 = 100x slower, 0 = freeze. This is TIME.
    //   chord voices  - each grain is resampled per chord voice (relative to referenceNote),
    //                   which shifts PITCH independently of time.
    //
    // The read pointer auto-advances from 'position' and either loops or holds at the end.
    // Realtime/Burst-friendly: fixed grains, no allocation, reads the sealed sample buffer.
    public unsafe partial struct TimeStretch : IDspNode
    {
        public const int MaxGrains = 8;      // overlap voices
        const int WindowTableSize = 512;

        [System.Serializable]
        public partial struct Params
        {
            public bool bypass;

            // Time axis: read-pointer advance multiplier. 0 = freeze, 1 = normal speed,
            // < 1 = slower (extreme stretch), > 1 = faster.
            [UnityEngine.Range(0f, 2f)] public float timeRate;

            [UnityEngine.Range(20f, 500f)] public float grainMs;
            [UnityEngine.Range(2, MaxGrains)] public int overlap; // simultaneous grains
            [UnityEngine.Range(-1f, 1f)] public float windowShape; // -1 sharp .. 0 Hann .. 1 flat-top

            // Diagnostic: disable the grain envelope entirely (window = 1 everywhere) to
            // hear the raw grains / wrap seams. Rectangular window -> clicks are expected.
            public bool disableWindow;

            [UnityEngine.Range(0f, 1f)]
            [Telemetry]
            public float position;    // start read point (0..1)
            public bool loop;                                     // loop vs hold at end

            [UnityEngine.Range(0f, 1f)] public float amplitude;
            [UnityEngine.Range(0, 127)] public int referenceNote; // sample's natural pitch
            public Chord chord;                                   // pitch voices

            public int VoiceCount => math.max(1, chord.Count);

            public float PitchOffset(int index)
            {
                var reference = referenceNote == 0 ? 60 : referenceNote;
                if (chord.Count <= 0) return 0f;
                var seen = 0;
                for (var i = 0; i < Chord.Capacity; i++)
                {
                    if (!chord.TryGet(i, out var n, out _)) continue;
                    if (seen == index) return n - reference;
                    seen++;
                }
                return 0f;
            }

            public static Params Default => new Params
            {
                bypass = false,
                timeRate = 0.1f,     // 10x slower by default (this is a stretcher)
                grainMs = 120f,
                overlap = 4,
                windowShape = 0f,
                position = 0f,
                loop = true,
                amplitude = 0.8f,
                referenceNote = 60
            };

        }

        struct Grain
        {
            public double readStart; // source sample where this grain began
            public float phase;      // 0..1 across the Hann window
            public float rate;       // per-grain read rate (pitch)
            public bool active;
        }

        // Runtime-only telemetry: normalized stream position (playhead) for the editor.
        public struct Telemetry
        {
            public float position; // 0..1 read position through the source
        }

        public Params p;
        public Telemetry telemetry;

        float m_SampleRate;
        double m_Stream;             // global read position through the source (advances by timeRate)
        int m_NextVoice;

        AudioMemory m_Memory;
        AudioMemoryPointer<Grain> m_Grains;
        AudioMemoryPointer<float> m_Window;

        BypassFade m_Fade;
        bool m_Seeded;

        float m_CachedShape;
        bool m_WindowBuilt;

        public TimeStretch(float sampleRate, ref AudioMemory memory, Params p)
        {
            this = default;
            m_SampleRate = math.max(1f, sampleRate);
            this.p = p;

            m_Grains = memory.AllocateArray<Grain>(MaxGrains);
            m_Window = memory.AllocateArray<float>(WindowTableSize);
            m_Fade.Configure(m_SampleRate);
        }

        public void Bind(AudioMemory memory)
        {
            m_Memory = memory;
            m_WindowBuilt = false; // built lazily in Next from the current windowShape
        }

        static float Hann(float phase01) => 0.5f * (1f - math.cos(2f * math.PI * phase01));

        // -1 sharpens the Hann (narrower, more spectral smear), 0 = Hann, +1 tapers toward
        // a flat-top (wide plateau). Same shape family as Granular for consistency.
        static float Shaped(float phase01, float shape)
        {
            var hann = Hann(phase01);
            if (shape < 0f) return math.pow(hann, 1f - 7f * shape);
            if (shape > 0f)
            {
                var taper = math.lerp(1f, 0.05f, shape);
                var half = taper * 0.5f;
                if (phase01 < half) return Hann(phase01 / taper);
                if (phase01 > 1f - half) return Hann((phase01 - (1f - taper)) / taper);
                return 1f;
            }
            return hann;
        }

        void RebuildWindow(float shape)
        {
            var win = (float*)m_Memory.View(m_Window).GetUnsafePtr();
            for (var i = 0; i < WindowTableSize; i++)
                win[i] = Shaped((i + 0.5f) / WindowTableSize, shape);
            m_CachedShape = shape;
            m_WindowBuilt = true;
        }

        public void Next(in SampleSource source, out float left, out float right)
        {
            left = 0f;
            right = 0f;

            var bypassTarget = p.bypass ? 0f : 1f;
            if (m_Fade.CanSkip(bypassTarget)) return;

            var length = source.Length;
            if (length <= 0) return;

            var g = (Grain*)m_Memory.View(m_Grains).GetUnsafePtr();
            var win = (float*)m_Memory.View(m_Window).GetUnsafePtr();

            if (!m_WindowBuilt || p.windowShape != m_CachedShape) RebuildWindow(p.windowShape);

            var grainSamples = math.max(1f, p.grainMs * 0.001f * m_SampleRate);
            var overlap = math.clamp(p.overlap, 2, MaxGrains);
            var hop = grainSamples / overlap;              // grains launch every 'hop' output samples
            var phaseInc = 1f / grainSamples;              // window advance per output sample

            var voices = p.VoiceCount;

            if (!m_Seeded)
            {
                m_Stream = p.position * math.max(0, length - 1);
                for (var i = 0; i < MaxGrains; i++) g[i].active = false;

                // Stagger the initial grains across the window so overlap is immediate.
                // Back-date each seed grain's readStart to where it *would* have launched
                // given its phase, so the initial cluster is consistent with the ongoing
                // hop-launched grains (avoids a startup transient).
                for (var i = 0; i < overlap; i++)
                {
                    var startPhase = i / (float)overlap;
                    var backDated = m_Stream - startPhase * grainSamples * p.timeRate;
                    Launch(ref g[i], startPhase, voices, grainSamples, backDated);
                }
                m_Seeded = true;
            }

            // Keep the stream inside the (possibly hot-swapped, different-length) source.
            // After a source swap m_Stream may point past the new end; this self-corrects
            // it, and source.Read wraps defensively for any in-flight grains.
            var maxStream = math.max(0, length - 1);
            if (m_Stream > maxStream) m_Stream = p.loop ? 0.0 : maxStream;

            var sum = 0f;
            var windowSum = 0f; // sum of the active windows -> normalise out any ripple

            for (var i = 0; i < MaxGrains; i++)
            {
                ref var grain = ref g[i];
                if (!grain.active) continue;

                var w = p.disableWindow ? 1f : win[(int)(grain.phase * (WindowTableSize - 1))];

                // Pitch resamples WITHIN the fixed window: the read offset advances at
                // 'rate', folded back into [0, grainSamples) so the head never leaves the
                // grain's source window (rate>1 loops the window). Looping a fixed chunk
                // seams at the wrap; crossfade the last 'xfade' of the window into the
                // looped-around start so the loop is seamless regardless of pitch/material.
                var offset = grain.phase * grainSamples * grain.rate;
                offset -= math.floor(offset / grainSamples) * grainSamples;

                float grainSample;
                var xfade = grainSamples * 0.1f; // crossfade width = 10% of the window
                if (offset > grainSamples - xfade)
                {
                    // t: 0 at the start of the fade, 1 at the wrap point.
                    var t = (offset - (grainSamples - xfade)) / xfade;
                    var tail = source.Read((float)(grain.readStart + offset));
                    var head = source.Read((float)(grain.readStart + offset - grainSamples));
                    // Equal-power crossfade tail -> head.
                    var gt = math.cos(t * 0.5f * math.PI);
                    var gh = math.sin(t * 0.5f * math.PI);
                    grainSample = tail * gt + head * gh;
                }
                else
                {
                    grainSample = source.Read((float)(grain.readStart + offset));
                }

                sum += grainSample * w;
                windowSum += w;

                grain.phase += phaseInc;
                if (grain.phase >= 1f) grain.active = false;
            }

            // Advance the global stream at timeRate; launch a grain each hop crossing.
            m_HopAccum += 1f;
            if (m_HopAccum >= hop)
            {
                m_HopAccum -= hop;
                m_Stream += hop * p.timeRate;

                var last = math.max(0, length - 1);
                if (m_Stream >= last)
                {
                    if (p.loop) m_Stream -= last;
                    else m_Stream = last;
                }

                // Launch a fresh grain from the current stream position.
                for (var i = 0; i < MaxGrains; i++)
                {
                    if (g[i].active) continue;
                    Launch(ref g[i], 0f, voices, grainSamples);
                    break;
                }
            }

            // Normalise by the summed window so ANY window shape stays amplitude-flat
            // (no hop-rate ripple), independent of overlap. Guard against the near-silent
            // edges of the window sum.
            var norm = windowSum > 1e-4f ? p.amplitude / windowSum : 0f;
            var mix = m_Fade.Next(bypassTarget);
            var outSample = math.clamp(sum * norm * mix, -1f, 1f);

            left = outSample;
            right = outSample;

            telemetry.position = math.saturate((float)(m_Stream / math.max(1, length - 1)));
        }

        void Launch(ref Grain grain, float startPhase, int voices, float grainSamples, double readStart = double.NaN)
        {
            grain.active = true;
            grain.phase = startPhase;
            grain.readStart = double.IsNaN(readStart) ? m_Stream : readStart;
            var semi = p.PitchOffset(m_NextVoice % voices);
            grain.rate = math.pow(2f, semi / 12f);
            m_NextVoice++;
        }

        float m_HopAccum;
    }
}
