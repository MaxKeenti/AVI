using System.Collections.Generic;

namespace Convai.Runtime.Embodiment.Face
{
    /// <summary>
    ///     Lip-sync blendshape output port. The <see cref="FacialBlendshapeCompositorHost" /> writes
    ///     the mesh, and clears driven weights when the lip-sync layer stops receiving submissions.
    /// </summary>
    internal interface ILipSyncBlendshapeOutputSink
    {
        void PushFrame(IReadOnlyList<BlendshapeTargetKey> targets, IReadOnlyList<float> weights, int count);

        void SetSpeechActive(bool isActive);
    }
}
