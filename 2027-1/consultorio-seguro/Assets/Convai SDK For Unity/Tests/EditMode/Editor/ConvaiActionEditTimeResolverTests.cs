using System;
using System.Collections.Generic;
using Convai.Editor.Actions;
using Convai.Runtime.Actions;
using Convai.Runtime.Components;
using Convai.Runtime.SceneMetadata;
using Convai.Shared.Actions;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Editor
{
    /// <summary>
    ///     Covers <see cref="ConvaiActionEditTimeResolver" />: the Preview's candidate config goes
    ///     through the runtime merge, and the accepted-kind check behind its empty state.
    /// </summary>
    [TestFixture]
    public class ConvaiActionEditTimeResolverTests
    {
        private readonly List<GameObject> _objects = new();

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject go in _objects)
                if (go) Object.DestroyImmediate(go);
            _objects.Clear();
        }

        private GameObject Create(string name)
        {
            var go = new GameObject(name);
            _objects.Add(go);
            return go;
        }

        [Test]
        public void BuildCandidateConfig_SeesGroupsAndMetadataExclusionLikeRuntime()
        {
            GameObject characterGo = Create("EditTimeResolverTests_Character");
            ConvaiCharacter character = characterGo.AddComponent<ConvaiCharacter>();
            ConvaiActionConfigSource source = characterGo.AddComponent<ConvaiActionConfigSource>();

            ConvaiActionTarget lamp = Create("EditTimeResolverTests_Lamp").AddComponent<ConvaiActionTarget>();
            lamp.TargetName = "fixture lamp";

            ConvaiActionTargetGroup group = Create("EditTimeResolverTests_Group").AddComponent<ConvaiActionTargetGroup>();
            group.GroupName = "fixture exhibits";

            // A logical group whose only member is inactive is left out of the scene projection, so
            // a target that takes its name from that group's metadata is left out of the merge.
            GameObject hiddenRoot = Create("EditTimeResolverTests_HiddenRoot");
            ConvaiLogicalObjectGroup logicalGroup = hiddenRoot.AddComponent<ConvaiLogicalObjectGroup>();
            GameObject inactiveMember = Create("EditTimeResolverTests_InactiveMember");
            logicalGroup.Members.Add(inactiveMember.AddComponent<ConvaiWorldObject>());
            inactiveMember.SetActive(false);
            ConvaiActionTarget hidden = hiddenRoot.AddComponent<ConvaiActionTarget>();
            hidden.MetadataSource = logicalGroup.Metadata;
            hidden.TargetName = "fixture hidden";

            ConvaiActionConfig preview = ConvaiActionEditTimeResolver.BuildCandidateConfig(
                character, source, new[] { lamp, hidden }, new[] { group });

            lamp.HandleEnable();
            hidden.HandleEnable();
            group.HandleEnable();
            ConvaiActionConfig runtime;
            try
            {
                runtime = character.GetRuntimeActionConfig();
            }
            finally
            {
                lamp.HandleDisable();
                hidden.HandleDisable();
                group.HandleDisable();
            }

            foreach (ConvaiActionConfig config in new[] { preview, runtime })
            {
                Assert.That(FindObject(config, "fixture lamp")?.GameObjectReference, Is.SameAs(lamp.gameObject));
                Assert.That(FindObject(config, "fixture exhibits")?.GameObjectReference, Is.SameAs(group.gameObject));
                Assert.That(FindObject(config, "fixture hidden"), Is.Null);
            }

            // Control: with an active member the same target is projected, so the exclusion above
            // came from the MetadataSource filter.
            inactiveMember.SetActive(true);
            ConvaiActionConfig withActiveMember = ConvaiActionEditTimeResolver.BuildCandidateConfig(
                character, source, new[] { lamp, hidden }, new[] { group });
            Assert.That(FindObject(withActiveMember, "fixture hidden")?.GameObjectReference, Is.SameAs(hiddenRoot));
        }

        [Test]
        public void HasUsableTarget_RespectsTheActionsAcceptedTargetKind()
        {
            var objectsOnly = new ConvaiActionConfig
            {
                Objects = new List<ConvaiActionObjectDefinition> { new() { Name = "Red Cube" } }
            };

            Assert.That(ConvaiActionEditTimeResolver.HasUsableTarget(
                objectsOnly, ConvaiActionTargetRequirement.Object), Is.True);
            Assert.That(ConvaiActionEditTimeResolver.HasUsableTarget(
                objectsOnly, ConvaiActionTargetRequirement.Either), Is.True);
            Assert.That(ConvaiActionEditTimeResolver.HasUsableTarget(
                objectsOnly, ConvaiActionTargetRequirement.Character), Is.False);
        }

        [Test]
        public void HasUsableTarget_NoneNeedsNoSceneTarget_AndUnavailableEntriesDoNotCount()
        {
            var unavailable = new ConvaiActionConfig
            {
                Objects = new List<ConvaiActionObjectDefinition>
                {
                    new() { Name = "Red Cube", Available = false }
                }
            };

            Assert.That(ConvaiActionEditTimeResolver.HasUsableTarget(
                null, ConvaiActionTargetRequirement.None), Is.True);
            Assert.That(ConvaiActionEditTimeResolver.HasUsableTarget(
                unavailable, ConvaiActionTargetRequirement.Object), Is.False);
        }

        private static ConvaiActionObjectDefinition FindObject(ConvaiActionConfig config, string name)
        {
            if (config?.Objects == null) return null;
            foreach (ConvaiActionObjectDefinition o in config.Objects)
            {
                if (o != null && string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase))
                    return o;
            }

            return null;
        }
    }
}
