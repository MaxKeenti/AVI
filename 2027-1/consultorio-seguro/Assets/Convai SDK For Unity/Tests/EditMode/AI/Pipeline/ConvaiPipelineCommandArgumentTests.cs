using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Convai.Editor.AI;
using Convai.Editor.AI.Pipeline;
using Convai.Modules.Gaze.Components;
using Convai.Modules.Gaze.Providers;
using Convai.Runtime.Components;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Unity.Pipeline.Commands;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Convai.Tests.EditMode.AI.Pipeline
{
    /// <summary>Checks that an argument a client leaves out keeps the tool request's own default.</summary>
    public sealed class ConvaiPipelineCommandArgumentTests
    {
        // The test runner replaces the open scenes with an untitled one for an Edit Mode run, and Unity
        // refuses an additive scene beside an untitled one. The shared fixture handles both cases.
        private ConvaiMcpSceneFixture _scene;

        [SetUp]
        public void SetUp() => _scene = ConvaiMcpSceneFixture.Begin();

        [TearDown]
        public void TearDown() => _scene.End();

        [Test]
        public void OmittedGazeArgumentsPreviewAndLeaveTheirSettingsAlone()
        {
            ConvaiCharacter character = CreateCharacter("Watcher");
            var controller = Undo.AddComponent<ConvaiGazeController>(character.gameObject);
            Undo.AddComponent<PlayerAnchorTargetProvider>(character.gameObject);
            Transform anchor = CreateObject("Split Screen Camera").transform;
            controller.PlayerAnchorOverride = anchor;

            JObject data = Data(Invoke("ConfigureGaze", ("characterInstanceId", IdOf(character.gameObject))));

            Assert.That(data.Value<bool>("dryRun"), Is.True, "An omitted dryRun must keep the request's preview default.");
            Assert.That(data["changes"]?.Values<string>(), Has.None.Contains("Player Anchor Override"),
                "An omitted playerAnchorInstanceId must leave the override unchanged, not clear it.");
            Assert.That(data["changes"]?.Values<string>(), Has.None.Contains("Eye Contact"),
                "An omitted eyeContactMode must leave the setting unchanged.");
            Assert.That(controller.PlayerAnchorOverride, Is.SameAs(anchor));
        }

        [Test]
        public void ZeroPlayerAnchorClearsTheOverride()
        {
            ConvaiCharacter character = CreateCharacter("Watcher");
            var controller = Undo.AddComponent<ConvaiGazeController>(character.gameObject);
            Undo.AddComponent<PlayerAnchorTargetProvider>(character.gameObject);
            controller.PlayerAnchorOverride = CreateObject("Split Screen Camera").transform;

            JObject data = Data(Invoke("ConfigureGaze",
                ("characterInstanceId", IdOf(character.gameObject)),
                ("playerAnchorInstanceId", "0")));

            Assert.That(data["changes"]?.Values<string>(), Has.Some.Contains("Player Anchor Override: cleared"));
        }

        [Test]
        public void OmittedDryRunPreviewsSceneSetup()
        {
            JObject data = Data(Invoke("SetupConversationScene", ("characterId", "69090ea4-0c5e-11f1-9d63-42010a7be02c")));

            Assert.That(data.Value<bool>("dryRun"), Is.True);
            Assert.That(_scene.TestScene.GetRootGameObjects(), Is.Empty);
        }

        private static Task<object> Invoke(string commandName, params (string Name, object Value)[] arguments)
        {
            MethodInfo command = typeof(ConvaiPipelineCommands)
                .GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
                .Single(method => method.GetCustomAttribute<CliCommandAttribute>()?.Name == commandName);
            object[] values = command.GetParameters()
                .Select(parameter => arguments.Any(argument => argument.Name == parameter.Name)
                    ? arguments.First(argument => argument.Name == parameter.Name).Value
                    : parameter.DefaultValue)
                .ToArray();
            return (Task<object>)command.Invoke(null, values);
        }

        private static JObject Data(Task<object> task)
        {
            Assert.That(task.Status, Is.EqualTo(TaskStatus.RanToCompletion), task.Exception?.InnerException?.Message);
            return (JObject)((JObject)task.Result)["data"];
        }

        private static string IdOf(Object value) =>
            ConvaiMcpEntityRef.ToToolId(value).ToString(CultureInfo.InvariantCulture);

        private ConvaiCharacter CreateCharacter(string name) =>
            Undo.AddComponent<ConvaiCharacter>(CreateObject(name));

        private GameObject CreateObject(string name)
        {
            var host = new GameObject(name);
            Undo.RegisterCreatedObjectUndo(host, "test");
            SceneManager.MoveGameObjectToScene(host, _scene.TestScene);
            return host;
        }
    }
}
