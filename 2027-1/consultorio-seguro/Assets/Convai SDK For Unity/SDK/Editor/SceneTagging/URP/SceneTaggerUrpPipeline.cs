using Convai.Editor.SceneTagging;
using Convai.Shared.Compatibility;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Convai.SceneTagging.Editor.URP
{
    [InitializeOnLoad]
    internal sealed class SceneTaggerUrpPipeline : ISceneTaggerRenderPipeline
    {
        private readonly Dictionary<long, ColorAdjustments> _exposure = new();
        private readonly Dictionary<long, VolumeStack> _stacks = new();
        private readonly Dictionary<long, Volume> _volumes = new();
        static SceneTaggerUrpPipeline() => SceneTaggerRenderPipelines.Adapters.Add(new SceneTaggerUrpPipeline());
        public bool SupportsCurrentPipeline => GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset;
        public bool SupportsReflectionProbes => true;
        public void Configure(Camera camera, Scene sourceScene, List<Object> resources)
        {
            UniversalAdditionalCameraData data = camera.GetUniversalAdditionalCameraData();
            data.renderPostProcessing = true;
            data.antialiasing = AntialiasingMode.None;
            // Avoid every authored volume's layer without changing project layers.
            var authored = SceneTaggerRenderPipelines.LoadedComponents<Volume>(sourceScene).Select(v => v.gameObject.layer).ToHashSet();
            int layer = SceneTaggerRenderPipelines.CaptureVolumeLayer;
            while (layer >= 8 && authored.Contains(layer)) layer--;
            if (layer < 8) throw new System.InvalidOperationException("No unused volume layer is available for isolated capture.");
            data.volumeLayerMask = 1 << layer;
            data.volumeTrigger = camera.transform;
            var go = new GameObject("Capture exposure") { hideFlags = HideFlags.HideAndDontSave, layer = layer };
            SceneManager.MoveGameObjectToScene(go, camera.scene);
            Volume volume = go.AddComponent<Volume>();
            volume.enabled = false;
            volume.isGlobal = true;
            volume.priority = float.MaxValue;
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            profile.hideFlags = HideFlags.HideAndDontSave;
            resources.Add(profile);
            volume.sharedProfile = profile;
            // Override every effect with its inactive default so project defaults (bloom, vignette,
            // grading, grain, motion blur...) never reach the capture; then neutral tonemapping.
            if (VolumeManager.instance.isInitialized)
                foreach (System.Type type in VolumeManager.instance.baseComponentTypeArray) profile.Add(type, true);
            if (!profile.TryGet(out Tonemapping tonemapping)) tonemapping = profile.Add<Tonemapping>(true);
            if (!profile.TryGet(out ColorAdjustments exposure)) exposure = profile.Add<ColorAdjustments>(true);
            resources.AddRange(profile.components);
            tonemapping.mode.value = TonemappingMode.Neutral;
            long id = ConvaiObjectId.Of(camera);
            _volumes[id] = volume;
            _exposure[id] = exposure;
        }
        public void SetExposure(Camera camera, float stops)
        {
            if (_exposure.TryGetValue(ConvaiObjectId.Of(camera), out ColorAdjustments exposure) && exposure) exposure.postExposure.value = stops;
        }
        public void SetLight(Light light, float illuminance, float radius, bool specular) => light.intensity = illuminance * radius * radius;
        // Point lights are additional lights in URP; mobile and Quest assets often disable them.
        public bool RendersPointLights => (GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset)?.additionalLightsRenderingMode != LightRenderingMode.Disabled;
        private void SetVolumeEnabled(long id, bool enabled)
        {
            if (_volumes.TryGetValue(id, out Volume volume) && volume) volume.enabled = enabled;
        }
        public void Cleanup(long id)
        {
            SetVolumeEnabled(id, false);
            _volumes.Remove(id);
            _exposure.Remove(id);
            if (_stacks.TryGetValue(id, out VolumeStack stack)) VolumeManager.instance.DestroyStack(stack);
            _stacks.Remove(id);
        }
        public void Render(Camera camera, RenderTexture destination)
        {
            var request = new UniversalRenderPipeline.SingleCameraRequest { destination = destination };
            if (!RenderPipeline.SupportsRenderRequest(camera, request)) throw new System.NotSupportedException("URP does not support this camera render request.");
            // SingleCameraRequest skips URP's normal camera-stack volume update. Without this,
            // captures inherit the previous camera's post effects and exposure recovery has no effect.
            var volumes = VolumeManager.instance;
            VolumeStack previous = volumes.stack;
            long id = ConvaiObjectId.Of(camera);
            // Pipeline reinitialization invalidates every stack owned by VolumeManager.
            if (!_stacks.TryGetValue(id, out VolumeStack stack) || stack == null || !stack.isValid)
                _stacks[id] = stack = volumes.CreateStack();
            SetVolumeEnabled(id, true);
            try
            {
                camera.TryGetComponent(out UniversalAdditionalCameraData data);
                volumes.Update(stack, data && data.volumeTrigger ? data.volumeTrigger : camera.transform, data ? data.volumeLayerMask : (LayerMask)~0);
                volumes.stack = stack;
                // A previous capture may have closed its preview scene during this Editor frame.
                // Refresh native culling before URP reads probes from that now-disposed scene.
                ReflectionProbe.UpdateCachedState();
                RenderPipeline.SubmitRenderRequest(camera, request);
            }
            finally
            {
                if (previous != null && previous.isValid) volumes.stack = previous;
                else volumes.ResetMainStack();
                SetVolumeEnabled(id, false);
            }
        }
    }
}
