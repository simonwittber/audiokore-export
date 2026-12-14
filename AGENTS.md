# Rules
- Do not run tests after making changes that only touch UI code
- Always ask before running tests, unless at the end of a very long (wall time) edit session. User says "test" / "run tests" to authorize.

# Key facts

## What this is
1. Unity package `com.dffrnt.audiokore` (v0.0.1): composes audio engines/instruments from reusable DSP nodes via a small graph DSL. Burst-compiled block kernel, feed-forward DAG, tagged-union node dispatch. Self-contained — DSP deps (Burst 2.0.0, Collections 6.6.0) are copied in, not referenced.
2. Layout: `Runtime/Dsp/` (core nodes), `Runtime/Driver/` (hosting/settings), `Editor/` (UI widgets), `Instruments/<Name>/` (one folder per instrument: GranularTexture, Pad, Slicer, Space, Synth, TimeStretch), `Tests/Editor/`.
3. Instruments are generic over params: `InstrumentSettings<TParams>` with a schema system (`m_Schema` + reflected `CurrentSchema`/`Migrate`) for settings migration. Bump `CurrentSchema` when Params shapes change; flattened fields beat nested structs (a one-field nested struct was called a smell and removed).

## Architecture conventions
4. Params are flat `[Serializable]` structs with `[Range]`/`[Tooltip]`/`[Row]` attributes; `Lerp` is roslyn-generated — don't hand-write it.
5. Always use `[Telemetry]` for modulated Params fields that are used by the UI.
6. UI: `Editor/Widgets/NodeCardBuilder.cs` builds cards; `IsPlainStructField` excludes `[Modulated]` fields so vector pads/sweeps render as leaf rows, never nested cards. Osc selector sits at the top of the engine E card.
7. DSP structs use `fixed` buffers + `AudioMemory` arena allocation (`AllocateArray`/`View`/`GetUnsafePtr`), `Allocate(sampleRate, blockSize, ref memory)` then `Seal()` then `Bind(memory)`; block work starts in `OnBlockStart(in SampleSource)`, samples pulled via `Next(out l, out r)`.
8. Swept params: a `Sweep` field in Params is always modulated by an LFO, always consumed by something, and always writes telemetry. The LFO machinery is roslyn-generated (`LfoStateGenerator`, opt in with `[GenerateLfos]` on the node struct) — never hand-write phase/rand/rng state, the advance/evaluate/apply maths, or the telemetry write. The apply maths and clamp range come from the field's `[Modulated]` attribute (AK0008 fires on a `Sweep` without one), so they can never drift from the UI's swing band. Per route, hand-write only:
   - the Params field with its `[Modulated]` truth;
   - the line that reads the live value (`var live = StepLfos(p, ref telemetry, ref rng, LfoTime.PerSample(sampleRate)); var x = live.x;`);
   - for a derived-base route (note-tracked cutoff, chord-tracked point), the `Apply<Name>(base, p, lfo)` call and a telemetry overwrite.
9. LFO state lives at node level, called from the node's own loop; the root is a node too (its cross-node routes get their own `StepLfos`). The node's xorshift stream stays hand-written (shared with its other randomness) and is handed in by `ref` — per `LfoMath`'s rule that the caller owns everything the maths touches. Granularity is `LfoTime`'s business: `PerSample(sampleRate)`, or `Span(sampleRate, dt, stepsPerSecond)` for per-block/per-frame/clock-synced steps (clock-synced: `dt = stepsPerSecond / sampleRate`). A stopped clock (dt = 0) freezes phases by design.
10. Freeze semantics are hand-guarded where they matter: PolySource steps only while a sweep is live (`cutoff` or `pan` depth != 0) and `m_Core.VoiceCount > 0`; voice/idle fast paths skip `StepLfos` like any other work. A root's `telemetry` is a `NativeReference<Telemetry>` assigned wholesale at block end, so roots get a param-less `StepLfos` and publish the returned `LfoLive` themselves — the generated telemetry write exists only for nodes with a `telemetry` field of their nested `Telemetry` type. Arrays/fixed-buffers of Sweeps (and any layout the generator can't carry) are hand-written; nothing in the current codebase needs that.
11. Analyzer DLLs: `Analyzers/Dffrnt.AudioKore.Analyzers.dll` is built from `Analyzers/src~/Dffrnt.AudioKore.Analyzers` (`dotnet build -c Release`, copy dll+pdb up into `Analyzers/`). Unity picks up a rebuilt DLL only after `AssetDatabase.Refresh()` — sometimes a second refresh; don't mistake a stale generator for a code bug (check `Logs/AssetImportWorkerHW*.log` for `CS8785` generator exceptions).

## Testing & tooling
12. Tests run through AgentBridge MCP via `execute`: `tools.AgentBridge.compile()` then `tools.AgentBridge.run_editor_tests({ assembly: "Dffrnt.AudioKore.Tests.Editor" })` — one run at a time.
13. `tools.AgentBridge.execute_script` runs C# inside a static `Run()` body: no `using` directives, fully qualified type names. Good for fast DSP diagnostics (render N samples, measure mean-|x|, ZCR, ratios; also `UnsafeUtility.SizeOf<T>()` for params sizes) without the test suite.
