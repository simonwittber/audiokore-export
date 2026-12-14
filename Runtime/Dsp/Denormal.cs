namespace Dffrnt.AudioKore.Dsp
{
    public static class Denormal
    {
        public static void FlushToZero()
        {
            if (Unity.Burst.Intrinsics.X86.Sse.IsSseSupported)
                Unity.Burst.Intrinsics.X86.MXCSR = Unity.Burst.Intrinsics.X86.MXCSR
                    | Unity.Burst.Intrinsics.X86.MXCSRBits.FlushToZero
                    | Unity.Burst.Intrinsics.X86.MXCSRBits.DenormalsAreZeroes;
        }
    }
}
