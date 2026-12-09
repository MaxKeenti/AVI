using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Convai.CoreApi;
using Convai.Domain.Abstractions;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Embodiment.Semantics;
using Convai.Domain.Errors;
using Convai.Api.Transport;
using Convai.Runtime;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Components;
using Convai.Runtime.Configuration;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.DynamicContext;
using Convai.Runtime.NarrativeDesign;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Models;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Session;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Protocol;
using Convai.Runtime.Room;
using Convai.Domain.Types;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Runtime
{
    public sealed class CharacterVersionConnectionTests
    {
        private const string BaseId = "00000000-0000-4000-8000-000000000001";
        private const string OtherId = "00000000-0000-4000-8000-000000000002";
        private const string CaseId = "abcdef01-abcd-4000-8000-abcdef012345";
        private const string UpperCaseId = "ABCDEF01-ABCD-4000-8000-ABCDEF012345";
        private const string ServiceScope = "service-scope";
        private readonly List<GameObject> _objects = new();
        private QuietConsole _quiet;

        // Characters are created without a ConvaiManager, so ConvaiCharacter.OnValidate warns.
        [SetUp]
        public void SetUp() => _quiet = QuietConsole.HideWarnings();

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject value in _objects)
                if (value != null) Object.DestroyImmediate(value);
            _objects.Clear();
            _quiet.Dispose();
        }

        [TestCase("live")]
        [TestCase("1.2")]
        [TestCase("1.2.3")]
        public async Task SingleCharacter_UsesSelectedWireReference_AndRetainsBaseIdentity(string selector)
        {
            var agent = new VersionedAgent { CharacterReference = selector == "live" ? BaseId : BaseId + "-" + selector };
            var harness = new Harness(agent);

            Assert.That((await harness.Connect()).Succeeded, Is.True);

            Assert.That(harness.Controller.Last.BaseCharacterId, Is.EqualTo(BaseId));
            Assert.That(harness.Controller.Last.WireCharacterId, Is.EqualTo(agent.CharacterReference));
            Assert.That(harness.Context.CharacterId, Is.EqualTo(BaseId));
            Assert.That(harness.Context.CharacterReference, Is.EqualTo(agent.CharacterReference));
            Assert.That(harness.DiagnosticCharacterId, Is.EqualTo(BaseId));
        }

        [TestCase(true, false)]
        [TestCase(true, true)]
        [TestCase(false, false)]
        [TestCase(false, true)]
        public async Task AccountOrEnvironmentChangeIsolatesAutomaticAndExplicitResume(bool account, bool explicitResume)
        {
            var harness = new Harness(BareAgent())
            {
                DeveloperNamespace = "account-a", ResumeEnvironment = "production",
                Invocation = new RoomSessionConnectOptions { EndUserId = "user" }
            };
            Assert.That((await harness.Connect()).Succeeded, Is.True);
            string key = harness.Persistence.LastSavedKey;
            string session = harness.Context.CharacterSessionId;
            harness.Context = harness.Context.WithDisconnection(DateTime.UtcNow);
            if (account) harness.DeveloperNamespace = "account-b";
            else harness.ResumeEnvironment = "staging";
            harness.Invocation = new RoomSessionConnectOptions { EndUserId = "user", CharacterSessionId = explicitResume ? session : null };
            RoomConnectionAttemptResult result = await harness.Connect();
            Assert.That(result.Succeeded, Is.EqualTo(!explicitResume));
            if (explicitResume) Assert.That(harness.Controller.Attempts.Count, Is.EqualTo(1));
            else
            {
                Assert.That(harness.Controller.Last.Options.IsJoinRequest, Is.False);
                Assert.That(harness.Controller.Last.StoredSessionId, Is.Null);
                Assert.That(harness.Persistence.LastSavedKey, Is.Not.EqualTo(key));
            }
        }

        [Test]
        public async Task ScopedContextCarriesProvenanceIntoANewAdapterAndItsCopies()
        {
            var first = new Harness(BareAgent()) { Invocation = new RoomSessionConnectOptions { EndUserId = "user-a" } };
            Assert.That((await first.Connect()).Succeeded, Is.True);
            ConnectionContext context = first.Context.WithDisconnection(DateTime.UtcNow);
            string scope = context.ResumeIdentityScope;
            Assert.That(scope, Has.Length.EqualTo(64));
            Assert.That(context.WithoutRoom().ResumeIdentityScope, Is.EqualTo(scope));
            Assert.That(context.WithoutResume().ResumeIdentityScope, Is.EqualTo(scope));
            var second = new Harness(BareAgent()) { Context = context, Invocation = new RoomSessionConnectOptions { EndUserId = "user-b", CharacterSessionId = context.CharacterSessionId } };
            Assert.That((await second.Connect()).Succeeded, Is.False);
            Assert.That(second.Controller.Attempts, Is.Empty);
            second.Invocation = new RoomSessionConnectOptions { EndUserId = "user-b", CharacterSessionId = "unknown-external-session" };
            Assert.That((await second.Connect()).Succeeded, Is.True, "Unknown explicit IDs remain backend-validated.");
        }

        [Test]
        public void ServiceScopeUsesOriginAndSafeLabelsWithoutUrlCredentials()
        {
            string first = SessionResumeScope.CreateServiceScope("https://user:password@CORE.convai.com:443/connect?token=secret#secret", "production", "account-label");
            string second = SessionResumeScope.CreateServiceScope("https://core.convai.com/other-route", "production", "account-label");
            Assert.That(first, Is.EqualTo(second));
            Assert.That(first, Has.Length.EqualTo(64));
            Assert.That(first, Does.Not.Contain("password").And.Not.Contain("secret").And.Not.Contain("account-label"));
            Assert.That(SessionResumeScope.CreatePersistenceKey(BaseId, "user", first, new RoomConnectRequest("audio", null, BaseId)), Does.StartWith("convai-session-v3:"));
            Assert.Throws<ArgumentException>(() => SessionResumeScope.CreatePersistenceKey(BaseId, "user", null, new RoomConnectRequest("audio", null, BaseId)));
        }

        [Test]
        public async Task ExplicitSessionKnownToAnotherEndUserIsRejectedBeforeController()
        {
            var harness = new Harness(BareAgent()) { Invocation = new RoomSessionConnectOptions { EndUserId = "user-a" } };
            Assert.That((await harness.Connect()).Succeeded, Is.True);
            string session = harness.Context.CharacterSessionId;
            harness.Context = harness.Context.WithDisconnection(DateTime.UtcNow);
            harness.Invocation = new RoomSessionConnectOptions { EndUserId = "user-b", CharacterSessionId = session };
            RoomConnectionAttemptResult result = await harness.Connect();
            Assert.That(result.Succeeded, Is.False);
            Assert.That(harness.Controller.Attempts.Count, Is.EqualTo(1));
            Assert.That(result.Failure.Message, Does.Contain("different identity"));
        }

        [Test]
        public async Task ApiOriginChangeStartsFreshAndUsesAnotherPersistenceKey()
        {
            var harness = new Harness(BareAgent()) { Invocation = new RoomSessionConnectOptions { EndUserId = "user" } };
            Assert.That((await harness.Connect()).Succeeded, Is.True);
            string originalKey = harness.Persistence.LastSavedKey;
            harness.Context = harness.Context.WithDisconnection(DateTime.UtcNow);
            harness.CoreUrl = "https://beta-core.convai.com/connect";
            Assert.That((await harness.Connect()).Succeeded, Is.True);
            Assert.That(harness.Controller.Last.Options.IsJoinRequest, Is.False);
            Assert.That(harness.Controller.Last.StoredSessionId, Is.Null);
            Assert.That(harness.Persistence.LastSavedKey, Is.Not.EqualTo(originalKey));
        }

        [Test]
        public async Task ForgetSavedSession_DeletesTheSessionSavedUnderItsScopedKey()
        {
            var harness = new Harness(BareAgent());
            Assert.That((await harness.Connect()).Succeeded, Is.True);
            string savedKey = harness.Persistence.LastSavedKey;
            Assert.That(harness.Persistence.HasSession(savedKey), Is.True);

            harness.Adapter.ForgetSavedSession(BaseId);

            Assert.That(harness.Persistence.HasSession(savedKey), Is.False,
                "a connect loads the saved session by its scoped key, not by the character id");
        }

        [Test]
        public async Task CustomAgentWithoutVersionSource_KeepsBareWireAndSessionScope()
        {
            var harness = new Harness(BareAgent());

            Assert.That((await harness.Connect()).Succeeded, Is.True);

            Assert.That(harness.Controller.Last.WireCharacterId, Is.EqualTo(BaseId));
            RoomConnectRequest options = harness.Controller.Last.Options;
            Assert.That(options.CharacterReference, Is.Null);
            Assert.That(harness.Persistence.LastSavedKey,
                Is.EqualTo(SessionResumeScope.CreatePersistenceKey(BaseId, null, options.ResumeServiceScope, options)));
        }

        [Test]
        public void PersistenceScope_IsolatesLiveSpecificAndUnspecifiedSelections()
        {
            var keys = new HashSet<string>();
            foreach (string reference in new[] { null, BaseId, BaseId + "-1.0", BaseId + "-2.0" })
            {
                var options = new RoomConnectRequest("audio", null, BaseId, characterReference: reference);
                Assert.That(keys.Add(SessionResumeScope.CreatePersistenceKey(BaseId, "user", ServiceScope, options)), Is.True);
            }
        }

        [TestCase(UpperCaseId, CaseId, true)]
        [TestCase(CaseId, CaseId, true)]
        [TestCase(null, null, true)]
        [TestCase(null, CaseId, false)]
        [TestCase(UpperCaseId + "-1.0", CaseId + "-1.0", false)]
        [TestCase(CaseId + "-Release", CaseId + "-release", false)]
        [TestCase(CaseId + "-1.0", CaseId + "-1.0", true)]
        [TestCase(" " + UpperCaseId, " " + CaseId, false)]
        [TestCase("{" + UpperCaseId + "}", "{" + CaseId + "}", false)]
        public void ReferenceComparison_OnlyBareUuidsIgnoreCase(string first, string second, bool expected)
        {
            Assert.That(SessionResumeScope.CharacterReferencesMatch(first, second), Is.EqualTo(expected));
        }

        [TestCase(UpperCaseId, CaseId, true)]
        [TestCase(null, CaseId, false)]
        [TestCase(UpperCaseId + "-1.0", CaseId + "-1.0", false)]
        [TestCase(CaseId + "-Release", CaseId + "-release", false)]
        public void PersistenceScope_NormalizesOnlyBareReferenceCasing(string first, string second, bool sameKey)
        {
            var firstOptions = new RoomConnectRequest("audio", null, BaseId, characterReference: first);
            var secondOptions = new RoomConnectRequest("audio", null, BaseId, characterReference: second);

            string firstKey = SessionResumeScope.CreatePersistenceKey(UpperCaseId, "user", ServiceScope, firstOptions);
            string secondKey = SessionResumeScope.CreatePersistenceKey(UpperCaseId, "user", ServiceScope, secondOptions);

            Assert.That(string.Equals(firstKey, secondKey, StringComparison.Ordinal), Is.EqualTo(sameKey));
            Assert.That(firstOptions.CharacterReference, Is.EqualTo(first), "Hashing must not alter wire references.");
            Assert.That(secondOptions.CharacterReference, Is.EqualTo(second));
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public async Task LiveReferenceCasingChange_PreservesKnownComponentSessionAndRoom(
            bool roster, bool explicitSession)
        {
            ConvaiCharacter character = CreateObject("LiveCasingResume").AddComponent<ConvaiCharacter>();
            SetField(character, "_characterId", UpperCaseId);
            SetField(character, "_enableSessionResume", true);
            const string endUserId = "live-casing-resume-user";
            var harness = new Harness(character)
            {
                Invocation = new RoomSessionConnectOptions { EndUserId = endUserId }
            };
            if (roster)
                harness.Characters = new IConvaiCharacterAgent[] { character, BareAgent() };
            RoomConnectionAttemptResult initialResult = await harness.Connect();
            Assert.That(initialResult.Succeeded, Is.True, initialResult.Failure.Message);
            string previousSession = character.CharacterSessionId;
            harness.Context = harness.Context.WithDisconnection(DateTime.UtcNow);

            // The inspector saves the API's lowercase current.reference after the first Live connection.
            SetField(character, "_characterVersionReference", CaseId);
            if (explicitSession)
                harness.Invocation = new RoomSessionConnectOptions
                {
                    EndUserId = endUserId, CharacterSessionId = previousSession
                };
            harness.Controller.OnAttempt = _ =>
            {
                Assert.That(character.CharacterSessionId, Is.EqualTo(previousSession));
                return RoomConnectionAttemptResult.Success();
            };

            RoomConnectionAttemptResult result = await harness.Connect();

            Assert.That(result.Succeeded, Is.True, result.Failure.Message);
            Assert.That(harness.Controller.Last.Options.IsJoinRequest, Is.True);
            Assert.That(harness.Controller.Last.StoredSessionId, Is.EqualTo(previousSession));
            Assert.That(harness.Context.CharacterReference, Is.EqualTo(CaseId));
            if (roster)
            {
                Assert.That(harness.Controller.Last.Options.CharacterRoster[0].CharacterSessionId,
                    Is.EqualTo(previousSession));
                Assert.That(harness.Controller.Last.Options.CharacterRoster[0].CharacterId,
                    Is.EqualTo(UpperCaseId));
            }
            else
            {
                Assert.That(harness.Controller.Last.WireCharacterId, Is.EqualTo(CaseId));
                Assert.That(harness.Controller.Last.BaseCharacterId, Is.EqualTo(UpperCaseId));
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task RecreatedAdapter_LiveReferenceCasingChange_PreservesContextSession(bool explicitSession)
        {
            var agent = new VersionedAgent { CharacterId = UpperCaseId, CharacterReference = CaseId };
            var harness = new Harness(agent)
            {
                Context = new ConnectionContext("previous-room", "previous-session", "room-session", UpperCaseId,
                    DateTime.UtcNow, DateTime.UtcNow, UpperCaseId, null)
            };
            if (explicitSession)
                harness.Invocation = new RoomSessionConnectOptions { CharacterSessionId = "previous-session" };

            RoomConnectionAttemptResult result = await harness.Connect();

            Assert.That(result.Succeeded, Is.True, result.Failure.Message);
            Assert.That(harness.Controller.Last.Options.IsJoinRequest, Is.True);
            Assert.That(harness.Controller.Last.StoredSessionId, Is.EqualTo("previous-session"));
            Assert.That(harness.Controller.Last.WireCharacterId, Is.EqualTo(CaseId));
        }

        [Test]
        public async Task LiveReferenceCasingChange_ResumesPersistedSessionWithoutRoomContext()
        {
            var agent = new VersionedAgent { CharacterId = UpperCaseId, CharacterReference = UpperCaseId };
            var harness = new Harness(agent);
            Assert.That((await harness.Connect()).Succeeded, Is.True);
            string persistenceKey = harness.Persistence.LastSavedKey;
            harness.Context = ConnectionContext.Empty;
            agent.CharacterReference = CaseId;

            Assert.That((await harness.Connect()).Succeeded, Is.True);

            Assert.That(harness.Controller.Last.Options.IsJoinRequest, Is.False);
            Assert.That(harness.Controller.Last.StoredSessionId, Is.EqualTo("character-session-1"));
            Assert.That(harness.Persistence.LastSavedKey, Is.EqualTo(persistenceKey));
            Assert.That(harness.Controller.Last.WireCharacterId, Is.EqualTo(CaseId));
        }

        [TestCase(UpperCaseId + "-release", CaseId + "-release")]
        [TestCase(CaseId + "-Release", CaseId + "-release")]
        public async Task PinnedReferenceCasingChange_StillRejectsKnownExplicitSession(string first, string second)
        {
            var agent = new VersionedAgent { CharacterId = CaseId, CharacterReference = first };
            var harness = new Harness(agent);
            Assert.That((await harness.Connect()).Succeeded, Is.True);
            Assert.That(harness.Controller.Last.WireCharacterId, Is.EqualTo(first));
            agent.CharacterReference = second;
            harness.Invocation = new RoomSessionConnectOptions { CharacterSessionId = "character-session-1" };

            RoomConnectionAttemptResult result = await harness.Connect();

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Failure.Message, Does.Contain("different character version"));
            Assert.That(harness.Controller.Attempts.Count, Is.EqualTo(1));
        }

        [Test]
        public async Task SameSelection_RejoinsRoom_AndResumesSession()
        {
            var agent = new VersionedAgent();
            var harness = new Harness(agent);
            Assert.That((await harness.Connect()).Succeeded, Is.True);
            harness.Context = harness.Context.WithDisconnection(DateTime.UtcNow);

            Assert.That((await harness.Connect()).Succeeded, Is.True);

            Assert.That(harness.Controller.Last.Options.IsJoinRequest, Is.True);
            Assert.That(harness.Controller.Last.StoredSessionId, Is.EqualTo("character-session-1"));
            Assert.That(harness.Controller.Last.WireCharacterId, Is.EqualTo(agent.CharacterReference));
        }

        [Test]
        public async Task ChangedSelection_CreatesNewRoomAndScopedSession_ThenCanResumeOriginalSelection()
        {
            var agent = new VersionedAgent();
            var harness = new Harness(agent);
            Assert.That((await harness.Connect()).Succeeded, Is.True);
            string liveKey = harness.Persistence.LastSavedKey;
            harness.Context = harness.Context.WithDisconnection(DateTime.UtcNow);
            agent.CharacterReference = BaseId + "-2.0";

            Assert.That((await harness.Connect()).Succeeded, Is.True);

            Assert.That(harness.Controller.Last.Options.IsJoinRequest, Is.False);
            Assert.That(harness.Controller.Last.StoredSessionId, Is.Null);
            Assert.That(harness.Persistence.LastSavedKey, Is.Not.EqualTo(liveKey));
            harness.Context = harness.Context.WithDisconnection(DateTime.UtcNow);
            agent.CharacterReference = BaseId;

            Assert.That((await harness.Connect()).Succeeded, Is.True);
            Assert.That(harness.Controller.Last.Options.IsJoinRequest, Is.False);
            Assert.That(harness.Controller.Last.StoredSessionId, Is.EqualTo("character-session-1"));
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task ChangedCharacterId_CreatesNewRoom_WithoutThePreviousCharactersSession(bool reportsSelection)
        {
            TestCharacterAgent agent = reportsSelection ? new VersionedAgent() : BareAgent();
            var harness = new Harness(agent);
            Assert.That((await harness.Connect()).Succeeded, Is.True);
            harness.Context = harness.Context.WithDisconnection(DateTime.UtcNow);
            agent.CharacterId = OtherId;
            if (agent is VersionedAgent versioned)
                versioned.CharacterReference = OtherId;

            Assert.That((await harness.Connect()).Succeeded, Is.True);

            Assert.That(harness.Controller.Last.Options.IsJoinRequest, Is.False,
                "the remembered room belongs to the previous character");
            Assert.That(harness.Controller.Last.StoredSessionId, Is.Null,
                "the previous character's conversation must not be resumed as this one's");
            Assert.That(harness.Controller.Last.BaseCharacterId, Is.EqualTo(OtherId));
            Assert.That(harness.Context.CharacterId, Is.EqualTo(OtherId));
        }

        [Test]
        public async Task ClientEndedSession_ChangedCharacterId_WithoutSelection_DoesNotResumePreviousSession()
        {
            var agent = BareAgent();
            var harness = new Harness(agent);
            Assert.That((await harness.Connect()).Succeeded, Is.True);
            // What a client-initiated disconnect leaves: no room, but the character session id is kept.
            harness.Context = harness.Context.WithoutRoom();
            agent.CharacterId = OtherId;

            Assert.That((await harness.Connect()).Succeeded, Is.True);

            Assert.That(harness.Controller.Last.Options.IsJoinRequest, Is.False);
            Assert.That(harness.Controller.Last.StoredSessionId, Is.Null,
                "the previous character's conversation must not be resumed as this one's");
            Assert.That(harness.Controller.Last.BaseCharacterId, Is.EqualTo(OtherId));
        }

        [Test]
        public async Task SameCharacterIdInAnotherCase_WithoutSelection_RejoinsRoom_AndResumesSession()
        {
            var agent = BareAgent(CaseId);
            var harness = new Harness(agent);
            Assert.That((await harness.Connect()).Succeeded, Is.True);
            harness.Context = harness.Context.WithDisconnection(DateTime.UtcNow);
            agent.CharacterId = UpperCaseId;

            Assert.That((await harness.Connect()).Succeeded, Is.True);

            Assert.That(harness.Controller.Last.Options.IsJoinRequest, Is.True);
            Assert.That(harness.Controller.Last.StoredSessionId, Is.EqualTo("character-session-1"));
        }

        [Test]
        public async Task RecreatedAdapter_RespectsContextVersionProvenance()
        {
            var harness = new Harness(new VersionedAgent { CharacterReference = BaseId + "-2.0" })
            {
                Context = PreviousContext(BaseId + "-1.0")
            };

            Assert.That((await harness.Connect()).Succeeded, Is.True);

            Assert.That(harness.Controller.Last.Options.IsJoinRequest, Is.False);
            Assert.That(harness.Controller.Last.StoredSessionId, Is.Null);
        }

        [Test]
        public async Task ChangedSelection_RejectsKnownExplicitSession_ButAllowsUnknownExplicitSession()
        {
            var agent = new VersionedAgent();
            var harness = new Harness(agent);
            Assert.That((await harness.Connect()).Succeeded, Is.True);
            agent.CharacterReference = BaseId + "-2.0";
            harness.Invocation = new RoomSessionConnectOptions { CharacterSessionId = "character-session-1" };

            RoomConnectionAttemptResult rejected = await harness.Connect();

            Assert.That(rejected.Succeeded, Is.False);
            Assert.That(rejected.Failure.Message, Does.Contain("different character version"));
            Assert.That(harness.Controller.Attempts.Count, Is.EqualTo(1));
            harness.Invocation = new RoomSessionConnectOptions { CharacterSessionId = "external-session" };
            Assert.That((await harness.Connect()).Succeeded, Is.True);
            Assert.That(harness.Controller.Last.StoredSessionId, Is.EqualTo("external-session"));
            Assert.That(harness.Controller.Last.Options.IsJoinRequest, Is.False);
        }

        [Test]
        public async Task ComponentSelectionChange_ClearsOldSession_ButKeepsFirstUseSuppliedSession()
        {
            ConvaiCharacter character = CreateObject("VersionedCharacter").AddComponent<ConvaiCharacter>();
            SetField(character, "_characterId", BaseId);
            SetField(character, "_enableSessionResume", true);
            var harness = new Harness(character)
            {
                Invocation = new RoomSessionConnectOptions { CharacterSessionId = "manual-first-use-session" }
            };
            Assert.That((await harness.Connect()).Succeeded, Is.True);
            Assert.That(harness.Controller.Last.StoredSessionId, Is.EqualTo("manual-first-use-session"));
            harness.Invocation = null;
            SetField(character, "_characterVersionMode", ConvaiCharacterVersionMode.Specific);
            SetField(character, "_characterVersion", "2.0");
            SetField(character, "_characterVersionReference", BaseId + "-api-release-reference");
            harness.Controller.OnAttempt = _ =>
            {
                Assert.That(character.CharacterSessionId, Is.Empty);
                return RoomConnectionAttemptResult.Success();
            };

            Assert.That((await harness.Connect()).Succeeded, Is.True);

            Assert.That(harness.Controller.Last.StoredSessionId, Is.Null);
            Assert.That(harness.Controller.Last.WireCharacterId, Is.EqualTo(BaseId + "-api-release-reference"));
            Assert.That(character.CharacterSessionId, Is.EqualTo("character-session-2"));
        }

        [Test]
        public async Task KnownOlderExplicitSession_IsRejectedEvenAfterCurrentSelectionAlreadyConnected()
        {
            var agent = new VersionedAgent();
            var harness = new Harness(agent);
            Assert.That((await harness.Connect()).Succeeded, Is.True);
            agent.CharacterReference = BaseId + "-2.0";
            Assert.That((await harness.Connect()).Succeeded, Is.True);
            harness.Invocation = new RoomSessionConnectOptions { CharacterSessionId = "character-session-1" };

            RoomConnectionAttemptResult result = await harness.Connect();

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Failure.Message, Does.Contain("different character version"));
            Assert.That(harness.Controller.Attempts.Count, Is.EqualTo(2));
        }

        [Test]
        public async Task RetryAndJoinFallback_FreezeReferenceDespiteSelectionMutation_AndPersistAttemptedSelection()
        {
            var agent = new VersionedAgent();
            var harness = new Harness(agent)
            {
                Context = PreviousContext(agent.CharacterReference),
                Invocation = new RoomSessionConnectOptions { MaxNumParticipants = 4 }
            };
            harness.Controller.OnAttempt = attempt =>
            {
                if (attempt != 1) return RoomConnectionAttemptResult.Success();
                agent.CharacterReference = BaseId + "-2.0";
                return RoomConnectionAttemptResult.Fail(ConnectionFailure.FromException(
                    new TimeoutException("test timeout"), SessionErrorCodes.ConnectionFailed,
                    "test timeout", SessionErrorStage.Runtime, true));
            };

            Assert.That((await harness.Connect()).Succeeded, Is.True);

            Assert.That(harness.Controller.Attempts.Count, Is.EqualTo(2));
            Assert.That(harness.Controller.Attempts[0].Options.IsJoinRequest, Is.True);
            Assert.That(harness.Controller.Attempts[1].Options.IsJoinRequest, Is.False);
            foreach (Attempt attempt in harness.Controller.Attempts)
                Assert.That(attempt.WireCharacterId, Is.EqualTo(BaseId));
            Assert.That(harness.Context.CharacterReference, Is.EqualTo(BaseId));
            var liveOptions = new RoomConnectRequest("audio", null, BaseId, characterReference: BaseId);
            string liveScope = SessionResumeScope.CreateServiceScope(harness.CoreUrl, null, null);
            Assert.That(harness.Persistence.LastSavedKey,
                Is.EqualTo(SessionResumeScope.CreatePersistenceKey(BaseId, null, liveScope, liveOptions)));
            harness.Controller.OnAttempt = null;
            Assert.That((await harness.Connect()).Succeeded, Is.True);
            Assert.That(harness.Controller.Last.WireCharacterId, Is.EqualTo(BaseId + "-2.0"));
            Assert.That(harness.Controller.Last.StoredSessionId, Is.Null);
            Assert.That(harness.Controller.Last.Options.IsJoinRequest, Is.False);
        }

        [Test]
        public async Task RejoinWithoutSpawn_ReportsEachAttemptsJoinToReadiness()
        {
            var agent = new VersionedAgent();
            var harness = new Harness(agent)
            {
                Context = PreviousContext(agent.CharacterReference),
                Policy = new ReconnectPolicy(spawnAgentOnRejoin: false)
            };
            harness.Controller.OnAttempt = attempt => attempt != 1
                ? RoomConnectionAttemptResult.Success()
                : RoomConnectionAttemptResult.Fail(ConnectionFailure.FromException(
                    new TimeoutException("test timeout"), SessionErrorCodes.ConnectionFailed,
                    "test timeout", SessionErrorStage.Runtime, true));

            Assert.That((await harness.Connect()).Succeeded, Is.True);

            // The rejoin reaches the running agent; the fallback creates a room and spawns one.
            Assert.That(harness.JoinsRunningAgent, Is.EqualTo(new[] { true, false }));
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public async Task LiveRosterReconnect_PreservesKnownSession_ForImplicitAndExplicitResume(
            bool startWithRoster, bool explicitSession)
        {
            ConvaiCharacter character = CreateObject("LiveResumeCharacter").AddComponent<ConvaiCharacter>();
            SetField(character, "_characterId", BaseId);
            SetField(character, "_enableSessionResume", true);
            var roster = new IConvaiCharacterAgent[]
            {
                character, BareAgent("00000000-0000-4000-8000-000000000002")
            };
            const string endUserId = "live-roster-resume-user";
            var harness = new Harness(character)
            {
                Invocation = new RoomSessionConnectOptions { EndUserId = endUserId }
            };
            if (startWithRoster) harness.Characters = roster;
            RoomConnectionAttemptResult initialResult = await harness.Connect();
            Assert.That(initialResult.Succeeded, Is.True, initialResult.Failure.Message);
            string previousSession = character.CharacterSessionId;
            Assert.That(previousSession, Is.EqualTo("character-session-1"));

            harness.Context = harness.Context.WithDisconnection(DateTime.UtcNow);
            harness.Characters = roster;
            if (explicitSession)
                harness.Invocation = new RoomSessionConnectOptions
                {
                    EndUserId = endUserId, CharacterSessionId = previousSession
                };
            harness.Controller.OnAttempt = _ =>
            {
                Assert.That(character.CharacterSessionId, Is.EqualTo(previousSession),
                    "Building a Live roster must not clear a session for the same reference.");
                return RoomConnectionAttemptResult.Success();
            };

            RoomConnectionAttemptResult result = await harness.Connect();

            Assert.That(result.Succeeded, Is.True, result.Failure.Message);
            Assert.That(harness.Controller.Attempts.Count, Is.EqualTo(2));
            Assert.That(harness.Controller.Last.Options.CharacterRoster[0].CharacterSessionId,
                Is.EqualTo(previousSession));
        }

        [Test]
        public async Task RosterCreate_SendsSuppliedSessionIdsForOtherMembers()
        {
            ConvaiCharacter character = CreateObject("RosterSessionCharacter").AddComponent<ConvaiCharacter>();
            SetField(character, "_characterId", BaseId);
            const string memberId = "00000000-0000-4000-8000-000000000002";
            var harness = new Harness(character)
            {
                Characters = new IConvaiCharacterAgent[] { character, BareAgent(memberId) },
                Invocation = new RoomSessionConnectOptions
                {
                    EndUserId = "roster-user",
                    CharacterSessionId = "active-session",
                    RosterCharacterSessionIds = new Dictionary<string, string> { [memberId] = "member-session" }
                }
            };

            RoomConnectionAttemptResult result = await harness.Connect();

            Assert.That(result.Succeeded, Is.True, result.Failure.Message);
            Assert.That(harness.Controller.Last.Options.CharacterRoster[0].CharacterSessionId,
                Is.EqualTo("active-session"));
            Assert.That(harness.Controller.Last.Options.CharacterRoster[1].CharacterSessionId,
                Is.EqualTo("member-session"));
        }

        [Test]
        public async Task RefusedRosterResumeUsesTheTrimmedWireIdentity()
        {
            var character = BareAgent();
            const string paddedMember = " member ";
            var harness = new Harness(character)
            {
                Characters = new IConvaiCharacterAgent[] { character, BareAgent(paddedMember) },
                Invocation = new RoomSessionConnectOptions
                {
                    EndUserId = "roster-user", CharacterSessionId = "active-session",
                    RosterCharacterSessionIds = new Dictionary<string, string> { [paddedMember] = "member-session" }
                }
            };
            harness.Controller.OnAttempt = attempt => attempt == 1
                ? RoomConnectionAttemptResult.Fail(ConnectionFailure.Create(SessionErrorCodes.ConnectionFailed,
                    "Refused resume", SessionErrorStage.Runtime, httpStatusCode: 403))
                : RoomConnectionAttemptResult.Success();

            RoomConnectionAttemptResult result = await harness.Connect();

            Assert.That(result.Succeeded, Is.True, result.Failure.Message);
            Assert.That(harness.Controller.Attempts.Count, Is.EqualTo(2));
            Assert.That(harness.Controller.Attempts[0].Options.CharacterRoster[1].CharacterSessionId,
                Is.EqualTo("member-session"));
            Assert.That(harness.Controller.Attempts[1].Options.CharacterRoster[0].CharacterSessionId,
                Is.EqualTo("active-session"));
            Assert.That(harness.Controller.Attempts[1].Options.CharacterRoster[1].CharacterSessionId, Is.Null,
                "The old transport trimmed the roster identity before matching explicit resume-map keys.");
        }

        [TestCase("1.0")]
        [TestCase("released-reference")]
        public async Task InitialRoster_RejectsPinnedSelectionsBeforeController(string selector)
        {
            var agent = new VersionedAgent { CharacterReference = BaseId + "-" + selector };
            var harness = new Harness(agent)
            {
                Characters = new IConvaiCharacterAgent[] { agent, BareAgent("second-character") }
            };

            RoomConnectionAttemptResult result = await harness.Connect();

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.Failure.Message, Does.Contain("single-character connection"));
            Assert.That(harness.Controller.Attempts, Is.Empty);
        }

        [TestCase("1.0")]
        [TestCase("released-reference")]
        public async Task DynamicRoster_RejectsPinnedSelectionsBeforeSessionOrNetwork(string selector)
        {
            ConvaiRoomManager manager = CreateObject("VersionedRosterManager").AddComponent<ConvaiRoomManager>();
            var agent = new VersionedAgent { CharacterReference = BaseId + "-" + selector };

            ConvaiOperationException error = await AsyncTestDeadline.ThrowsWithinAsync<ConvaiOperationException>(
                manager.AddCharacterAsync(agent).AsTask(), "Versioned roster additions must fail before sending.");

            Assert.That(error.Message, Does.Contain("single-character connection"));
        }

        [Test]
        public async Task InitialRoster_AllowsLiveCharacters_AndKeepsBareWireIds()
        {
            ConvaiCharacter first = CreateObject("LiveFirst").AddComponent<ConvaiCharacter>();
            ConvaiCharacter second = CreateObject("LiveSecond").AddComponent<ConvaiCharacter>();
            SetField(first, "_characterId", BaseId);
            const string secondId = "00000000-0000-4000-8000-000000000002";
            SetField(second, "_characterId", secondId);
            var harness = new Harness(first)
            {
                Characters = new IConvaiCharacterAgent[] { first, second },
                Invocation = new RoomSessionConnectOptions { EndUserId = "roster-user" }
            };

            Assert.That((await harness.Connect()).Succeeded, Is.True);

            Assert.That(harness.Controller.Last.WireCharacterId, Is.Null);
            Assert.That(harness.Controller.Last.Options.CharacterRoster[0].CharacterId, Is.EqualTo(BaseId));
            Assert.That(harness.Controller.Last.Options.CharacterRoster[1].CharacterId, Is.EqualTo(secondId));
        }

        [Test]
        public void RosterGuard_AllowsCanonicalLiveReferenceWithDifferentUuidCasing()
        {
            const string canonicalId = "abcdef01-abcd-4000-8000-abcdef012345";
            ConvaiCharacter character = CreateObject("CanonicalLive").AddComponent<ConvaiCharacter>();
            SetField(character, "_characterId", canonicalId.ToUpperInvariant());
            SetField(character, "_characterVersionReference", canonicalId);

            Assert.That(character.CharacterReference, Is.EqualTo(canonicalId));
            Assert.DoesNotThrow(() => RoomConnectionRuntimeAdapter.EnsureUnversionedRosterCharacter(character));
        }

        [Test]
        public async Task DynamicRoster_LivePassesVersionGuardAndReachesSessionValidation()
        {
            ConvaiRoomManager manager = CreateObject("LiveRosterManager").AddComponent<ConvaiRoomManager>();
            ConvaiCharacter character = CreateObject("LiveCharacter").AddComponent<ConvaiCharacter>();
            SetField(character, "_characterId", BaseId);

            InvalidOperationException error = await AsyncTestDeadline.ThrowsWithinAsync<InvalidOperationException>(
                manager.AddCharacterAsync(character).AsTask(), "Live is supported and should reach session validation.");

            Assert.That(error.Message, Does.Contain("No multi-character room session"));
        }

        [Test]
        public async Task TopologyFreeJoin_DoesNotSendOrResolveCharacterSelection()
        {
            var agent = new VersionedAgent { ThrowOnReferenceRead = true };
            var harness = new Harness(agent)
            {
                Invocation = new RoomSessionConnectOptions
                {
                    JoinExistingMultiCharacterRoom = true,
                    RoomSessionId = "existing-room-session",
                    EndUserId = "participant"
                }
            };

            Assert.That((await harness.Connect()).Succeeded, Is.True);

            Assert.That(harness.Controller.Last.WireCharacterId, Is.Null);
            Assert.That(harness.Controller.Last.Options.CharacterReference, Is.Null);
        }

        private static ConnectionContext PreviousContext(string reference) =>
            new("previous-room", "previous-session", "room-session", BaseId, DateTime.UtcNow,
                DateTime.UtcNow, reference, null);

        private GameObject CreateObject(string name)
        {
            var value = new GameObject(name);
            value.SetActive(false);
            _objects.Add(value);
            return value;
        }

        private static void SetField(object target, string name, object value) =>
            target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);

        private sealed class Harness
        {
            public readonly CapturingController Controller = new();
            public readonly MemoryPersistence Persistence = new();
            public ConnectionContext Context
            {
                get => _adapter.ConnectionContext;
                set => _adapter.RecordConnectionSuccess(value);
            }
            public IReadOnlyList<IConvaiCharacterAgent> Characters;
            public RoomSessionConnectOptions Invocation;
            public string CoreUrl = "https://core.convai.com/connect";
            public string ResumeEnvironment, DeveloperNamespace;
            public ReconnectPolicy Policy = ReconnectPolicy.Default;
            public readonly List<bool> JoinsRunningAgent = new();
            public string DiagnosticCharacterId => _adapter.ConnectionContext.CharacterId;
            private readonly RoomConnectionRuntimeAdapter _adapter;

            public RoomConnectionRuntimeAdapter Adapter => _adapter;

            public Harness(IConvaiCharacterAgent character)
            {
                Characters = new[] { character };
                _adapter = new RoomConnectionRuntimeAdapter(settings: new HarnessSettings(this),
                    dependencies: RoomConnectionTestServices.Create(persistence: Persistence),
                    host: new RecordingRoomConnectionHost { Join = options => JoinsRunningAgent.Add(options.MayJoinRunningAgent) });
                _character = character;
                _adapter.Bind(Controller, character, Characters);
                _adapter.RetryDelay = ImmediateRetryDelay;
            }

            private readonly IConvaiCharacterAgent _character;

            private sealed class HarnessSettings : RoomConnectionSettings
            {
                private readonly Harness _harness;
                internal HarnessSettings(Harness harness) => _harness = harness;
                public override string CoreServerUrl => _harness.CoreUrl;
                public override string ResumeEnvironment => _harness.ResumeEnvironment;
                public override string ResumeDeveloperNamespace => _harness.DeveloperNamespace;
                public override ReconnectPolicy ReconnectPolicy => _harness.Policy;
            }

            public async Task<RoomConnectionAttemptResult> Connect()
            {
                _adapter.Bind(Controller, _character, Characters);
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                Task<RoomConnectionAttemptResult> task = _adapter.ConnectAsync(Invocation, deadline.Token);
                await AsyncTestDeadline.WithinAsync(task, "The in-memory connection must complete.");
                return await task;
            }
        }

        private static TimeSpan? ImmediateRetryDelay(int attempt, Exception exception) =>
            RoomConnectRetry.NextDelay(attempt, exception) is null ? (TimeSpan?)null : TimeSpan.Zero;

        private static TestCharacterAgent BareAgent(string characterId = BaseId) =>
            new(characterId) { EnableSessionResume = true };

        private sealed class VersionedAgent : TestCharacterAgent, ICharacterVersionSource
        {
            public VersionedAgent() : base(BaseId) => EnableSessionResume = true;

            private string _reference = BaseId;
            public bool ThrowOnReferenceRead;
            public string CharacterReference
            {
                get => ThrowOnReferenceRead ? throw new InvalidOperationException("Unexpected selection read.") : _reference;
                set => _reference = value;
            }
        }

        private sealed class MemoryPersistence : ISessionPersistence
        {
            private readonly Dictionary<string, string> _values = new();
            public string LastSavedKey;
            public string LoadSession(string key) => _values.TryGetValue(key, out string value) ? value : null;
            public void SaveSession(string key, string value) { _values[key] = value; LastSavedKey = key; }
            public void ClearSession(string key) => _values.Remove(key);
            public bool HasSession(string key) => _values.ContainsKey(key);
        }

        private sealed class Attempt
        {
            public string BaseCharacterId;
            public string WireCharacterId;
            public string StoredSessionId;
            public RoomConnectRequest Options;
        }

        private sealed class CapturingController : IConvaiRoomController
        {
            public readonly List<Attempt> Attempts = new();
            public Func<int, RoomConnectionAttemptResult> OnAttempt;
            public Attempt Last => Attempts[Attempts.Count - 1];
            public bool HasRoomDetails => true;
            public bool IsConnectedToRoom => true;
            public string SessionID => "room-session";
            public string CharacterSessionID => "character-session-" + Attempts.Count;
            public string RoomName => "room-name";
            public string RoomURL => "wss://room-url";
            public string Token => "token";
            public string ResolvedSpeakerId => string.Empty;
            public string RequestTraceId => string.Empty;
            public string ResolvedEndUserId => string.Empty;
            public IReadOnlyDictionary<string, object> ResolvedEndUserMetadata => null;
            RTVIHandler IRoomConnectionState.RTVIHandler => null;
            public Convai.Runtime.Networking.Transport.IRealtimeTransport Transport => null;
            public IRoomFacade CurrentRoom => null;
            public event Action<Convai.Runtime.Networking.Transport.DisconnectReason>
                OnUnexpectedRoomDisconnected { add { } remove { } }
            public event Action<IRemoteAudioTrack, string, string> OnRemoteAudioTrackSubscribed { add { } remove { } }
            public event Action<string, string> OnRemoteAudioTrackUnsubscribed { add { } remove { } }

            public Task<RoomConnectionAttemptResult> InitializeAsync(RoomConnectRequest joinOptions, CancellationToken cancellationToken = default)
            {
                var request = RoomConnectionRequestFactory.Create(joinOptions, null, LipSyncTransportOptions.Disabled).Request;
                JObject wire = JObject.Parse(RoomConnectionRequestTransportSerializer.SerializeForTransport(
                    request, "unity_sdk", null));
                Attempts.Add(new Attempt
                {
                    BaseCharacterId = joinOptions.CharacterId, WireCharacterId = wire["character_id"]?.Value<string>(),
                    StoredSessionId = joinOptions.StoredSessionId, Options = joinOptions
                });
                return Task.FromResult(OnAttempt?.Invoke(Attempts.Count) ?? RoomConnectionAttemptResult.Success());
            }

            public Task DisconnectFromRoomAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
            public void SetAudioSubscriptionPolicy(Func<string, bool> policy) { }
            public void ApplyRemoteAudioPreference(string characterId, bool enabled) { }
            public void Dispose() { }
        }
    }
}
