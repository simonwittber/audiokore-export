using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Generation
{
    public static unsafe class Fft
    {
        public static bool IsPowerOfTwo(int value) => value > 0 && (value & (value - 1)) == 0;

        public static void Transform(NativeArray<float> real, NativeArray<float> imaginary, bool inverse)
        {
            var n = real.Length;
            if (n <= 1) return;

            // Twiddles for the stage being worked on, one per butterfly position in a block.
            var stageReal = new NativeArray<float>(n >> 1, Allocator.Temp);
            var stageImaginary = new NativeArray<float>(n >> 1, Allocator.Temp);

            try
            {
                Transform((float*)real.GetUnsafePtr(), (float*)imaginary.GetUnsafePtr(), n, inverse,
                    (float*)stageReal.GetUnsafePtr(), (float*)stageImaginary.GetUnsafePtr());
            }
            finally
            {
                stageReal.Dispose();
                stageImaginary.Dispose();
            }
        }

        // The transform over raw buffers: Burst-callable (the pad engine's inline bake calls it
        // from the audio thread, where no allocation is allowed), with the caller owning every
        // buffer it touches. stageReal / stageImaginary must each hold n/2 floats.
        public static void Transform(float* real, float* imaginary, int n, bool inverse, float* stageReal, float* stageImaginary)
        {
            if (n <= 1) return;

            Reorder(real, imaginary, n);

            for (var span = 2; span <= n; span <<= 1)
            {
                var angle = (inverse ? 2.0 : -2.0) * System.Math.PI / span;
                var stepReal = math.cos(angle);
                var stepImaginary = math.sin(angle);
                var half = span >> 1;

                // The twiddle depends only on k, so stage's twiddles are worked out once and reused by every block.
                var twiddleReal = 1.0;
                var twiddleImaginary = 0.0;

                for (var k = 0; k < half; k++)
                {
                    stageReal[k] = (float)twiddleReal;
                    stageImaginary[k] = (float)twiddleImaginary;

                    var nextReal = twiddleReal * stepReal - twiddleImaginary * stepImaginary;
                    twiddleImaginary = twiddleReal * stepImaginary + twiddleImaginary * stepReal;
                    twiddleReal = nextReal;
                }

                for (var start = 0; start < n; start += span)
                {
                    for (var k = 0; k < half; k++)
                    {
                        var a = start + k;
                        var b = a + half;

                        var tr = stageReal[k];
                        var ti = stageImaginary[k];

                        var bReal = real[b] * tr - imaginary[b] * ti;
                        var bImaginary = real[b] * ti + imaginary[b] * tr;

                        var aReal = real[a];
                        var aImaginary = imaginary[a];

                        real[a] = aReal + bReal;
                        imaginary[a] = aImaginary + bImaginary;
                        real[b] = aReal - bReal;
                        imaginary[b] = aImaginary - bImaginary;
                    }
                }
            }

            if (!inverse) return;

            var scale = 1f / n;
            for (var i = 0; i < n; i++)
            {
                real[i] *= scale;
                imaginary[i] *= scale;
            }
        }

        static void Reorder(float* real, float* imaginary, int n)
        {
            for (int i = 1, j = 0; i < n; i++)
            {
                var bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j ^= bit;

                if (i >= j) continue;

                var tempReal = real[i];
                real[i] = real[j];
                real[j] = tempReal;

                var tempImaginary = imaginary[i];
                imaginary[i] = imaginary[j];
                imaginary[j] = tempImaginary;
            }
        }
    }
}
