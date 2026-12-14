using Dffrnt.AudioKore.Dsp;
using System.Threading;
using Unity.IntegerTime;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Audio;
using static UnityEngine.Audio.ProcessorInstance;

namespace Dffrnt.AudioKore.Driver
{
    [RequireComponent(typeof(AudioSource))]
    [ExecuteAlways]
    public abstract class InstrumentDriverBase : MonoBehaviour
    {
        protected float m_CpuAverage;
        protected float m_CpuPeak;
        protected long m_LastTimingWindow; // the last published timing window the meter consumed

        public float CpuLoadAverage => m_CpuAverage;
        public float CpuLoadPeak => m_CpuPeak;

        // The audio thread's own Burst-measured timing of the render (cost / period / gap,
        // published per block). The generated driver overrides this from its timing
        // NativeReference; the base has none.
        public virtual bool TryLiveTiming(out BlockTiming timing)
        {
            timing = default;
            return false;
        }

        // Starts / stops the instrument (the window's play button). Only meaningful in play
        // mode — the audio generator only runs there. Starting re-creates the generator
        // instance, so the settings' clips re-bake (clips only bake at instance creation).
        public abstract void Play();
        public abstract void Stop();

        public abstract bool IsMetering { get; }

        // The live value of a params field, from this driver's telemetry: the full serialized path
        // of the param (e.g. "parameters.engineA.points.p0.cutoffHz"). Generated drivers override
        // this with the params<->telemetry pairing (both trees walked by the same generator pass);
        // the base has none.
        public virtual bool TryLive(string paramsPath, out float value)
        {
            value = 0f;
            return false;
        }
    }

    [ExecuteAlways]
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
    public abstract class InstrumentDriver<TInstrument, TParams> : InstrumentDriverBase, IAudioGenerator
        where TInstrument : unmanaged, IInstrument<TParams>
        where TParams : unmanaged
    {
        static int s_Counter;

        AudioSource m_Source;
        ProfilerMarker m_Marker;
        bool m_MarkerCreated;
        int m_BlockFrames;

        public bool isFinite => false;
        public bool isRealtime => false;
        public DiscreteTime? length => null;

        protected int SampleRate { get; private set; }

        // True while the instrument is playing, so telemetry and capture buffers are live — in
        // play mode or the edit-mode preview alike. Deliberately does not depend on the CPU
        // profiler recorder: profiler markers are not recorded in release builds.
        public override bool IsMetering => m_Source != null && m_Source.isPlaying;

        // The name of the render marker. Null gives a name unique to this driver; a driver whose job has a fixed marker names it.
        protected virtual string MarkerName => null;

        protected ProfilerMarker RenderMarker
        {
            get
            {
                EnsureMarker();
                return m_Marker;
            }
        }

        protected abstract TParams BuildParams();
        public abstract GeneratorInstance CreateInstance(ControlContext context, AudioFormat? nestedConfiguration, GeneratorInstance.CreationParameters creationParameters);

        protected virtual void OnUpdate() { }

        // Called at the end of OnDisable, after the audio source has stopped.
        protected virtual void OnDisabled() { }

        protected bool TrySendMessage<TMessage>(ref TMessage message) where TMessage : unmanaged
        {
            if (m_Source == null) return false;
            var instance = m_Source.generatorInstance;
            if (!ControlContext.builtIn.Exists(instance)) return false;

            ControlContext.builtIn.SendMessage(instance, ref message);
            return true;
        }

        void EnsureMarker()
        {
            if (m_MarkerCreated) return;
            var id = Interlocked.Increment(ref s_Counter);
            m_Marker = new ProfilerMarker(MarkerName ?? $"AudioKore.Render.{GetType().Name}.{id}");
            m_MarkerCreated = true;
        }

        void Awake()
        {
            m_Source = GetComponent<AudioSource>();
            Application.runInBackground = true;
            var config = AudioSettings.GetConfiguration();
            SampleRate = config.sampleRate;
            m_BlockFrames = config.dspBufferSize;

            EnsureMarker();
            m_Source.generator = this;
        }

        void OnEnable()
        {
            if (m_Source == null) m_Source = GetComponent<AudioSource>();
            EnsureMarker();
            m_Source.generator = this;

            if (Application.isPlaying)
            {
                m_Source.Play();
            }
        }

        void Update()
        {
            // Runs in play mode and the edit-mode preview alike: the parameters are re-sent
            // every frame, so the playing instrument follows the editor's tweaks live.
            SampleCpuLoad();

            // While stopped, the framework has disposed the shared handles; drop the driver's
            // copies so editor-side readers (LiveTelemetry, GetSourceSamples) see IsCreated ==
            // false instead of dangling ones. A no-op while already dropped.
            if (m_Source != null && !m_Source.isPlaying) DropStaleHandles();

            var instance = m_Source.generatorInstance;
            if (ControlContext.builtIn.Exists(instance))
            {
                var p = BuildParams();
                ControlContext.builtIn.SendMessage(instance, ref p);
            }

            OnUpdate();
        }

        // Drops the generated handle fields after a stop. The base has none; the generated driver
        // partial overrides this with its m_Sample*/telemetry/timing fields. Plain field
        // assignments — no IsCreated reads, which would throw on the dangling handles.
        protected virtual void DropStaleHandles() { }

        // Restarts the audio source: the generator instance is recreated, so the settings' clips
        // are re-baked (the editors call this after assigning a clip — clips only bake at
        // instance creation, unlike the parameters, which the Update loop re-sends every frame).
        // Nothing happens outside play mode: the next play bakes whatever clips are then assigned.
        public void Restart() => Play();

        // Starts the instrument from the window's play button (or after assigning clips): stops
        // the source, then re-enables it — a fresh generator instance re-bakes the clips.
        // Nothing happens outside play mode: the next play bakes whatever clips are then assigned.
        public override void Play()
        {
            if (!Application.isPlaying || m_Source == null) return;
            m_Source.Stop();
            m_Source.generator = this;
            m_Source.Play();
        }

        // Stops the instrument (the sounding tail ends with the source).
        public override void Stop()
        {
            if (m_Source != null) m_Source.Stop();
        }

        void SampleCpuLoad()
        {
            // The meter reads the audio thread's own Burst-measured timing (BlockTiming: the
            // render's cost, published per block by the generator instance). The profiler
            // counters are deliberately not used — a recorder can be born dead or feed garbage
            // for an instance's whole life, while this timing is measured where the work happens
            // with the same clock the block period is measured on.
            if (!TryLiveTiming(out var timing) || timing.frames <= 0 || SampleRate <= 0)
            {
                // Not playing (or the handle was dropped on stop): the bars fall to zero, and
                // the window bookkeeping resets for the next start.
                m_CpuAverage = 0f;
                m_CpuPeak = 0f;
                m_LastTimingWindow = 0;
                return;
            }

            // cost.average / cost.max are published once per ~one-second window; between
            // boundaries they hold the last full window, so skip polls that see no new window.
            if (timing.windows == m_LastTimingWindow) return;
            m_LastTimingWindow = timing.windows;

            // The budget: the block's real length. The render's share of it is the load.
            var budgetMs = timing.frames / (double)SampleRate * 1000.0;
            if (budgetMs <= 0) return;

            var avgLoad = (float)(BlockTiming.TicksToMs(timing.cost.average) / budgetMs) * 100f;
            var maxLoad = (float)(BlockTiming.TicksToMs(timing.cost.max) / budgetMs) * 100f;

            m_CpuAverage = Mathf.Lerp(m_CpuAverage, Mathf.Clamp(avgLoad, 0f, 1000f), 0.25f);
            m_CpuPeak = Mathf.Clamp(Mathf.Max(m_CpuPeak * 0.98f, maxLoad), 0f, 1000f);
        }

        void OnDisable()
        {
            if (m_Source != null) m_Source.Stop();
            m_CpuAverage = 0f;
            m_CpuPeak = 0f;
            OnDisabled();
        }
    }
}
