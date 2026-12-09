using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using Unity.Profiling;
#if UNITY_EDITOR
using UnityEditor.Profiling;
using UnityEditorInternal;
using UnityEngine.Profiling;
#endif

namespace Convai.Tests.Fixtures.Profiling
{
    // Editor hierarchy GC memory is bytes, unlike AllocationCounter's allocation-event count.
    // This assembly compiles into Play Mode player test builds, so Editor code stays guarded.
    public sealed class AllocationByteMeasurement : IDisposable
    {
        public const int WarmupCalls = 1000;
        public const int MeasuredCalls = 100;

        private readonly Action _positiveControl;
        private readonly int _publishDeadlineMilliseconds;
        private readonly Func<int, bool> _frameFilter;
        private byte[] _retainedControl;
        public long Bytes { get; private set; }
        public IReadOnlyList<long> FrameBytes { get; private set; }
        public IReadOnlyList<double> FrameMilliseconds { get; private set; }
        public IReadOnlyDictionary<string, double> ScopeMilliseconds { get; private set; }
#if UNITY_EDITOR
        private readonly bool _enabled, _editor, _cpu, _memory;
#endif

        public AllocationByteMeasurement(Action positiveControl = null, int publishDeadlineMilliseconds = 60000, Func<int, bool> frameFilter = null)
        {
#if UNITY_EDITOR
            Assert.That(ProfilerDriver.deepProfiling, Is.False, "Allocation guards require Deep Profile disabled.");
            _enabled = ProfilerDriver.enabled;
            _editor = ProfilerDriver.profileEditor;
            _cpu = ProfilerDriver.IsAreaEnabled(ProfilerArea.CPU);
            _memory = ProfilerDriver.IsAreaEnabled(ProfilerArea.Memory);
            _positiveControl = positiveControl ?? AllocateControl;
            _publishDeadlineMilliseconds = publishDeadlineMilliseconds;
            _frameFilter = frameFilter;
            try
            {
                ProfilerDriver.profileEditor = true;
                ProfilerDriver.SetAreaEnabled(ProfilerArea.CPU, true);
                ProfilerDriver.SetAreaEnabled(ProfilerArea.Memory, true);
                ProfilerDriver.enabled = true;
                _positiveControl(); // Warm the control before the caller's normal workload warm-up.
            }
            catch
            {
                Dispose();
                throw;
            }
#else
            Assert.Fail("These byte guards require the Unity Editor hierarchy profiler; unsupported counters must not pass as zero.");
#endif
        }

        public IEnumerator Measure(Action operation) => Capture(operation, 1, null);

        // Warms the operation with WarmupCalls calls, then measures two batches of MeasuredCalls
        // calls each. Bytes holds the second batch.
        public IEnumerator MeasureWarmedCalls(Action<int> operation)
        {
#if UNITY_EDITOR
            // Recording starts at an Editor frame boundary, and an Edit Mode yield is not always a frame.
            int started = ProfilerDriver.lastFrameIndex;
            var clock = Stopwatch.StartNew();
            while (ProfilerDriver.lastFrameIndex < started + 2 && clock.ElapsedMilliseconds < _publishDeadlineMilliseconds)
                yield return null;
#endif
            for (int i = 0; i < WarmupCalls; i++) operation(i);
            Action batch = () =>
            {
                for (int i = 0; i < MeasuredCalls; i++) operation(i);
            };
            yield return Measure(batch);
            yield return Measure(batch);
        }

        // The tag identifies complete recorded frames. Never hold a profiler scope across yields:
        // the scheduler and LateUpdate run outside the test coroutine's call stack.
        public IEnumerator MeasureFrames(int frames, params string[] scopes) => Capture(null, frames, scopes);

        private IEnumerator Capture(Action operation, int frames, string[] scopes)
        {
#if UNITY_EDITOR
            bool completed = false;
            try
            {
                Assert.That(frames, Is.GreaterThan(0));
                Assert.That(operation != null || scopes?.Length > 0, Is.True, "A measured workload scope is required.");
                string prefix = "Convai.Tests.AllocationBytes." + Guid.NewGuid().ToString("N");
                string tagName = prefix + ".Work";
                string controlName = prefix + ".Control";
                var tag = new ProfilerMarker(tagName);
                var control = new ProfilerMarker(controlName);
                string[] targets = operation != null ? new[] { tagName } : scopes;
                FrameBytes = null;
                FrameMilliseconds = null;
                ScopeMilliseconds = null;
                Bytes = -1; // A failed or incomplete batch never leaves a usable zero result.
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                int frameBefore = ProfilerDriver.lastFrameIndex;
                var reader = new FrameReader(frameBefore, frames, tagName, controlName, targets, _frameFilter);
                ProfilerDriver.NewProfilerFrameRecorded += reader.OnFrameRecorded;
                try
                {
                    using (control.Auto()) _positiveControl();
                    for (int i = 0; i < frames; i++)
                    {
                        using (tag.Auto()) operation?.Invoke();
                        if (operation == null) yield return null;
                    }

                    var clock = Stopwatch.StartNew();
                    while (!reader.Complete && reader.Failure == null && clock.ElapsedMilliseconds < _publishDeadlineMilliseconds)
                        yield return null;
                    if (reader.Failure != null) throw reader.Failure;
                    Assert.That(reader.Complete, Is.True,
                        $"Missing allocation frames or control sample: expected {frames} tagged frames. Missing data is not zero. " +
                        $"Read {reader.FramesRead} recorded frames in {clock.ElapsedMilliseconds} ms.");
                    Assert.That(reader.ControlBytes, Is.GreaterThanOrEqualTo(1024L),
                        "The byte reader must detect the retained 1 KiB positive control in every batch.");
                    Bytes = reader.WorkloadBytes;
                    FrameBytes = reader.FrameBytes.ToArray();
                    FrameMilliseconds = reader.FrameMilliseconds.ToArray();
                    ScopeMilliseconds = new Dictionary<string, double>(reader.ScopeMilliseconds);
                    TestContext.WriteLine($"Allocation bytes: frames={frames}; workload={Bytes}; control={reader.ControlBytes}");
                }
                finally
                {
                    ProfilerDriver.NewProfilerFrameRecorded -= reader.OnFrameRecorded;
                }
                completed = true;
            }
            finally
            {
                // A failure in a yielded child iterator may stop Unity's parent coroutine
                // before its using statement is disposed. Restore settings at the failure site.
                if (!completed) Dispose();
            }
#else
            Assert.Fail("Allocation byte measurement requires the Unity Editor hierarchy profiler.");
            yield break;
#endif
        }

#if UNITY_EDITOR
        // Read each frame when published. Polling bounded history can miss an entire burst under load.
        private sealed class FrameReader
        {
            private readonly int _expectedFrames;
            private readonly string _tagName, _controlName;
            private readonly string[] _scopes;
            private readonly Func<int, bool> _frameFilter;
            private readonly Stack<int> _pending = new();
            private readonly List<int> _children = new();
            private int _lastFrame, _taggedFrames, _previousFrame = -1;
            private bool _controlFound;
            internal List<long> FrameBytes { get; } = new();
            internal List<double> FrameMilliseconds { get; } = new();
            internal long WorkloadBytes { get; private set; }
            internal readonly Dictionary<string, double> ScopeMilliseconds = new();
            internal long ControlBytes { get; private set; }
            internal int FramesRead { get; private set; }
            internal Exception Failure { get; private set; }
            internal bool Complete => _taggedFrames == _expectedFrames && _controlFound;

            internal FrameReader(int frameBefore, int expectedFrames, string tagName, string controlName, string[] scopes, Func<int, bool> frameFilter)
            {
                _frameFilter = frameFilter;
                _lastFrame = frameBefore;
                _expectedFrames = expectedFrames;
                _tagName = tagName;
                _controlName = controlName;
                _scopes = scopes;
            }

            internal void OnFrameRecorded(int connectionId, int frame)
            {
                if (frame <= _lastFrame || Failure != null || (_frameFilter != null && !_frameFilter(frame))) return;
                _lastFrame = frame;
                FramesRead++;
                try { ReadFrame(frame); }
                catch (Exception error) { Failure = error; }
            }

            private void ReadFrame(int frame)
            {
                using var view = ProfilerDriver.GetHierarchyFrameDataView(frame, 0,
                    HierarchyFrameDataView.ViewModes.MergeSamplesWithTheSameName,
                    HierarchyFrameDataView.columnGcMemory, false);
                if (view == null || !view.valid) return;
                int tags = 0;
                long frameBytes = 0;
                double frameMilliseconds = 0;
                var found = new bool[_scopes.Length];
                var scopeMilliseconds = new double[_scopes.Length];
                _pending.Push(view.GetRootItemID());
                while (_pending.Count > 0)
                {
                    int item = _pending.Pop();
                    string name = view.GetItemName(item);
                    if (name == _tagName)
                        tags += (int)view.GetItemColumnDataAsDouble(item, HierarchyFrameDataView.columnCalls);
                    if (name == _controlName)
                    {
                        _controlFound = true;
                        ControlBytes += (long)view.GetItemColumnDataAsDouble(item, HierarchyFrameDataView.columnGcMemory);
                    }
                    int index = Array.IndexOf(_scopes, name);
                    if (index >= 0)
                    {
                        found[index] = true;
                        frameBytes += (long)view.GetItemColumnDataAsDouble(item, HierarchyFrameDataView.columnGcMemory);
                        double milliseconds = view.GetItemColumnDataAsDouble(item, HierarchyFrameDataView.columnTotalTime);
                        frameMilliseconds += milliseconds;
                        scopeMilliseconds[index] += milliseconds;
                        continue; // Inclusive GC column: do not double count descendants.
                    }
                    _children.Clear();
                    view.GetItemChildren(item, _children);
                    foreach (int child in _children) _pending.Push(child);
                }
                if (tags == 0) return;
                Assert.That(tags, Is.EqualTo(1), "Each measured frame must have exactly one workload tag.");
                if (_previousFrame >= 0)
                    Assert.That(frame, Is.EqualTo(_previousFrame + 1), "A measured frame was dropped; a partial window cannot pass.");
                _previousFrame = frame;
                for (int i = 0; i < _scopes.Length; i++)
                    Assert.That(found[i], Is.True, $"Missing workload scope '{_scopes[i]}' in measured frame {frame}.");
                for (int i = 0; i < _scopes.Length; i++)
                {
                    ScopeMilliseconds.TryGetValue(_scopes[i], out double prior);
                    ScopeMilliseconds[_scopes[i]] = prior + scopeMilliseconds[i];
                }
                _taggedFrames++;
                WorkloadBytes += frameBytes;
                FrameBytes.Add(frameBytes);
                FrameMilliseconds.Add(frameMilliseconds);
                Assert.That(_taggedFrames, Is.LessThanOrEqualTo(_expectedFrames), "Unexpected extra workload frames.");
            }
        }
#endif

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void AllocateControl() => _retainedControl = new byte[1024];

        public void Dispose()
        {
#if UNITY_EDITOR
            ProfilerDriver.profileEditor = _editor;
            ProfilerDriver.SetAreaEnabled(ProfilerArea.CPU, _cpu);
            ProfilerDriver.SetAreaEnabled(ProfilerArea.Memory, _memory);
            ProfilerDriver.enabled = _enabled;
#endif
            GC.KeepAlive(_retainedControl);
            _retainedControl = null;
        }
    }
}
