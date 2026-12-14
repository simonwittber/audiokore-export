namespace Dffrnt.AudioKore.Sources
{
    // A pending table hand-off: swap the active double-buffer 'slot' to a freshly baked
    // 'length' samples. 'source' selects WHICH source the swap targets for instruments
    // that host more than one table (0 = first / only source). Single-source instruments
    // leave it 0 and ignore it.
    public struct TableSwap
    {
        public int slot;
        public int length;
        public int source;
    }
}
