using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Convai.Runtime.Components;
using Convai.Runtime.Events;
using Convai.Tests.PlayMode.Runtime;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Convai.Tests.PlayMode.Presentation
{
    /// <summary>
    ///     Views and relays register with the scene component registry, so one enabled before the manager exists
    ///     binds when the manager wakes, follows a replacement, and unbinds when the manager is destroyed.
    /// </summary>
    public sealed class ActiveManagerBindingTests
    {
        private readonly List<GameObject> _objects = new();
        private ConvaiPlayer _player;

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject go in _objects)
                if (go != null)
                    Object.DestroyImmediate(go);
            _objects.Clear();
        }

        [UnityTest]
        public IEnumerator RelaysEnabledBeforeTheManager_BindWhenItStarts_AndFollowAReplacement()
        {
            Assert.That(ConvaiManager.ActiveManager, Is.Null, "The fixture needs a scene with no manager.");
            _player = Track(new GameObject("binding-player")).AddComponent<ConvaiPlayer>();
            GameObject relays = Track(new GameObject("binding-relays"));
            ConvaiSessionEventRelay sessionRelay = relays.AddComponent<ConvaiSessionEventRelay>();
            ConvaiTranscriptEventRelay transcriptRelay = relays.AddComponent<ConvaiTranscriptEventRelay>();

            ConvaiManager first = CreateManager("binding-manager-first");
            yield return WaitUntilBound(sessionRelay, first);
            AssertBoundTo(sessionRelay, transcriptRelay, first);

            // Both managers are scene-specific, so the second one's Awake retires the first.
            ConvaiManager second = CreateManager("binding-manager-second");
            Assert.That(first == null, Is.True, "The second manager replaced the first.");
            yield return WaitUntilBound(sessionRelay, second);
            AssertBoundTo(sessionRelay, transcriptRelay, second);

            Object.DestroyImmediate(second.gameObject);
            Assert.That(GetField(sessionRelay, "_boundEvents"), Is.Null, "Destroying the active manager unbinds.");
            Assert.That(GetField(transcriptRelay, "_boundTranscripts"), Is.Null);
        }

        private ConvaiManager CreateManager(string name)
        {
            GameObject managerObject = Track(new GameObject(name));
            managerObject.SetActive(false);
            StartupPolicyTestRoom room = managerObject.AddComponent<StartupPolicyTestRoom>();
            SetField(room, "<ConnectOnStart>k__BackingField", false);
            ConvaiManager manager = managerObject.AddComponent<ConvaiManager>();
            manager.SetExplicitPlayer(_player);
            managerObject.SetActive(true);
            // Awake injects the normal provider. Replace it before Start; this binding test stays offline.
            room.UseOfflineCredentials();
            return manager;
        }

        private static IEnumerator WaitUntilBound(ConvaiSessionEventRelay relay, ConvaiManager manager)
        {
            for (int frame = 0; frame < 10 && !ReferenceEquals(GetField(relay, "_boundEvents"), manager.Events);
                 frame++)
                yield return null;
        }

        private static void AssertBoundTo(ConvaiSessionEventRelay sessionRelay,
            ConvaiTranscriptEventRelay transcriptRelay, ConvaiManager manager)
        {
            Assert.That(GetField(sessionRelay, "_boundEvents"), Is.SameAs(manager.Events));
            Assert.That(GetField(transcriptRelay, "_boundTranscripts"), Is.SameAs(manager.Transcripts));
        }

        private GameObject Track(GameObject go)
        {
            _objects.Add(go);
            return go;
        }

        private static object GetField(object target, string name) =>
            target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target);

        private static void SetField(object target, string name, object value)
        {
            for (System.Type type = target.GetType(); type != null; type = type.BaseType)
            {
                FieldInfo field = type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
                if (field == null) continue;
                field.SetValue(target, value);
                return;
            }

            throw new System.MissingFieldException(target.GetType().Name, name);
        }
    }
}
