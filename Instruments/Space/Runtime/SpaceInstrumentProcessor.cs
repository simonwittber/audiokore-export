using Dffrnt.AudioKore.Dsp;
using UnityEngine.Audio;

namespace Dffrnt.AudioKore
{
    // The Space audio job. The hand-written part is empty: the generated partial
    // (Instrument.SpaceInstrument.Realtime.g.cs, from InstrumentSourceGenerator) supplies the
    // fields, the pending-params dance, the burst-assert, and the Process wrapped in the profiler
    // marker and the in-Burst BlockTimer, plus the control's Configure / Dispose / OnMessage.
    public partial struct SpaceInstrumentRealtime : GeneratorInstance.IRealtime
    {
    }

    public partial struct SpaceInstrumentControl : GeneratorInstance.IControl<SpaceInstrumentRealtime>
    {
    }
}
