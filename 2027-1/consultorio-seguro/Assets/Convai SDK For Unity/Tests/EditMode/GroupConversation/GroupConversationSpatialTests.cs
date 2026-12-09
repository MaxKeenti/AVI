using System.Collections.Generic;
using Convai.Runtime.Components;
using Convai.Runtime.GroupConversation;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.GroupConversation
{
    /// <summary>
    ///     Spatial updates (contract §2.2, U-8): when a snapshot goes out, and what the sampler measures
    ///     from real colliders and a real camera.
    /// </summary>
    /// <remarks>
    ///     The physics fixtures stand far from the origin so colliders left by other edit-mode fixtures
    ///     cannot cross these rays, and <c>Physics.SyncTransforms</c> runs after every change because
    ///     nothing simulates in edit mode.
    /// </remarks>
    public sealed class GroupConversationSpatialTests
    {
        private const float EyeLine = 1.6f;
        private static readonly Vector3 Base = new(800f, 0f, 800f);

        private readonly List<GameObject> _spawned = new();

        [TearDown]
        public void TearDown()
        {
            for (int i = _spawned.Count - 1; i >= 0; i--)
                if (_spawned[i] != null)
                    Object.DestroyImmediate(_spawned[i]);

            _spawned.Clear();
            Physics.SyncTransforms();
        }

        // ── Scheduler ────────────────────────────────────────────────────────

        [Test]
        public void Scheduler_SendsTheFirstSnapshotAtOnce()
        {
            var scheduler = new SpatialUpdateScheduler();

            Assert.IsFalse(scheduler.ShouldSend(null, 0.0), "No view sampled: nothing to send.");
            Assert.IsTrue(scheduler.ShouldSend(Snapshot(null, Member("m-elena", 3f, 1f, true)), 0.0));
        }

        [TestCase(0.2f, false)]
        [TestCase(0.25f, true)]
        public void Scheduler_SendsOnceEitherDistanceMovesAQuarterMetre(float delta, bool sends)
        {
            SpatialUpdateScheduler scheduler = SentAt(1.0,
                Snapshot(null, Member("m-elena", 3f, 1f, true), Member("m-adrian", 5f, 2f, true)));

            Assert.That(scheduler.ShouldSend(
                    Snapshot(null, Member("m-elena", 3f + delta, 1f, true), Member("m-adrian", 5f, 2f, true)), 1.5),
                Is.EqualTo(sends), "distance_to_player_m");
            Assert.That(scheduler.ShouldSend(
                    Snapshot(null, Member("m-elena", 3f, 1f, true), Member("m-adrian", 5f, 2f + delta, true)), 1.5),
                Is.EqualTo(sends), "distance_to_group_m");
        }

        [Test]
        public void Scheduler_MeasuresDriftAgainstTheLastSentSnapshot()
        {
            SpatialUpdateScheduler scheduler = SentAt(1.0, Snapshot(null, Member("m-elena", 3f, 1f, true)));

            Assert.IsFalse(scheduler.ShouldSend(Snapshot(null, Member("m-elena", 3.2f, 1f, true)), 1.5));
            Assert.IsTrue(scheduler.ShouldSend(Snapshot(null, Member("m-elena", 3.3f, 1f, true)), 1.6),
                "0.3 m from what was sent, though only 0.1 m from the previous sample.");
        }

        [Test]
        public void Scheduler_SendsWhenGazeOrVisibilityChanges()
        {
            SpatialCharacter elena = Member("m-elena", 3f, 1f, true);
            SpatialCharacter adrian = Member("m-adrian", 5f, 2f, true);
            SpatialUpdateScheduler scheduler = SentAt(1.0, Snapshot("m-elena", elena, adrian));

            Assert.IsFalse(scheduler.ShouldSend(Snapshot("m-elena", elena, adrian), 1.5), "Control: nothing changed.");
            Assert.IsTrue(scheduler.ShouldSend(Snapshot("m-adrian", elena, adrian), 1.5), "Gaze moved to another member.");
            Assert.IsTrue(scheduler.ShouldSend(Snapshot(null, elena, adrian), 1.5), "Gaze left every member.");
            Assert.IsTrue(scheduler.ShouldSend(Snapshot("m-elena", elena, Member("m-adrian", 5f, 2f, false)), 1.5),
                "in_view changed.");
        }

        [Test]
        public void Scheduler_SendsAtMostFivePerSecond_AndAHeldChangeGoesOutAtTheNextAllowedTick()
        {
            SpatialSnapshot first = Snapshot(null, Member("m-elena", 3f, 1f, true));
            SpatialSnapshot changeA = Snapshot("m-elena", Member("m-elena", 3f, 1f, true));
            SpatialSnapshot changeB = Snapshot("m-elena", Member("m-elena", 3f, 1f, false));
            SpatialUpdateScheduler scheduler = SentAt(0.0, first);

            Assert.IsTrue(scheduler.ShouldSend(changeA, 1.0));
            scheduler.MarkSent(changeA, 1.0);

            Assert.IsFalse(scheduler.ShouldSend(changeB, 1.1), "0.1 s after the last send is inside the 0.2 s limit.");
            Assert.IsFalse(scheduler.ShouldSend(changeB, 1.15));
            Assert.IsTrue(scheduler.ShouldSend(changeB, 1.2),
                "The held change is still a change against what was sent, so it goes out once allowed.");
        }

        [Test]
        public void Scheduler_WithoutAChange_SendsAHeartbeatEveryTwoSeconds()
        {
            SpatialSnapshot still = Snapshot("m-elena", Member("m-elena", 3f, 1f, true));
            SpatialUpdateScheduler scheduler = SentAt(1.0, still);

            Assert.IsFalse(scheduler.ShouldSend(still, 1.5));
            Assert.IsFalse(scheduler.ShouldSend(still, 2.9));
            Assert.IsTrue(scheduler.ShouldSend(still, 3.0));
        }

        [Test]
        public void Scheduler_TreatsADifferentMemberSetAsAChange()
        {
            SpatialCharacter elena = Member("m-elena", 3f, 1f, true);
            SpatialUpdateScheduler scheduler = SentAt(1.0, Snapshot(null, elena, Member("m-adrian", 5f, 2f, true)));

            Assert.IsTrue(scheduler.ShouldSend(Snapshot(null, elena), 1.5), "A member went missing.");
            Assert.IsTrue(scheduler.ShouldSend(Snapshot(null, elena, Member("m-ryan", 5f, 2f, true)), 1.5),
                "A member was replaced by one with identical facts.");
        }

        [Test]
        public void Scheduler_AfterReset_SendsAtOnce()
        {
            SpatialSnapshot still = Snapshot(null, Member("m-elena", 3f, 1f, true));
            SpatialUpdateScheduler scheduler = SentAt(1.0, still);
            Assert.IsFalse(scheduler.ShouldSend(still, 1.05));

            scheduler.Reset();

            Assert.IsTrue(scheduler.ShouldSend(still, 1.05));
        }

        // ── Sampler ──────────────────────────────────────────────────────────

        /// <summary>
        ///     The camera looks straight at Elena; Adrian stands behind it. The anchor is the centroid
        ///     of the two, three metres from each.
        /// </summary>
        [Test]
        public void Sampler_MeasuresGazeDistancesAndViewForEveryMember()
        {
            Transform view = NewCamera(Base + Vector3.up * EyeLine);
            ConvaiCharacter elena = NewCharacter("Elena", Base + new Vector3(0f, 0f, 4f));
            ConvaiCharacter adrian = NewCharacter("Adrian", Base + new Vector3(0f, 0f, -2f));
            Physics.SyncTransforms();

            var sampler = new GroupConversationSpatialSampler(
                new[] { ("m-elena", elena), ("m-adrian", adrian) }, () => view, null);
            SpatialSnapshot snapshot = sampler.Sample();

            Assert.That(snapshot.GazeMembershipId, Is.EqualTo("m-elena"));
            Assert.That(snapshot.Characters.Count, Is.EqualTo(2),
                "A full snapshot names every member, including the one the player cannot see.");
            AssertMember(snapshot.Characters[0], "m-elena", 4f, 3f, true);
            AssertMember(snapshot.Characters[1], "m-adrian", 2f, 3f, false);
            Assert.That(Vector3.Distance(sampler.AnchorPosition, Base + new Vector3(0f, 0f, 1f)), Is.LessThan(1e-3f));
        }

        [Test]
        public void Sampler_AMemberBehindAWall_IsInTheFrustumButNotInView()
        {
            Transform view = NewCamera(Base + Vector3.up * EyeLine);
            ConvaiCharacter elena = NewCharacter("Elena", Base + new Vector3(0f, 0f, 4f));
            ConvaiCharacter adrian = NewCharacter("Adrian", Base + new Vector3(1.5f, 0f, 6f));
            Physics.SyncTransforms();
            var sampler = new GroupConversationSpatialSampler(
                new[] { ("m-elena", elena), ("m-adrian", adrian) }, () => view, null);

            Assert.IsTrue(sampler.Sample().Characters[1].InView, "Control: nothing stands between them yet.");

            // Crosses the line to Adrian's head and misses the line to Elena's.
            GameObject wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.transform.position = Base + new Vector3(1f, EyeLine, 3f);
            wall.transform.localScale = new Vector3(0.8f, 2f, 0.2f);
            _spawned.Add(wall);
            Physics.SyncTransforms();

            SpatialSnapshot blocked = sampler.Sample();
            Assert.IsFalse(blocked.Characters[1].InView, "The wall hides Adrian.");
            Assert.IsTrue(blocked.Characters[0].InView, "Elena is still in plain sight.");
            Assert.That(blocked.GazeMembershipId, Is.EqualTo("m-elena"));
        }

        [Test]
        public void Sampler_WithoutMemberColliders_GazeFallsBackToTheFiveDegreeCone()
        {
            Transform view = NewCamera(Base + Vector3.up * EyeLine);
            // atan(0.2 / 4) ≈ 2.9° off centre; atan(0.6 / 4) ≈ 8.5°.
            ConvaiCharacter elena = NewCharacter("Elena", Base + new Vector3(0.2f, 0f, 4f), false);
            ConvaiCharacter adrian = NewCharacter("Adrian", Base + new Vector3(-0.6f, 0f, 4f), false);
            Physics.SyncTransforms();
            var sampler = new GroupConversationSpatialSampler(
                new[] { ("m-elena", elena), ("m-adrian", adrian) }, () => view, null);

            Assert.That(sampler.Sample().GazeMembershipId, Is.EqualTo("m-elena"));

            view.rotation = Quaternion.Euler(0f, -45f, 0f);
            Assert.That(sampler.Sample().GazeMembershipId, Is.Null, "Nobody within 5° of the centre.");
        }

        [Test]
        public void GazeCone_PicksTheSmallestAngleWithinTheLimit()
        {
            Assert.That(GroupConversationSpatialSampler.IndexOfSmallestWithin(new[] { 4f, 2f, 30f }, 5f), Is.EqualTo(1));
            Assert.That(GroupConversationSpatialSampler.IndexOfSmallestWithin(new[] { 5f, 6f }, 5f), Is.EqualTo(0),
                "The limit is inclusive.");
            Assert.That(GroupConversationSpatialSampler.IndexOfSmallestWithin(new[] { 6f, float.PositiveInfinity }, 5f),
                Is.EqualTo(-1));
        }

        /// <summary>A third-person camera behind the player's capsule, looking past it at Elena.</summary>
        [Test]
        public void Sampler_LooksPastTheExcludedPlayerBody()
        {
            Transform view = NewCamera(Base + Vector3.up * EyeLine);
            ConvaiCharacter elena = NewCharacter("Elena", Base + new Vector3(0f, 0f, 4f));
            var player = new GameObject("GroupSpatialTests_Player");
            player.transform.position = Base + new Vector3(0f, 0f, 1f);
            var body = player.AddComponent<CapsuleCollider>();
            body.center = new Vector3(0f, 0.9f, 0f);
            body.height = 1.8f;
            body.radius = 0.3f;
            _spawned.Add(player);
            Physics.SyncTransforms();
            var members = new[] { ("m-elena", elena) };

            SpatialSnapshot blocked = new GroupConversationSpatialSampler(members, () => view, null).Sample();
            Assert.IsNull(blocked.GazeMembershipId, "Control: without the exclusion the player's body takes the ray.");
            Assert.IsFalse(blocked.Characters[0].InView, "Control: without the exclusion the player's body hides Elena.");

            SpatialSnapshot snapshot = new GroupConversationSpatialSampler(members, () => view, null, player.transform).Sample();
            Assert.That(snapshot.GazeMembershipId, Is.EqualTo("m-elena"));
            Assert.IsTrue(snapshot.Characters[0].InView);
        }

        [Test]
        public void Sampler_QueryLayersCanExcludeDecorativeCollidersWithoutHidingMembers()
        {
            Transform view = NewCamera(Base + Vector3.up * EyeLine);
            ConvaiCharacter elena = NewCharacter("Elena", Base + new Vector3(0f, 0f, 4f));
            var decoration = new GameObject("GroupSpatialTests_Decoration") { layer = 8 };
            _spawned.Add(decoration);
            decoration.transform.position = Base + new Vector3(0f, EyeLine, 2f);
            decoration.AddComponent<BoxCollider>();
            Physics.SyncTransforms();
            var members = new[] { ("m-elena", elena) };

            SpatialSnapshot blocked = new GroupConversationSpatialSampler(members, () => view, null).Sample();
            Assert.IsFalse(blocked.Characters[0].InView);
            Assert.IsNull(blocked.GazeMembershipId);
            SpatialSnapshot visible = new GroupConversationSpatialSampler(members, () => view, null,
                queryLayers: 1 << 0).Sample();
            Assert.IsTrue(visible.Characters[0].InView);
            Assert.AreEqual("m-elena", visible.GazeMembershipId);
        }

        [Test]
        public void Sampler_SaturatedRaysFailClosedEvenWhenTheReturnedCollidersAreExcluded()
        {
            Transform view = NewCamera(Base + Vector3.up * EyeLine);
            ConvaiCharacter elena = NewCharacter("Elena", Base + new Vector3(0f, 0f, 4f));
            var player = new GameObject("GroupSpatialTests_DensePlayer");
            _spawned.Add(player);
            for (int i = 0; i < 70; i++)
            {
                var part = new GameObject("part-" + i) { layer = 8 };
                part.transform.SetParent(player.transform);
                part.transform.position = Base + new Vector3(0f, EyeLine, 0.5f + i * 0.035f);
                part.AddComponent<BoxCollider>().size = new Vector3(0.2f, 0.2f, 0.01f);
            }
            Physics.SyncTransforms();
            var members = new[] { ("m-elena", elena) };

            SpatialSnapshot saturated = new GroupConversationSpatialSampler(members, () => view, null,
                player.transform).Sample();
            Assert.IsFalse(saturated.Characters[0].InView, "an incomplete hit list cannot establish visibility");
            Assert.IsNull(saturated.GazeMembershipId);
            SpatialSnapshot narrowed = new GroupConversationSpatialSampler(members, () => view, null,
                player.transform, queryLayers: 1 << 0).Sample();
            Assert.IsTrue(narrowed.Characters[0].InView, "excluding the dense layer makes the query complete");
            Assert.AreEqual("m-elena", narrowed.GazeMembershipId);
        }

        [Test]
        public void Sampler_WithoutAView_ReturnsNull_WithoutACamera_UsesAThirtyDegreeCone_AndKeepsADestroyedMember()
        {
            ConvaiCharacter elena = NewCharacter("Elena", Base + new Vector3(0f, 0f, 4f));
            ConvaiCharacter adrian = NewCharacter("Adrian", Base + new Vector3(4f, 0f, 4f));
            var members = new[] { ("m-elena", elena), ("m-adrian", adrian) };

            Assert.IsNull(new GroupConversationSpatialSampler(members, () => null, null).Sample(),
                "No camera or player to measure from.");

            var viewObject = new GameObject("GroupSpatialTests_View");
            viewObject.transform.position = Base + Vector3.up * EyeLine;
            _spawned.Add(viewObject);
            Physics.SyncTransforms();
            var sampler = new GroupConversationSpatialSampler(members, () => viewObject.transform, null);

            SpatialSnapshot coned = sampler.Sample();
            Assert.IsTrue(coned.Characters[0].InView, "Elena is straight ahead.");
            Assert.IsFalse(coned.Characters[1].InView, "Adrian is 45° off-axis, outside the 30° cone.");

            Object.DestroyImmediate(adrian.gameObject);
            Physics.SyncTransforms();

            SpatialSnapshot afterDestroy = sampler.Sample();
            Assert.That(afterDestroy.Characters.Count, Is.EqualTo(2), "A destroyed member stays in the full snapshot.");
            Assert.That(afterDestroy.Characters[1].MembershipId, Is.EqualTo("m-adrian"));
            Assert.IsFalse(afterDestroy.Characters[1].InView);
            Assert.That(afterDestroy.Characters[1].DistanceToPlayerM, Is.InRange(10000f, 1000000f),
                "an absent member uses a finite, serializable distance well beyond hearing range");
            Assert.That(afterDestroy.Characters[1].DistanceToGroupM, Is.InRange(10000f, 1000000f));
            Assert.IsTrue(afterDestroy.Characters[0].InView, "Elena is still measured.");
        }

        [Test]
        public void Sampler_MeasuresDistanceToGroupFromTheAuthoredAnchor()
        {
            Transform view = NewCamera(Base + Vector3.up * EyeLine);
            ConvaiCharacter elena = NewCharacter("Elena", Base + new Vector3(0f, 0f, 4f));
            var anchor = new GameObject("GroupSpatialTests_Anchor");
            anchor.transform.position = Base + new Vector3(0f, 0f, 10f);
            _spawned.Add(anchor);
            Physics.SyncTransforms();
            var sampler = new GroupConversationSpatialSampler(new[] { ("m-elena", elena) }, () => view, anchor.transform);

            Assert.That(sampler.Sample().Characters[0].DistanceToGroupM, Is.EqualTo(6f).Within(1e-3f));

            anchor.transform.position = Base + new Vector3(0f, 0f, 7f);
            Assert.That(sampler.Sample().Characters[0].DistanceToGroupM, Is.EqualTo(3f).Within(1e-3f),
                "The authored anchor is read live, not captured.");
        }

        // ── Fixture ──────────────────────────────────────────────────────────

        private static SpatialUpdateScheduler SentAt(double now, SpatialSnapshot sent)
        {
            var scheduler = new SpatialUpdateScheduler();
            Assert.IsTrue(scheduler.ShouldSend(sent, now), "The first snapshot always goes out.");
            scheduler.MarkSent(sent, now);
            return scheduler;
        }

        private static SpatialSnapshot Snapshot(string gaze, params SpatialCharacter[] characters) =>
            new(gaze, characters);

        private static SpatialCharacter Member(string id, float toPlayer, float toGroup, bool inView) =>
            new(id, toPlayer, toGroup, inView);

        private static void AssertMember(SpatialCharacter actual, string id, float toPlayer, float toGroup, bool inView)
        {
            Assert.That(actual.MembershipId, Is.EqualTo(id));
            Assert.That(actual.DistanceToPlayerM, Is.EqualTo(toPlayer).Within(1e-3f), $"{id} distance_to_player_m");
            Assert.That(actual.DistanceToGroupM, Is.EqualTo(toGroup).Within(1e-3f), $"{id} distance_to_group_m");
            Assert.That(actual.InView, Is.EqualTo(inView), $"{id} in_view");
        }

        /// <summary>A camera looking along +z. It never renders; only its frustum is read.</summary>
        private Transform NewCamera(Vector3 position)
        {
            var go = new GameObject("GroupSpatialTests_Camera");
            go.transform.position = position;
            var camera = go.AddComponent<Camera>();
            camera.enabled = false;
            camera.fieldOfView = 60f;
            camera.aspect = 1f;
            camera.nearClipPlane = 0.1f;
            camera.farClipPlane = 100f;
            _spawned.Add(go);
            return go.transform;
        }

        /// <summary>
        ///     A character with a body capsule and a head sphere at eye line. The sphere's renderer is what
        ///     the aim point measures by when there is no humanoid rig.
        /// </summary>
        private ConvaiCharacter NewCharacter(string name, Vector3 position, bool withColliders = true)
        {
            var go = new GameObject($"GroupSpatialTests_{name}");
            go.transform.position = position;
            var character = go.AddComponent<ConvaiCharacter>();
            _spawned.Add(go);

            GameObject head = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            head.name = "Head";
            head.transform.SetParent(go.transform, false);
            head.transform.localPosition = new Vector3(0f, EyeLine, 0f);
            head.transform.localScale = Vector3.one * 0.25f;

            if (withColliders)
            {
                var body = go.AddComponent<CapsuleCollider>();
                body.center = new Vector3(0f, 0.9f, 0f);
                body.height = 1.8f;
                body.radius = 0.3f;
            }
            else
            {
                Object.DestroyImmediate(head.GetComponent<Collider>());
            }

            return character;
        }
    }
}
