using System;
using Convai.Editor.Vision;
using Convai.Runtime.Vision.Publishing;
using Convai.Runtime.Vision.Sources;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Editor
{
    /// <summary>
    ///     With the WebGL build target active, the publisher's inspector says which picture the build will
    ///     publish for the assignment and the WebGL Publishes setting, resolved as the publisher resolves it in
    ///     the player.
    /// </summary>
    internal sealed class VisionPublisherWebGLNoticeTests
    {
        private class TextureSource : MonoBehaviour, IVisionFrameSource
        {
            public bool IsCapturing => false;
            public long FrameCount => 0;
            public (int Width, int Height) FrameDimensions => (0, 0);
            public float TargetFrameRate => 15f;
            public string SourceId => "texture";
            public RenderTexture CurrentRenderTexture => null;
            public bool IsFrameReady => false;
#pragma warning disable CS0067
            public event Action FrameReady;
#pragma warning restore CS0067
            public void StartCapture() { }
            public void StopCapture() { }
        }

        private sealed class PageCanvasSource : TextureSource, IVisionPageCanvasSource
        {
            public string PageCanvasElementId => "vision-canvas";
        }

        private GameObject _go;
        private GameObject _child;
        private TextureSource _texture;
        private PageCanvasSource _pageCanvas;

        [SetUp]
        public void SetUp()
        {
            _go = new GameObject("Stage Camera");
            _child = new GameObject("Rig");
            _child.transform.SetParent(_go.transform);
            _texture = _go.AddComponent<TextureSource>();
            _pageCanvas = _go.AddComponent<PageCanvasSource>();
        }

        [TearDown]
        public void TearDown() => UnityEngine.Object.DestroyImmediate(_go);

        [Test]
        public void AnAssignedPageCanvasSource_IsWhatWebGLPublishes_WhateverTheSetting()
        {
            MonoBehaviour source = ConvaiVisionPublisherEditor.WebGLFrameSource(
                _pageCanvas, new MonoBehaviour[] { _texture, _pageCanvas }, _go);

            Assert.That(source, Is.SameAs(_pageCanvas));
            foreach (VisionWebGLPublishSource setting in Enum.GetValues(typeof(VisionWebGLPublishSource)))
            {
                (string title, string message) = ConvaiVisionPublisherEditor.WebGLNotice(_pageCanvas, source, setting);
                Assert.That(title, Is.EqualTo("WebGL Publishes A Page Canvas"));
                Assert.That(message, Does.Contain("not the game view"));
                Assert.That(message, Does.Contain("WebGL Publishes does not apply to a page canvas source"),
                    "the setting below the notice may say Game View: the notice says it is not what decides");
            }
        }

        [Test]
        public void AnAssignedTextureSource_DecidesAlone_AndWebGLPublishesItsPicture()
        {
            MonoBehaviour source = ConvaiVisionPublisherEditor.WebGLFrameSource(
                _texture, new MonoBehaviour[] { _texture, _pageCanvas }, _go);

            Assert.That(source, Is.SameAs(_texture), "a page canvas source next to the assigned one is not taken");
            (string title, string message) = ConvaiVisionPublisherEditor.WebGLNotice(
                _texture, source, VisionWebGLPublishSource.FrameSource);
            Assert.That(title, Is.EqualTo("WebGL Publishes The Frame Source"));
            Assert.That(message, Is.EqualTo("A WebGL build publishes this frame source's picture, as other platforms do."),
                "the source is named by the field and the caption above: not a third time, and nothing about a camera");
        }

        [Test]
        public void AnAssignedCameraSource_IsSaidToLeaveTheScreensUiOut()
        {
            var camera = _go.AddComponent<CameraVisionFrameSource>();

            (string _, string message) = ConvaiVisionPublisherEditor.WebGLNotice(
                camera, camera, VisionWebGLPublishSource.FrameSource);

            Assert.That(message, Does.EndWith("Screen Space - Overlay UI is not in it."),
                "what the character will and will not see");
        }

        [Test]
        public void AnAssignedTextureSource_WithTheGameViewAskedFor_IsNotStarted_AndTheNoticeSaysHowToPublishIt()
        {
            (string title, string message) = ConvaiVisionPublisherEditor.WebGLNotice(
                _texture, _texture, VisionWebGLPublishSource.GameView);

            Assert.That(title, Is.EqualTo("WebGL Publishes The Game View"));
            Assert.That(message, Does.Contain("UI included").And.Contain("does not start the frame source"));
            Assert.That(message, Does.Contain("Play Mode in the Editor still publishes the frame source"),
                "the Editor shows the frame source published while the build will not");
            Assert.That(message, Does.EndWith("set WebGL Publishes to Frame Source."), "what to do to publish the source");
        }

        [Test]
        public void AnAssignedComponentThatIsNoFrameSource_IsNotUsed_AndTheNoticeNamesWhatThePublisherFinds()
        {
            var light = _go.AddComponent<NotAFrameSource>();

            Assert.That(ConvaiVisionPublisherEditor.AssignedFrameSource(light), Is.Null);
            Assert.That(ConvaiVisionPublisherEditor.AssignedFrameSource(_texture), Is.SameAs(_texture));
            Assert.That(
                ConvaiVisionPublisherEditor.WebGLFrameSource(light, new MonoBehaviour[] { _texture, _pageCanvas }, _go),
                Is.SameAs(_pageCanvas), "as the publisher resolves it: as if nothing were assigned");
            Assert.That(
                ConvaiVisionPublisherEditor.WebGLFrameSource(light, Array.Empty<MonoBehaviour>(), _go), Is.Null);
        }

        [Test]
        public void WithoutAnAssignment_TheFirstLocalPageCanvasSource_IsWhatWebGLPublishes()
        {
            MonoBehaviour source = ConvaiVisionPublisherEditor.WebGLFrameSource(
                null, new MonoBehaviour[] { _texture, _pageCanvas }, _go);

            Assert.That(source, Is.SameAs(_pageCanvas));
            (string title, string message) = ConvaiVisionPublisherEditor.WebGLNotice(
                null, source, VisionWebGLPublishSource.FrameSource);
            Assert.That(title, Is.EqualTo("WebGL Publishes A Page Canvas"));
            Assert.That(message, Does.StartWith("Source is empty").And.Contain("WebGL Publishes does not apply to it"));
            Assert.That(message, Does.Contain("Found: Stage Camera"), "which source the build will take");
        }

        [Test]
        public void WithoutAnAssignment_ACameraSourceOfThePublishersObject_ComesBeforeOtherTextureSources()
        {
            var childSource = _child.AddComponent<TextureSource>();
            var childCamera = _child.AddComponent<CameraVisionFrameSource>();
            var ownCamera = _go.AddComponent<CameraVisionFrameSource>();

            Assert.That(
                ConvaiVisionPublisherEditor.WebGLFrameSource(
                    null, new MonoBehaviour[] { childSource, childCamera, ownCamera }, _go),
                Is.SameAs(ownCamera), "as the publisher takes it on every platform");
            Assert.That(
                ConvaiVisionPublisherEditor.WebGLFrameSource(null, new MonoBehaviour[] { childSource, childCamera }, _go),
                Is.SameAs(childSource), "otherwise the first one found");
        }

        [Test]
        public void WithoutAnAssignment_AFoundTextureSource_IsNamed()
        {
            MonoBehaviour source = ConvaiVisionPublisherEditor.WebGLFrameSource(null, new MonoBehaviour[] { _texture }, _go);

            Assert.That(source, Is.SameAs(_texture));
            (string title, string message) = ConvaiVisionPublisherEditor.WebGLNotice(
                null, source, VisionWebGLPublishSource.FrameSource);
            Assert.That(title, Is.EqualTo("WebGL Publishes The Frame Source"));
            Assert.That(message, Does.StartWith("Source is empty, so a WebGL build uses the frame source on this object or its children."));
            Assert.That(message, Does.Contain("Found: Stage Camera"));
        }

        [Test]
        public void WithoutAnySource_WebGLPublishesTheGameView_AndTheNoticeSaysHowToPublishACamera()
        {
            MonoBehaviour source = ConvaiVisionPublisherEditor.WebGLFrameSource(null, Array.Empty<MonoBehaviour>(), _go);

            Assert.That(source, Is.Null);
            foreach (VisionWebGLPublishSource setting in Enum.GetValues(typeof(VisionWebGLPublishSource)))
            {
                (string title, string message) = ConvaiVisionPublisherEditor.WebGLNotice(null, source, setting);
                Assert.That(title, Is.EqualTo("No Frame Source: WebGL Publishes The Game View"),
                    "the setting may say Frame Source: the title says why the game view is published all the same");
                Assert.That(message, Does.StartWith("Without a frame source a WebGL build publishes the whole game view, UI included."));
                Assert.That(message, Does.Contain("Add a Camera Vision Frame Source"));
                Assert.That(message, Does.EndWith("Play Mode in the Editor publishes nothing without a frame source."),
                    "the Editor publishes a frame source's texture whatever the build target is");
            }
        }

        private sealed class NotAFrameSource : MonoBehaviour
        {
        }
    }
}
