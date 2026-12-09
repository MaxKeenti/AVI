using System;
using System.Linq;
using Convai.Editor.Ownership;
using Convai.Modules.Gaze.Data;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Editor
{
    public sealed class ConvaiPersonalityDeferredEditTests
    {
        private ConvaiGazeProfile _asset;
        private ConvaiGazeProfile _replacement;
        private ConvaiGazeProfile _assigned;
        private GameObject _host;
        private string _assetPath;
        private EditorApplication.CallbackFunction _pending;
        private ConvaiPersonalityHelper<ConvaiGazeProfile, Transform> _helper;

        [SetUp]
        public void SetUp()
        {
            // CreateInstance, not CreateDefault: the built-in default is marked DontSave, and Unity
            // asserts when such an object is written to the project.
            _asset = ScriptableObject.CreateInstance<ConvaiGazeProfile>();
            _assetPath = AssetDatabase.GenerateUniqueAssetPath("Assets/ConvaiPersonalityDeferredEditTest.asset");
            AssetDatabase.CreateAsset(_asset, _assetPath);
            _asset.name = "Original";
            _replacement = ScriptableObject.CreateInstance<ConvaiGazeProfile>();
            _assigned = _asset;
            _host = new GameObject("Personality Owner");
            _helper = new ConvaiPersonalityHelper<ConvaiGazeProfile, Transform>(null, _ => _assigned,
                (Action<ConvaiGazeProfile, Transform>)null, null, null, null);
        }

        [TearDown]
        public void TearDown()
        {
            if (_pending != null) EditorApplication.delayCall -= _pending;
            _pending = null;
            if (_host != null) Object.DestroyImmediate(_host);
            if (_replacement != null) Object.DestroyImmediate(_replacement);
            if (!string.IsNullOrEmpty(_assetPath)) AssetDatabase.DeleteAsset(_assetPath);
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void StaleOwner_SkipsConfirmationOrWrite(bool duringConfirmation, bool destroyOwner)
        {
            bool confirmed = false;
            bool applied = false;
            Queue(_host.transform, () =>
            {
                confirmed = true;
                if (duringConfirmation) InvalidateOwner(destroyOwner);
                return true;
            }, target =>
            {
                applied = true;
                target.name = "Changed";
            });
            Assert.That(confirmed, Is.False, "Confirmation must wait until after the draw pass.");
            Assert.That(applied, Is.False);
            if (!duringConfirmation) InvalidateOwner(destroyOwner);

            _pending();

            Assert.That(confirmed, Is.EqualTo(duringConfirmation));
            Assert.That(applied, Is.False);
            Assert.That(_asset.name, Is.EqualTo("Original"));
            if (!destroyOwner) Assert.That(_assigned, Is.SameAs(_replacement));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CurrentTarget_StillAppliesToProjectAsset(bool ownerless)
        {
            int confirmations = 0;
            Queue(ownerless ? null : _host.transform, () => { confirmations++; return true; },
                target => target.name = "Changed");
            Assert.That(_asset.name, Is.EqualTo("Original"));

            _pending();

            Assert.That(confirmations, Is.EqualTo(1));
            Assert.That(_asset.name, Is.EqualTo("Changed"));
            Assert.That(_assigned, Is.SameAs(_asset));
        }

        private void InvalidateOwner(bool destroyOwner)
        {
            if (destroyOwner) Object.DestroyImmediate(_host);
            else _assigned = _replacement;
        }

        private void Queue(Transform owner, Func<bool> confirm, Action<ConvaiGazeProfile> apply)
        {
            Delegate[] before = EditorApplication.delayCall?.GetInvocationList() ?? Array.Empty<Delegate>();
            _helper.ConfirmAndApply(_asset, owner, confirm, apply);
            _pending = (EditorApplication.CallbackFunction)EditorApplication.delayCall.GetInvocationList()
                .Except(before).Single();
            EditorApplication.delayCall -= _pending;
        }
    }
}
