using System;
using System.Collections.Generic;
using System.Linq;
using Dffrnt.AudioKore.Sources;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace Dffrnt.AudioKore.Editor.Widgets
{
    [CustomPropertyDrawer(typeof(SampleProducer), true)]
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
    public class SampleProducerDrawer : PropertyDrawer
    {
        static readonly List<Type> s_Types = TypeCache.GetTypesDerivedFrom<SampleProducer>()
            .Where(t => !t.IsAbstract && !t.IsGenericType)
            .OrderBy(t => t.Name)
            .ToList();

        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var root = new VisualElement();

            var names = s_Types.Select(DisplayName).ToList();
            var dropdown = new PopupField<string>(property.displayName, names, CurrentIndex(property));
            var fields = new VisualElement { style = { marginTop = 2f } };

            dropdown.RegisterValueChangedCallback(evt =>
            {
                var index = names.IndexOf(evt.newValue);
                if (index < 0) return;

                property.serializedObject.Update();
                property.managedReferenceValue = Activator.CreateInstance(s_Types[index]);
                property.serializedObject.ApplyModifiedProperties();

                RebuildFields(fields, property);
            });

            root.Add(dropdown);
            root.Add(fields);

            RebuildFields(fields, property);

            return root;
        }

        static void RebuildFields(VisualElement container, SerializedProperty property)
        {
            container.Clear();

            if (property.managedReferenceValue == null) return;

            var iterator = property.Copy();
            var end = iterator.GetEndProperty();
            if (!iterator.NextVisible(true)) return;

            while (!SerializedProperty.EqualContents(iterator, end))
            {
                container.Add(new PropertyField(iterator.Copy()));
                if (!iterator.NextVisible(false)) break;
            }

            container.Bind(property.serializedObject);
        }

        static int CurrentIndex(SerializedProperty property)
        {
            var typeName = property.managedReferenceValue?.GetType()?.Name;
            var index = s_Types.FindIndex(t => t.Name == typeName);
            return index < 0 ? 0 : index;
        }

        static string DisplayName(Type type)
        {
            var name = type.Name;
            return name.EndsWith("SampleProducer") ? name.Substring(0, name.Length - "SampleProducer".Length) : name;
        }
    }
}
