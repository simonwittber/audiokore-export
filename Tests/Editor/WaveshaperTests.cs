using Dffrnt.AudioKore.Dsp;
using NUnit.Framework;

namespace Dffrnt.AudioKore.Tests
{
    public class WaveshaperTests
    {
        const int SampleRate = 48000;

        static Waveshaper.Params On(WaveshapeMode shape, float drive = 4f, float mix = 1f, float outputGain = 1f) => new Waveshaper.Params
        {
            bypass = false,
            drive = drive,
            shape = shape,
            outputGain = outputGain,
            mix = mix
        };

        // Runs a signal through the node and returns the left channel.
        static float[] Run(Waveshaper.Params p, System.Func<int, float> signal, int frames)
        {
            var node = new Waveshaper(SampleRate, p);
            var output = new float[frames];
            for (var i = 0; i < frames; i++)
            {
                var x = signal(i);
                node.Process(x, x, out output[i], out _);
            }
            return output;
        }

        static float Mean(float[] x, int from)
        {
            double sum = 0;
            for (var i = from; i < x.Length; i++) sum += x[i];
            return (float)(sum / (x.Length - from));
        }

        // Every shape must map silence to silence. A non-zero mean on a zero input is a DC offset that
        // survives to the output (this is what a loopback recording sees as a hard DC offset).
        [Test]
        [TestCase(WaveshapeMode.Tanh)]
        [TestCase(WaveshapeMode.Sine)]
        [TestCase(WaveshapeMode.Hard)]
        [TestCase(WaveshapeMode.Fold)]
        [TestCase(WaveshapeMode.Cubic)]
        public void AShapeLeavesSilenceSilent(WaveshapeMode shape)
        {
            var output = Run(On(shape, drive: 10f, outputGain: 1f), _ => 0f, SampleRate / 2);
            Assert.AreEqual(0f, Mean(output, SampleRate / 8), 1e-5f, shape + " leaks a DC offset on a silent input");
        }

        // The Fold must stay a symmetric triangle into [-1, 1]: it swings both ways on a signal,
        // so the fix is not just clamping the curve to zero.
        [Test]
        public void AFoldShapesTheSignal()
        {
            var output = Run(On(WaveshapeMode.Fold, drive: 8f, outputGain: 1f),
                i => 0.5f * (float)System.Math.Sin(2 * System.Math.PI * 110.0 * i / SampleRate), SampleRate / 2);
            var from = SampleRate / 8;
            var peak = 0f;
            for (var i = from; i < output.Length; i++) peak = System.Math.Max(peak, System.Math.Abs(output[i]));
            Assert.Greater(peak, 0.5f, "the fold reaches its full [-1, 1] range");
        }
    }
}
