using Convai.Editor.SceneTagging;
using Convai.Shared.Compatibility;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Convai.SceneTagging.Editor.HDRP
{
    [InitializeOnLoad]
    internal sealed class SceneTaggerHdrpPipeline : ISceneTaggerRenderPipeline
    {
        private readonly Dictionary<long, Exposure> _exposure = new();
        private readonly Dictionary<long, Volume> _volumes = new();
        static SceneTaggerHdrpPipeline() => SceneTaggerRenderPipelines.Adapters.Add(new SceneTaggerHdrpPipeline());
        public bool SupportsCurrentPipeline => GraphicsSettings.currentRenderPipeline is HDRenderPipelineAsset;
        public bool SupportsReflectionProbes => false;
        public void Configure(Camera camera, Scene sourceScene, List<Object> resources)
        {
            var data = camera.gameObject.AddComponent<HDAdditionalCameraData>();
            data.clearColorMode = HDAdditionalCameraData.ClearColorMode.Color;
            data.backgroundColorHDR = camera.backgroundColor;
            data.antialiasing = HDAdditionalCameraData.AntialiasingMode.None;
            // Avoid every authored volume's layer without changing project layers.
            var authored = SceneTaggerRenderPipelines.LoadedComponents<Volume>(sourceScene).Select(v => v.gameObject.layer).ToHashSet();
            int layer = SceneTaggerRenderPipelines.CaptureVolumeLayer;
            while (layer >= 8 && authored.Contains(layer)) layer--;
            if (layer < 8) throw new System.InvalidOperationException("No unused volume layer is available for isolated capture.");
            data.volumeLayerMask = 1 << layer;
            data.volumeAnchorOverride = camera.transform;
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
            // Fixed exposure has no eye adaptation between probes. The studio rig is the only light:
            // no sky, fog, screen-space reflections or GI, ambient occlusion, bloom or vignette.
            Exposure exposure = profile.Add<Exposure>();
            exposure.mode.Override(ExposureMode.Fixed);
            exposure.fixedExposure.Override(0);
            exposure.compensation.Override(0);
            profile.Add<Tonemapping>().mode.Override(TonemappingMode.Neutral);
            VisualEnvironment environment = profile.Add<VisualEnvironment>();
            environment.skyType.Override(0);
            environment.skyAmbientMode.Override(SkyAmbientMode.Dynamic);
            profile.Add<Fog>().enabled.Override(false);
            profile.Add<ScreenSpaceReflection>().enabled.Override(false);
            profile.Add<GlobalIllumination>().enable.Override(false);
            profile.Add<ScreenSpaceAmbientOcclusion>().intensity.Override(0);
            profile.Add<Bloom>().intensity.Override(0);
            profile.Add<Vignette>().intensity.Override(0);
            resources.AddRange(profile.components);
            long id = ConvaiObjectId.Of(camera);
            _volumes[id] = volume;
            _exposure[id] = exposure;
        }
        public void SetExposure(Camera camera, float stops)
        {
            if (_exposure.TryGetValue(ConvaiObjectId.Of(camera), out Exposure exposure) && exposure) exposure.fixedExposure.value = -stops;
        }
        public void SetLight(Light light, float illuminance, float radius, bool specular)
        {
            if (!light.TryGetComponent(out HDAdditionalLightData data)) data = light.gameObject.AddComponent<HDAdditionalLightData>();
            data.affectSpecular = specular;
            // HDRP stores punctual intensity in candela.
            light.intensity = illuminance * radius * radius * SceneTaggerCaptureService.HdrpCandelaScale;
        }
        private void SetVolumeEnabled(long id, bool enabled)
        {
            if (_volumes.TryGetValue(id, out Volume volume) && volume) volume.enabled = enabled;
        }
        public void Cleanup(long id)
        {
            SetVolumeEnabled(id, false);
            _volumes.Remove(id);
            _exposure.Remove(id);
        }
        // Draft from Scene view also renders through here; its camera has no capture volume or rig.
        public void Render(Camera camera, RenderTexture destination)
        {
            var request = new RenderPipeline.StandardRequest { destination = destination };
            if (!RenderPipeline.SupportsRenderRequest(camera, request)) throw new System.NotSupportedException("HDRP does not support this camera render request.");
            long id = ConvaiObjectId.Of(camera);
            SetVolumeEnabled(id, true);
            try { RenderPipeline.SubmitRenderRequest(camera, request); }
            finally { SetVolumeEnabled(id, false); }
        }
    }
}
