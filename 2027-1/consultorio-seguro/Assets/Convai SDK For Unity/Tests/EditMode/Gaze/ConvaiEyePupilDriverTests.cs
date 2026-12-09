using Convai.Modules.Gaze.Providers;
using Convai.Runtime.Components;
using Convai.Runtime.Embodiment;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Convai.Tests.EditMode.Gaze
{
    public sealed class ConvaiEyePupilDriverTests
    {
        private GameObject _root;
        private Shader _shader;
        private Material _material;
        private ConvaiEyePupilDriver _driver;
        private SkinnedMeshRenderer _eyes;

        [SetUp]
        public void SetUp()
        {
            _root = new GameObject("Character");
            _root.SetActive(false);
            var driverObject = new GameObject("Pupil Driver");
            driverObject.transform.SetParent(_root.transform);
            _driver = driverObject.AddComponent<ConvaiEyePupilDriver>();
            var eyeObject = new GameObject("Eyes");
            eyeObject.transform.SetParent(_root.transform);
            _eyes = eyeObject.AddComponent<SkinnedMeshRenderer>();
            _shader = ShaderUtil.CreateShaderAsset(
                "Shader \"Hidden/Convai/Tests/PupilResponse\" { Properties { _PupilScale (\"Pupil\", Float) = 1 } SubShader { Pass {} } }");
            _material = new Material(_shader);
            _eyes.sharedMaterial = _material;
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_material);
            Object.DestroyImmediate(_shader);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void AutoDiscovery_CountsMatchingSiblingWithoutAddingContext(bool withContext)
        {
            if (withContext) _root.AddComponent<EmbodimentContext>();
            else _root.AddComponent<ConvaiCharacter>();

            Assert.That(_driver.CountDrivableRenderers(), Is.EqualTo(1));
            Assert.That(_root.GetComponent<EmbodimentContext>() != null, Is.EqualTo(withContext));
            Assert.That(_eyes.HasPropertyBlock(), Is.False);
        }

        [Test]
        public void ExplicitRenderers_OverrideDiscoveryAndRequireMatchingMaterial()
        {
            _root.AddComponent<EmbodimentContext>();
            var serialized = new SerializedObject(_driver);
            SerializedProperty renderers = serialized.FindProperty("renderers");
            renderers.arraySize = 1;
            renderers.GetArrayElementAtIndex(0).objectReferenceValue = null;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            Assert.That(_driver.CountDrivableRenderers(), Is.Zero);

            renderers.GetArrayElementAtIndex(0).objectReferenceValue = _eyes;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            Assert.That(_driver.CountDrivableRenderers(), Is.EqualTo(1));

            serialized.FindProperty("shaderPropertyName").stringValue = "_Missing";
            serialized.ApplyModifiedPropertiesWithoutUndo();
            Assert.That(_driver.CountDrivableRenderers(), Is.Zero);
        }
    }
}
