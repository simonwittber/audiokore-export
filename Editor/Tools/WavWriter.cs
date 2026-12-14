using System.IO;
using Unity.Mathematics;

namespace Dffrnt.AudioKore.Editor.Tools
{
    // Writes interleaved float audio as a 16-bit PCM WAV file.
    public static class WavWriter
    {
        public static void Write16(string path, float[] interleaved, int channels, int sampleRate)
        {
            using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
            Write16(stream, interleaved, channels, sampleRate);
        }

        public static void Write16(Stream stream, float[] interleaved, int channels, int sampleRate)
        {
            const int bytesPerSample = 2;
            var dataBytes = interleaved.Length * bytesPerSample;

            using var w = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true);
            w.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
            w.Write(36 + dataBytes);
            w.Write(System.Text.Encoding.ASCII.GetBytes("WAVE"));

            w.Write(System.Text.Encoding.ASCII.GetBytes("fmt "));
            w.Write(16);                                         // fmt chunk size
            w.Write((short)1);                                   // PCM
            w.Write((short)channels);
            w.Write(sampleRate);
            w.Write(sampleRate * channels * bytesPerSample);     // byte rate
            w.Write((short)(channels * bytesPerSample));         // block align
            w.Write((short)(bytesPerSample * 8));                // bits per sample

            w.Write(System.Text.Encoding.ASCII.GetBytes("data"));
            w.Write(dataBytes);
            foreach (var s in interleaved)
                w.Write(ToPcm16(s));
        }

        // Clamps before converting, so overs (such as a +3 dB equal-power peak) saturate instead of wrapping into a click.
        public static short ToPcm16(float sample) => (short)math.round(math.clamp(sample, -1f, 1f) * short.MaxValue);
    }
}
