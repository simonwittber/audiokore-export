using Dffrnt.AudioKore.Dsp;
using NUnit.Framework;
using Unity.Collections;

namespace Dffrnt.AudioKore.Tests
{
    public class BigSkyTests
    {
        const int SampleRate = 48000;

        static float[] Sine(float hz, int samples)
        {
            var buf = new float[samples];
            for (var i = 0; i < samples; i++)
                buf[i] = 0.5f * (float)System.Math.Sin(2 * System.Math.PI * hz * i / SampleRate);
            return buf;
        }

        static float[] Silence(int samples) => new float[samples];

        static float Rms(float[] x, int offset, int count)
        {
            var sum = 0f;
            for (var i = 0; i < count; i++) sum += x[offset + i] * x[offset + i];
            return (float)System.Math.Sqrt(sum / count);
        }

        static float RmsDiff(float[] a, int offsetA, float[] b, int offsetB, int count)
        {
            var sum = 0f;
            for (var i = 0; i < count; i++)
            {
                var d = a[offsetA + i] - b[offsetB + i];
                sum += d * d;
            }
            return (float)System.Math.Sqrt(sum / count);
        }

        static BigSky Build(AudioMemory mem, BigSky.Params p)
        {
            var node = new BigSky(SampleRate, ref mem, p);
            mem.Seal();
            node.Bind(mem);
            return node;
        }

        [Test]
        public void ActiveReverbChangesTheSignal()
        {
            var mem = new AudioMemory(1024, Allocator.Persistent);
            try
            {
                var p = BigSky.Params.Default; // hall, mix 1
                var node = Build(mem, p);

                var input = Sine(440f, SampleRate); // 1s
                var output = new float[input.Length];
                for (var i = 0; i < input.Length; i++)
                    node.Process(input[i], input[i], out output[i], out _);

                // The wet wash must differ clearly from the dry tone but not be silent.
                var diff = RmsDiff(output, 2048, input, 2048, input.Length - 2048);
                Assert.Greater(diff, 0.05f, $"reverb output too close to dry (rms diff {diff})");

                var level = Rms(output, 2048, input.Length - 2048);
                Assert.Greater(level, 0.05f, $"reverb output too quiet (rms {level})");
            }
            finally { mem.Dispose(); }
        }

        [Test]
        public void BypassPassesThroughUnchanged()
        {
            var mem = new AudioMemory(1024, Allocator.Persistent);
            try
            {
                var p = BigSky.Params.Default;
                p.bypass = true;
                var node = Build(mem, p);

                var input = Sine(440f, SampleRate / 2);
                var output = new float[input.Length];
                for (var i = 0; i < input.Length; i++)
                    node.Process(input[i], input[i], out output[i], out _);

                // The 15ms bypass fade needs ~140ms to reach the skip threshold; after that the
                // node passes the input through exactly. Check a window well past the settle.
                var offset = input.Length - 4800;
                var maxDiff = 0f;
                for (var i = offset; i < input.Length; i++)
                    maxDiff = System.Math.Max(maxDiff, System.Math.Abs(input[i] - output[i]));
                Assert.Less(maxDiff, 1e-6f, $"bypassed reverb altered the signal by {maxDiff}");
            }
            finally { mem.Dispose(); }
        }

        [Test]
        public void MachinesProduceDifferentWashes()
        {
            var memA = new AudioMemory(1024, Allocator.Persistent);
            var memB = new AudioMemory(1024, Allocator.Persistent);
            try
            {
                var hall = BigSky.Params.Default;
                hall.shimmer = 0f; // isolate the tank tuning from the shimmer voice
                var cloud = hall;
                cloud.machine = BigSky.Machine.Cloud;

                var nodeA = Build(memA, hall);
                var nodeB = Build(memB, cloud);

                var input = Sine(220f, SampleRate); // 1s
                var outA = new float[input.Length];
                var outB = new float[input.Length];
                for (var i = 0; i < input.Length; i++)
                {
                    nodeA.Process(input[i], input[i], out outA[i], out _);
                    nodeB.Process(input[i], input[i], out outB[i], out _);
                }

                // The cloud tank is twice the length and double-diffused, so the two washes
                // must be clearly different material.
                var offset = SampleRate / 2;
                var diff = RmsDiff(outA, offset, outB, offset, input.Length - offset);
                Assert.Greater(diff, 0.02f, $"hall and cloud washes too similar (rms diff {diff})");
            }
            finally
            {
                memA.Dispose();
                memB.Dispose();
            }
        }

        [Test]
        public void SpringIsBandLimited()
        {
            // Two independent tanks, so the second tone is not measured through the first
            // tone's leftover tail: each node is fed its own tone from a fresh state.
            var memMid = new AudioMemory(1024, Allocator.Persistent);
            var memHigh = new AudioMemory(1024, Allocator.Persistent);
            try
            {
                var p = BigSky.Params.Default;
                p.machine = BigSky.Machine.Spring;
                var midNode = Build(memMid, p);
                var highNode = Build(memHigh, p);

                // A spring tank only responds in its mechanical band: the same settings
                // must pass a tone in-band far better than one far above the cutoff.
                var mid = Run(midNode, Sine(440f, SampleRate));
                var high = Run(highNode, Sine(8000f, SampleRate));

                var midLevel = Rms(mid, SampleRate / 2, SampleRate / 2);
                var highLevel = Rms(high, SampleRate / 2, SampleRate / 2);
                Assert.Greater(midLevel, 0.01f, $"spring wet too quiet in band (rms {midLevel})");
                Assert.Less(highLevel, 0.35f * midLevel,
                    $"spring passed an out-of-band tone too well (mid {midLevel}, high {highLevel})");
            }
            finally
            {
                memMid.Dispose();
                memHigh.Dispose();
            }
        }

        [Test]
        public void PreDelayDelaysTheWet()
        {
            var mem = new AudioMemory(1024, Allocator.Persistent);
            try
            {
                var p = BigSky.Params.Default;
                p.preDelayMs = 50f;
                var node = Build(mem, p);

                // Run silence first so the pre-delay's read position is fully settled at
                // 50ms, then fire an impulse: the wet output must stay silent until the
                // impulse has crossed the pre-delay line.
                Run(node, Silence(SampleRate / 2));

                const int impulseAt = SampleRate / 2;
                var output = new float[SampleRate];
                for (var i = 0; i < output.Length; i++)
                {
                    var s = i == impulseAt ? 1f : 0f;
                    node.Process(s, s, out output[i], out _);
                }

                // 50ms of pre-delay plus the diffuser's own short smear must pass before
                // any wet energy can appear.
                var start = impulseAt + 300;
                var end = impulseAt + 2000;
                var maxAbs = 0f;
                for (var i = start; i < end; i++)
                    maxAbs = System.Math.Max(maxAbs, System.Math.Abs(output[i]));
                Assert.Less(maxAbs, 1e-4f, $"wet output appeared before the pre-delay elapsed (max {maxAbs})");

                // And the impulse must actually arrive afterwards.
                var tail = Rms(output, impulseAt + 2500, SampleRate - impulseAt - 2500);
                Assert.Greater(tail, 0.001f, $"impulse never reached the wet output (rms {tail})");
            }
            finally { mem.Dispose(); }
        }

        [Test]
        public void FreezeSustainsTheTail()
        {
            var memA = new AudioMemory(1024, Allocator.Persistent);
            var memB = new AudioMemory(1024, Allocator.Persistent);
            try
            {
                var p = BigSky.Params.Default;
                p.decay = 0.4f; // a short tail: without freeze it dies almost immediately
                var normal = Build(memA, p);
                var frozen = Build(memB, p);

                const int inputSeconds = 1;
                const int tailSeconds = 2;
                var input = Sine(220f, SampleRate * inputSeconds);
                var tail = Silence(SampleRate * tailSeconds);

                var outA = new float[input.Length + tail.Length];
                var outB = new float[input.Length + tail.Length];
                for (var i = 0; i < input.Length; i++)
                {
                    normal.Process(input[i], input[i], out outA[i], out _);
                    frozen.Process(input[i], input[i], out outB[i], out _);
                }
                // Freeze the second node when the input stops: it must hold the wash long
                // after the unfrozen tail has gone silent.
                var frozenParams = frozen.p;
                frozenParams.freeze = true;
                frozen.p = frozenParams;

                for (var i = 0; i < tail.Length; i++)
                {
                    normal.Process(0f, 0f, out outA[input.Length + i], out _);
                    frozen.Process(0f, 0f, out outB[input.Length + i], out _);
                }

                // Compare the last second of the tail, well after a short-decay wash is gone.
                var offset = outA.Length - SampleRate;
                var normalRms = Rms(outA, offset, outA.Length - offset);
                var frozenRms = Rms(outB, offset, outB.Length - offset);
                Assert.Greater(frozenRms, 0.002f, $"frozen tail went silent (rms {frozenRms})");
                Assert.Greater(frozenRms, 4f * normalRms,
                    $"freeze did not sustain the tail (frozen {frozenRms}, normal {normalRms})");
            }
            finally
            {
                memA.Dispose();
                memB.Dispose();
            }
        }

        [Test]
        public void MachineChangeIsClickFree()
        {
            var mem = new AudioMemory(1024, Allocator.Persistent);
            try
            {
                var p = BigSky.Params.Default;
                p.size = 0.2f;     // a small tank keeps the gliding read positions well inside the lines
                p.shimmer = 0f;    // isolate the tank-length glide from the shimmer voice turning on
                var node = Build(mem, p);

                const int total = SampleRate; // 1s
                var output = new float[total];
                for (var i = 0; i < total; i++)
                {
                    if (i == total / 2) p.machine = BigSky.Machine.Cloud; // hall -> cloud mid-stream
                    node.p = p;
                    var s = 0.5f * (float)System.Math.Sin(2 * System.Math.PI * 220f * i / SampleRate);
                    node.Process(s, s, out output[i], out _);
                }

                // A wash's natural sample-to-sample deltas depend on its level, so the
                // comparison is relative: the largest delta in the window after the switch
                // against the largest delta in an equally long window before it. The glide
                // keeps them of the same order; a hard jump in the read positions would
                // spike the switched window well past the baseline.
                var before = MaxDelta(output, total / 2 - 2400, total / 2);
                var after = MaxDelta(output, total / 2, total / 2 + 2400);
                Assert.Less(after, 3f * before + 0.05f,
                    $"machine switch clicked (after {after:0.000} vs baseline {before:0.000})");
            }
            finally { mem.Dispose(); }
        }

        static float MaxDelta(float[] x, int start, int end)
        {
            var max = 0f;
            for (var i = start; i < end && i + 1 < x.Length; i++)
                max = System.Math.Max(max, System.Math.Abs(x[i + 1] - x[i]));
            return max;
        }

        [Test]
        public void SendFormProducesWet()
        {
            var mem = new AudioMemory(1024, Allocator.Persistent);
            try
            {
                var p = BigSky.Params.Default;
                var node = Build(mem, p);

                var send = Sine(440f, SampleRate / 2);
                var output = new float[send.Length];
                for (var i = 0; i < send.Length; i++)
                    node.ProcessSend(0f, 0f, send[i], send[i], out output[i], out _);

                // With the dry path silent and mix 1, the output is the wet wash only:
                // it must be audible and clearly different material from the send.
                var level = Rms(output, 2048, send.Length - 2048);
                Assert.Greater(level, 0.05f, $"send wet too quiet (rms {level})");

                var diff = RmsDiff(output, 2048, send, 2048, send.Length - 2048);
                Assert.Greater(diff, 0.05f, $"send wet too close to the send (rms diff {diff})");
            }
            finally { mem.Dispose(); }
        }

        // Feeds a signal through the node and returns the wet/dry-mixed output.
        static float[] Run(BigSky node, float[] input)
        {
            var output = new float[input.Length];
            for (var i = 0; i < input.Length; i++)
                node.Process(input[i], input[i], out output[i], out _);
            return output;
        }
    }
}
