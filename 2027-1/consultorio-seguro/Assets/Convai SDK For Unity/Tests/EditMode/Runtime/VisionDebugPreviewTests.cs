using System;
using System.Reflection;
using Convai.Runtime.Vision.Debug;
using Convai.Runtime.Vision.Sources;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Runtime
{
    public class VisionDebugPreviewTests
    {
        private GameObject _root;
        private FakeFrameSource _source;
        private VisionDebugPreview _preview;

        [SetUp]
        public void SetUp()
        {
            _root = new GameObject("VisionDebugPreviewTests");
            _source = _root.AddComponent<FakeFrameSource>();
            _preview = _root.AddComponent<VisionDebugPreview>();
            SetPrivateField(_preview, "_frameSourceComponent", _source);
        }

        [TearDown]
        public void TearDown()
        {
            if (_root != null)
                Object.DestroyImmediate(_root);
        }

        [Test]
        public void OnEnable_WhenNoRawImageAssigned_CreatesVisibleOverlayPreview()
        {
            InvokePrivate(_preview, "OnEnable");

            RawImage previewImage = GetPrivateField<RawImage>(_preview, "_previewImage");

            Assert.That(previewImage, Is.Not.Null);
            Assert.That(previewImage.gameObject.activeInHierarchy, Is.True);
            Assert.That(previewImage.GetComponentInParent<Canvas>(), Is.Not.Null);
        }

        [Test]
        public void FrameReady_WhenOverlayPreviewCreated_AssignsCurrentRenderTexture()
        {
            var texture = new RenderTexture(64, 32, 24, RenderTextureFormat.ARGB32);
            texture.Create();
            _source.CurrentRenderTexture = texture;

            try
            {
                InvokePrivate(_preview, "OnEnable");
                _source.RaiseFrameReady();

                RawImage previewImage = GetPrivateField<RawImage>(_preview, "_previewImage");

                Assert.That(previewImage.texture, Is.SameAs(texture));
            }
            finally
            {
                texture.Release();
                Object.DestroyImmediate(texture);
            }
        }

        [Test]
        public void OnEnable_WithoutAnAssignedSourceOrAVisionPublisher_PreviewsNoSource()
        {
            SetPrivateField(_preview, "_frameSourceComponent", null);

            InvokePrivate(_preview, "OnEnable");

            Assert.That(GetPrivateField<IVisionFrameSource>(_preview, "_frameSource"), Is.Null,
                "a frame source on the preview's own object is not necessarily the published one");
        }

        [Test]
        public void Update_KeepsTheAssignedSource_WhenAnotherSceneSourceHasATexture()
        {
            _source.IsCapturing = false;

            GameObject otherSourceObject = new("OtherVisionSource");
            var otherSource = otherSourceObject.AddComponent<FakeFrameSource>();
            var texture = new RenderTexture(64, 32, 24, RenderTextureFormat.ARGB32);
            texture.Create();
            otherSource.CurrentRenderTexture = texture;

            try
            {
                InvokePrivate(_preview, "OnEnable");
                InvokePrivate(_preview, "Update");

                RawImage previewImage = GetPrivateField<RawImage>(_preview, "_previewImage");

                Assert.That(GetPrivateField<IVisionFrameSource>(_preview, "_frameSource"), Is.SameAs(_source));
                Assert.That(previewImage.texture, Is.Null);
            }
            finally
            {
                texture.Release();
                Object.DestroyImmediate(texture);
                Object.DestroyImmediate(otherSourceObject);
            }
        }

        [Test]
        public void GetFrameSourceName_IncludesSourceIdAndGameObjectPath()
        {
            GameObject childObject = new("ChildSource");
            childObject.transform.SetParent(_root.transform, false);
            var childSource = childObject.AddComponent<FakeFrameSource>();

            string label = (string)typeof(VisionDebugPreview)
                .GetMethod("GetFrameSourceName", BindingFlags.NonPublic | BindingFlags.Static)
                ?.Invoke(null, new object[] { childSource });

            Assert.That(label, Is.EqualTo("VisionDebugPreviewTests/ChildSource [fake] (FakeFrameSource)"));
        }

        private static T GetPrivateField<T>(VisionDebugPreview preview, string fieldName) where T : class =>
            typeof(VisionDebugPreview)
                .GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?.GetValue(preview) as T;

        private static void SetPrivateField(VisionDebugPreview preview, string fieldName, object value) =>
            typeof(VisionDebugPreview)
                .GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?.SetValue(preview, value);

        private static void InvokePrivate(VisionDebugPreview preview, string methodName) =>
            typeof(VisionDebugPreview)
                .GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?.Invoke(preview, Array.Empty<object>());

        private sealed class FakeFrameSource : MonoBehaviour, IVisionFrameSource
        {
            public bool IsCapturing { get; set; } = true;
            public long FrameCount { get; private set; }
            public (int Width, int Height) FrameDimensions => (64, 32);
            public float TargetFrameRate => 10;
            public string SourceId => "fake";
            public RenderTexture CurrentRenderTexture { get; set; }
            public bool IsFrameReady => CurrentRenderTexture != null;
            public event Action FrameReady;
            public void StartCapture() { }
            public void StopCapture() { }

            public void RaiseFrameReady()
            {
                FrameCount++;
                FrameReady?.Invoke();
            }
        }
    }
}
