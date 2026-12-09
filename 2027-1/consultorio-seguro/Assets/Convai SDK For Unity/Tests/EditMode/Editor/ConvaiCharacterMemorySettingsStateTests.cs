using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.Editor.ConfigurationWindow.Components.Sections.LongTermMemory;
using Convai.Editor.Inspectors;
using Convai.PlatformApi;
using Convai.Tests.EditMode.Fixtures;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Editor
{
    public sealed class ConvaiCharacterMemorySettingsStateTests
    {
        [Test]
        public void InitialState_HasNoSettingsOrPendingLoad()
        {
            using var state = new ConvaiCharacterMemorySettingsState();

            Assert.That(state.Settings, Is.Null);
            Assert.That(state.IsLoading, Is.False);
            Assert.That(state.HasLoaded, Is.False);
            Assert.That(state.Error, Is.Null.Or.Empty);
            Assert.That(state.CanRefresh, Is.False);
        }

        [Test]
        public async Task SetContextAsync_PublishesLoadedSettingsAndRepaints()
        {
            using var calls = new ControlledCalls();
            int repaints = 0;
            using var state = new ConvaiCharacterMemorySettingsState(() => repaints++);

            Task load = state.SetContextAsync("scope", calls.FetchAsync, calls.UpdateAsync);

            Assert.That(state.IsLoading, Is.True);
            Assert.That(calls.Requests, Has.Count.EqualTo(1));
            calls.Requests[0].Complete(true, "optional");
            await Completed(load);

            Assert.That(state.Settings.Enabled, Is.True);
            Assert.That(state.Settings.EndUserIdRequired, Is.False);
            Assert.That(state.HasLoaded, Is.True);
            Assert.That(state.IsLoading, Is.False);
            Assert.That(repaints, Is.GreaterThan(0));
        }

        [Test]
        public async Task UnavailableReason_IsShownWithoutARequest()
        {
            using var calls = new ControlledCalls();
            using var state = new ConvaiCharacterMemorySettingsState();

            await Completed(state.SetContextAsync("scope", calls.FetchAsync, calls.UpdateAsync, "Needs an API key."));

            Assert.That(calls.Requests, Is.Empty);
            Assert.That(state.Error, Is.EqualTo("Needs an API key."));
            Assert.That(state.CanRefresh, Is.False);
            await Completed(state.UpdateAsync(true, null));
            Assert.That(calls.Requests, Is.Empty, "An unavailable context must not write either.");
        }

        [Test]
        public async Task ContextChange_DropsTheOlderResultAndLoadsTheNewOne()
        {
            using var calls = new ControlledCalls();
            using var state = new ConvaiCharacterMemorySettingsState();

            Task first = state.SetContextAsync("character-a", calls.FetchAsync, calls.UpdateAsync);
            Task second = state.SetContextAsync("character-b", calls.FetchAsync, calls.UpdateAsync);

            Assert.That(calls.Requests, Has.Count.EqualTo(2));
            Assert.That(calls.Requests[0].Token.IsCancellationRequested, Is.True);
            calls.Requests[0].Complete(true, null);
            await Completed(first);
            Assert.That(state.Settings, Is.Null, "A result for the previous character must not be shown.");

            calls.Requests[1].Complete(false, null);
            await Completed(second);
            Assert.That(state.IsCurrentContext("character-b"), Is.True);
            Assert.That(state.Settings.Enabled, Is.False);
        }

        [Test]
        public async Task EqualContext_DoesNotLoadAgain()
        {
            using var calls = new ControlledCalls();
            using var state = new ConvaiCharacterMemorySettingsState();
            object context = ("character", "key", "environment");

            Task load = state.SetContextAsync(context, calls.FetchAsync, calls.UpdateAsync);
            calls.Requests[0].Complete(true, null);
            await Completed(load);
            await Completed(state.SetContextAsync(("character", "key", "environment"), calls.FetchAsync,
                calls.UpdateAsync));

            Assert.That(calls.Requests, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task FailedLoad_ShowsTheReasonAndNoSettings()
        {
            using var calls = new ControlledCalls();
            using var state = new ConvaiCharacterMemorySettingsState();

            Task load = state.SetContextAsync("scope", calls.FetchAsync, calls.UpdateAsync);
            calls.Requests[0].Fail(ConvaiMemorySettingsAuthoring.NotEditableError);
            await Completed(load);

            Assert.That(state.Error, Is.EqualTo(ConvaiMemorySettingsAuthoring.NotEditableError));
            Assert.That(state.Settings, Is.Null);
            Assert.That(state.HasLoaded, Is.False);
        }

        [Test]
        public async Task UpdateAsync_KeepsTheShownSettingsWhileSaving_ThenShowsTheResult()
        {
            using var calls = new ControlledCalls();
            using var state = new ConvaiCharacterMemorySettingsState();
            Task load = state.SetContextAsync("scope", calls.FetchAsync, calls.UpdateAsync);
            calls.Requests[0].Complete(true, "mandate");
            await Completed(load);

            Task save = state.UpdateAsync(null, false);

            Assert.That(calls.Requests, Has.Count.EqualTo(2));
            Assert.That(calls.Requests[1].Enabled, Is.Null);
            Assert.That(calls.Requests[1].EndUserIdRequired, Is.False);
            Assert.That(state.IsSaving, Is.True);
            Assert.That(state.Settings.EndUserIdRequired, Is.True);
            calls.Requests[1].Complete(true, "optional");
            await Completed(save);

            Assert.That(state.IsSaving, Is.False);
            Assert.That(state.Settings.EndUserIdRequired, Is.False);
        }

        [Test]
        public async Task FailedUpdate_KeepsTheShownSettingsAndReportsTheError()
        {
            using var calls = new ControlledCalls();
            using var state = new ConvaiCharacterMemorySettingsState();
            Task load = state.SetContextAsync("scope", calls.FetchAsync, calls.UpdateAsync);
            calls.Requests[0].Complete(false, null);
            await Completed(load);

            Task save = state.UpdateAsync(true, null);
            calls.Requests[1].Fail("The service could not be reached.");
            await Completed(save);

            Assert.That(state.Settings.Enabled, Is.False);
            Assert.That(state.Error, Is.EqualTo("The service could not be reached."));
        }

        private static Task Completed(Task task) =>
            AsyncTestDeadline.WithinAsync(task, "The controlled memory-settings operation must complete.");

        private sealed class ControlledCalls : IDisposable
        {
            public readonly List<PendingCall> Requests = new();

            public Task<ConvaiMemorySettingsSnapshot> FetchAsync(CancellationToken token) =>
                Add(new PendingCall(token, null, null));

            public Task<ConvaiMemorySettingsSnapshot> UpdateAsync(bool? enabled, bool? endUserIdRequired,
                CancellationToken token) => Add(new PendingCall(token, enabled, endUserIdRequired));

            private Task<ConvaiMemorySettingsSnapshot> Add(PendingCall call)
            {
                Requests.Add(call);
                return call.Task;
            }

            public void Dispose()
            {
                foreach (PendingCall call in Requests) call.Dispose();
            }
        }

        private sealed class PendingCall : IDisposable
        {
            private readonly TaskCompletionSource<ConvaiMemorySettingsSnapshot> _source =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

            public PendingCall(CancellationToken token, bool? enabled, bool? endUserIdRequired)
            {
                Token = token;
                Enabled = enabled;
                EndUserIdRequired = endUserIdRequired;
            }

            public CancellationToken Token { get; }
            public bool? Enabled { get; }
            public bool? EndUserIdRequired { get; }
            public Task<ConvaiMemorySettingsSnapshot> Task => _source.Task;

            public void Complete(bool enabled, string endUserMode) =>
                _source.TrySetResult(ConvaiMemorySettingsSnapshot.From(
                    new MemorySettings(enabled) { EndUserMode = endUserMode }));

            public void Fail(string error) => _source.TrySetResult(ConvaiMemorySettingsSnapshot.Failed(error));

            public void Dispose() => _source.TrySetCanceled();
        }
    }
}
