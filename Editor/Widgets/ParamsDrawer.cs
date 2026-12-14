using System.Reflection;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    public abstract class ParamsDrawer : PropertyDrawer
    {
        // Convention: if a Params struct has a serialized field with this name, it is
        // treated as a bypass toggle. When enabled, every other field is disabled.
        public const string BypassField = "bypass";

        // The card's on/off switch: a 'bypass' field by convention, or any field marked
        // [CardSwitch]. 'offWhenTrue' is the polarity (a bypass card is off when true; an
        // enabled-style card off when false). Null when the struct has no switch.
        public static SerializedProperty SwitchProperty(SerializedProperty structField, out bool offWhenTrue)
        {
            offWhenTrue = true;
            var bypass = structField.FindPropertyRelative(BypassField);
            if (bypass != null) return bypass;

            var field = ParamsCard.FieldOf(structField);
            if (field == null) return null;
            foreach (var f in field.FieldType.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
            {
                var attr = f.GetCustomAttribute<CardSwitchAttribute>();
                if (attr == null) continue;
                offWhenTrue = attr.offWhenTrue;
                return structField.FindPropertyRelative(f.Name);
            }
            return null;
        }

        // Convention: a Params struct field named 'solo' is the layer's solo flag. The card
        // builder puts a SoloButton next to the on/off switch; the render reads the flags and
        // feeds the soloed layers alone to the crossover.
        public const string SoloField = "solo";

        public static SerializedProperty SoloProperty(SerializedProperty structField)
            => structField.FindPropertyRelative(SoloField);

        // Convention: a Params struct with a *bool* field named 'fade' has a fade button next
        // to the solo button on the card header: it toggles the layer's fade flag, and the
        // render moves the layer's gain toward it over the instrument's fade-beats setting.
        // The type check matters: StepPattern also has a 'fade' field — a float storing the
        // output amount as a cut — which must not grow a fade button.
        public const string FadeField = "fade";

        public static SerializedProperty FadeProperty(SerializedProperty structField)
        {
            var fade = structField.FindPropertyRelative(FadeField);
            return fade != null && fade.propertyType == SerializedPropertyType.Boolean ? fade : null;
        }

        // Where header-row widgets insert into a title row: ahead of the solo button, the fade
        // button and the on/off switch (whichever exist), so the buttons stay rightmost.
        public static int HeaderInsertIndex(VisualElement row, SerializedProperty structField)
        {
            var at = row.childCount;
            if (SoloProperty(structField) != null) at--;
            if (FadeProperty(structField) != null) at--;
            if (SwitchProperty(structField, out _) != null) at--;
            return at;
        }

        protected virtual string Title(SerializedProperty property) => property.displayName;

        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var foldout = new Foldout { text = Title(property), value = true };
            foldout.style.marginTop = 4f;

            var bypass = property.FindPropertyRelative(BypassField);

            // The bypass toggle stays enabled; the rest live in a body that gets
            // disabled while bypass is on.
            var body = new VisualElement();

            var iterator = property.Copy();
            var end = iterator.GetEndProperty();
            if (iterator.NextVisible(true))
            {
                while (!SerializedProperty.EqualContents(iterator, end))
                {
                    var field = new PropertyField(iterator.Copy());
                    if (bypass != null && iterator.name == BypassField) foldout.Add(BypassButton.Create(iterator.Copy()));
                    else if (iterator.name == SoloField) foldout.Add(SoloButton.Create(iterator.Copy()));
                    else if (iterator.name == FadeField && iterator.propertyType == SerializedPropertyType.Boolean) foldout.Add(FadeButton.Create(iterator.Copy()));
                    else body.Add(field);
                    if (!iterator.NextVisible(false)) break;
                }
            }

            foldout.Add(body);
            foldout.Bind(property.serializedObject);

            BypassGate.Apply(foldout, bypass, body);
            return foldout;
        }
    }

    // Reusable helper: disables 'body' whenever the switch property is off, and keeps
    // it in sync live. Usable by any drawer (including hand-built ones) that has a
    // switch field and a container of dependent controls.
    public static class BypassGate
    {
        public static void Apply(VisualElement root, SerializedProperty bypass, VisualElement body, bool offWhenTrue = true)
        {
            if (bypass == null || body == null) return;

            body.SetEnabled(bypass.boolValue != offWhenTrue);

            // TrackPropertyValue fires when the switch changes (from the UI or an Undo), so the
            // body enable-state follows without manual callbacks.
            root.TrackPropertyValue(bypass, prop => body.SetEnabled(prop.boolValue != offWhenTrue));
        }

        // Hides 'body' entirely while the switch is off (the header stays, so the switch button
        // can bring it back).
        public static void ApplyHidden(VisualElement root, SerializedProperty switchProp, VisualElement body, bool offWhenTrue = true)
        {
            if (switchProp == null || body == null) return;

            void Sync(SerializedProperty prop) => body.style.display = prop.boolValue == offWhenTrue ? DisplayStyle.None : DisplayStyle.Flex;
            Sync(switchProp);
            root.TrackPropertyValue(switchProp, prop => Sync(prop));
        }
    }
}
