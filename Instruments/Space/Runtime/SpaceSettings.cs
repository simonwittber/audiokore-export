using Dffrnt.AudioKore.Driver;
using UnityEngine;

namespace Dffrnt.AudioKore
{
    // Space's settings asset: the generic settings class over Space's parameter tree. This
    // one-line subclass exists only for the create menu (a generic class cannot be created
    // from the menu); the driver, the editors and the audio job all use the generic type.
    [CreateAssetMenu(menuName = "Dffrnt/AudioKore/Space Settings")]
    public class SpaceSettings : InstrumentSettings<SpaceInstrument.Params>
    {
    }
}
