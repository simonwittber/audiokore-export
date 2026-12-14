using Dffrnt.AudioKore.Driver;
using UnityEditor;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor
{
    // Inspector for every instrument settings asset (InstrumentSettings<TParams>): the shared
    // settings body (clips, auto-generated parameter cards, preset row). One editor serves all
    // instruments because the settings class is generic.
    [CustomEditor(typeof(InstrumentSettings), true)]
    public class InstrumentSettingsEditor : UnityEditor.Editor
    {
        public override VisualElement CreateInspectorGUI()
            => InstrumentSettingsView.Create(serializedObject);
    }
}
