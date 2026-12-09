using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.Modules.BodyAnimation.Components;
using Convai.Runtime.Embodiment;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Convai.Tests.PlayMode.BodyAnimation
{
    public sealed class NavMeshLocomotionMoveToAsyncTests
    {
        private Scene _scene;
        private NavMeshData _data;
        private NavMeshDataInstance _instance;
        private QuietConsole _quiet;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            // MoveTo warns when there is no NavMesh; the NoPath case asks for exactly that.
            _quiet = QuietConsole.HideWarnings();
            _scene = SceneManager.CreateScene("MoveToAsync fixture");
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_instance.valid) _instance.Remove();
            if (_data) Object.DestroyImmediate(_data);
            if (_scene.IsValid()) yield return SceneManager.UnloadSceneAsync(_scene);
            _quiet?.Dispose();
        }

        [UnityTest]
        public IEnumerator MoveToAsync_Arrives()
        {
            BakeFloor();
            ConvaiNavMeshLocomotion locomotion = null;
            yield return CreateWalker(l => locomotion = l);

            Task<ConvaiMoveResult> move = locomotion.MoveToAsync(new Vector3(0, 0, -1), CancellationToken.None);
            yield return WaitFor(move, 8f);

            Assert.That(move.Result, Is.EqualTo(ConvaiMoveResult.Arrived));
        }

        [UnityTest]
        public IEnumerator MoveToAsync_WithoutNavMesh_ReturnsNoPath()
        {
            ConvaiNavMeshLocomotion locomotion = null;
            yield return CreateWalker(l => locomotion = l, warp: false);

            Task<ConvaiMoveResult> move = locomotion.MoveToAsync(new Vector3(0, 0, 3), CancellationToken.None);

            Assert.That(move.IsCompleted, Is.True);
            Assert.That(move.Result, Is.EqualTo(ConvaiMoveResult.NoPath));
        }

        [UnityTest]
        public IEnumerator MoveToAsync_StopGracefully_ReportsInterrupted()
        {
            BakeFloor();
            ConvaiNavMeshLocomotion locomotion = null;
            yield return CreateWalker(l => locomotion = l);

            Task<ConvaiMoveResult> move = locomotion.MoveToAsync(new Vector3(0, 0, 10), CancellationToken.None);
            float until = Time.realtimeSinceStartup + 0.5f;
            while (Time.realtimeSinceStartup < until) yield return null;
            Assert.That(locomotion.StopGracefully(), Is.True);
            yield return WaitFor(move, 8f);

            Assert.That(move.Result, Is.EqualTo(ConvaiMoveResult.Interrupted));
        }

        [UnityTest]
        public IEnumerator MoveToAsync_Cancel_CompletesWhenTheMoveAlreadyEndedSilently()
        {
            BakeFloor();
            ConvaiNavMeshLocomotion locomotion = null;
            yield return CreateWalker(l => locomotion = l);

            using var cancellation = new CancellationTokenSource();
            Task<ConvaiMoveResult> move = locomotion.MoveToAsync(new Vector3(0, 0, 10), cancellation.Token);
            yield return null;

            // Warp ends the move without raising MoveEnded.
            locomotion.Warp(new Vector3(0, 0, -5));
            cancellation.Cancel();
            yield return WaitFor(move, 1f);

            Assert.That(move.IsCanceled, Is.True);
        }

        private void BakeFloor()
        {
            NavMeshBuildSettings settings = NavMesh.GetSettingsByIndex(0);
            var sources = new List<NavMeshBuildSource>
            {
                new()
                {
                    shape = NavMeshBuildSourceShape.Box, size = new Vector3(30, .2f, 30),
                    transform = Matrix4x4.TRS(new Vector3(0, -.1f, 0), Quaternion.identity, Vector3.one), area = 0
                }
            };
            _data = NavMeshBuilder.BuildNavMeshData(settings, sources, new Bounds(Vector3.zero, new Vector3(35, 5, 35)),
                Vector3.zero, Quaternion.identity);
            Assert.That(_data, Is.Not.Null);
            _instance = NavMesh.AddNavMeshData(_data);
        }

        private IEnumerator CreateWalker(Action<ConvaiNavMeshLocomotion> created, bool warp = true)
        {
            var actor = new GameObject("Fixture walker");
            SceneManager.MoveGameObjectToScene(actor, _scene);
            var agent = actor.AddComponent<NavMeshAgent>();
            agent.agentTypeID = NavMesh.GetSettingsByIndex(0).agentTypeID;
            yield return null;
            if (warp) Assert.That(agent.Warp(new Vector3(0, 0, -5)), Is.True);
            actor.AddComponent<EmbodimentContext>(); // Offline composition, without a room connection.
            var locomotion = actor.AddComponent<ConvaiNavMeshLocomotion>();
            locomotion.ConfigureSpeeds(4, 6);
            created(locomotion);
        }

        private static IEnumerator WaitFor(Task task, float seconds)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            while (!task.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(task.IsCompleted, Is.True, "MoveToAsync did not complete in time.");
            if (task.IsFaulted) throw task.Exception.GetBaseException();
        }
    }
}
