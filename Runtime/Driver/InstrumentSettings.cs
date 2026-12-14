using System.Reflection;
using UnityEngine;

namespace Dffrnt.AudioKore.Driver
{
    // All of an instrument's stored data, in one asset: its source clips, the live parameter
    // tree, and the stored presets. The scene's driver is a thin MonoBehaviour that only references
    // this asset; the audio job and the editors read and write everything through it.
    //
    // One generic class serves every instrument: TParams is the instrument's own parameter
    // struct. (Roslyn cannot generate ScriptableObjects, so this single hand-written class is
    // the only settings code an instrument ships; each instrument adds a one-line subclass for
    // its create menu, since a generic class cannot be created from the menu.)
    public abstract class InstrumentSettings : ScriptableObject
    {
    }

    public class InstrumentSettings<TParams> : InstrumentSettings
        where TParams : struct
    {
        // The source clips, one per [Source] field of the instrument, in declaration order.
        public AudioClip[] clips;

        // The live settings: the instrument's full parameter tree.
        public TParams parameters;

        // Stored presets: each is a full copy of the instrument's parameters.
        public TParams[] presets;

        // A fresh asset's struct fields serialise as all zeros, so the first time the asset is
        // loaded (a one-shot, serialized flag) the parameter tree is filled with the struct's
        // own static 'Default'. On every later load the flag is already set and the stored
        // values win. (The static member is fetched by reflection: C# cannot reference a
        // static member of a type parameter.)
        [SerializeField] bool m_Initialized;

        // The parameter tree's schema version this asset was last written at. When the tree
        // gains fields (an instrument update), an older asset's new fields deserialize as
        // zeros — which for a voice means silence, not the node's defaults. On enable, the
        // stored tree and every stored preset are migrated from 'm_Schema' up to the params
        // type's own static 'CurrentSchema' through its static 'Migrate(ref TParams, int)'
        // hook (both fetched by reflection, like the Default above; a type without them is
        // already current and untouched). The one-shot fill above produces current defaults,
        // so it skips the migration — and an asset save rewrites the whole file, so the
        // bumped schema persists the same way m_Initialized does.
        [SerializeField] int m_Schema;

        protected virtual void OnEnable()
        {
            if (!m_Initialized)
            {
                parameters = GetDefault();
                m_Initialized = true;
            }
            else if (m_Schema < CurrentSchema())
            {
                Migrate(ref parameters, m_Schema);
                if (presets != null)
                    for (var i = 0; i < presets.Length; i++) Migrate(ref presets[i], m_Schema);
            }
            m_Schema = CurrentSchema();
        }

        // The inspector's Reset button restores the factory state: the struct's own defaults,
        // not whatever values happen to be in the asset file.
        protected virtual void Reset()
        {
            parameters = GetDefault();
            m_Initialized = true;
            m_Schema = CurrentSchema();
        }

        static TParams GetDefault()
        {
            var prop = typeof(TParams).GetProperty("Default", BindingFlags.Public | BindingFlags.Static);
            return prop != null ? (TParams)prop.GetValue(null) : default;
        }

        // The params type's declared schema version, 0 when it declares none.
        static int CurrentSchema()
        {
            var field = typeof(TParams).GetField("CurrentSchema", BindingFlags.Public | BindingFlags.Static);
            return field != null && field.FieldType == typeof(int) ? (int)field.GetValue(null) : 0;
        }

        // Runs the params type's migration hook (if it declares one) on a stored tree.
        static void Migrate(ref TParams p, int from)
        {
            if (from >= CurrentSchema()) return;
            var method = typeof(TParams).GetMethod("Migrate", BindingFlags.Public | BindingFlags.Static);
            if (method == null) return;
            var args = new object[] { p, from };
            method.Invoke(null, args);
            p = (TParams)args[0];
        }
    }
}
