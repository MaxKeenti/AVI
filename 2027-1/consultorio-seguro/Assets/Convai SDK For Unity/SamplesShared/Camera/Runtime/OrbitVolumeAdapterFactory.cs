// Copyright (c) Convai. Licensed under the Convai SDK license. See LICENSE in the package root.

using UnityEngine.Rendering;
#if CONVAI_ORBIT_URP
using UnityEngine.Rendering.Universal;
#endif
#if CONVAI_ORBIT_HDRP
using UnityEngine.Rendering.HighDefinition;
#endif

namespace Convai.Sample.Camera
{
    /// <summary>
    ///     Factory for creating pipeline-specific <see cref="IOrbitVolumeAdapter" /> instances.
    /// </summary>
    public static class OrbitVolumeAdapterFactory
    {
        /// <summary>
        ///     Creates a Volume adapter for the active render pipeline asset
        ///     (<see cref="GraphicsSettings.currentRenderPipeline" />).
        ///     <para>
        ///         Returns the URP adapter under a URP asset and the HDRP adapter under an HDRP asset,
        ///         when that pipeline's 17.x package is installed. Otherwise returns the built-in adapter,
        ///         which has no depth of field.
        ///     </para>
        /// </summary>
        /// <returns>Non-null adapter instance. Never fails.</returns>
        /// <example>
        ///     <code>
        ///     IOrbitVolumeAdapter adapter = OrbitVolumeAdapterFactory.Create();
        ///     if (adapter.IsSupported)
        ///         adapter.TryApplyDepthOfField(camera, 2.8f, 1.5f);
        ///     </code>
        /// </example>
        public static IOrbitVolumeAdapter Create()
        {
            RenderPipelineAsset pipeline = GraphicsSettings.currentRenderPipeline;
#if CONVAI_ORBIT_URP
            if (pipeline is UniversalRenderPipelineAsset)
                return new OrbitUrpVolumeAdapter();
#endif
#if CONVAI_ORBIT_HDRP
            if (pipeline is HDRenderPipelineAsset)
                return new OrbitHdrpVolumeAdapter();
#endif
            return new OrbitBuiltinVolumeAdapter();
        }
    }
}
