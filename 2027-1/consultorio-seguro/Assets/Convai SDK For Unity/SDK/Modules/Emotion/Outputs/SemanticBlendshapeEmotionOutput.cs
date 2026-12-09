using System;
using System.Collections.Generic;
using Convai.Domain.Embodiment.Interfaces;
using Convai.Domain.Embodiment.Semantics;
using Convai.Modules.Emotion.Compilation;
using Convai.Modules.Emotion.Profiles;
using Convai.Runtime.Embodiment.Face;
using Convai.Runtime.Embodiment.Rig;
using UnityEngine;

namespace Convai.Modules.Emotion.Outputs
{
    /// <summary>Rig-independent semantic face output for the AAA expression planner.</summary>
    internal sealed class SemanticBlendshapeEmotionOutput : IFacialBlendshapeSource
    {
        private const int ChannelCount = (int)StandardBlendshape.TongueOut + 1;
        private const float WriteEpsilon = 0.0001f;
        private readonly List<BlendshapeTargetKey>[] _targetsBySemantic = new List<BlendshapeTargetKey>[ChannelCount];
        private readonly List<BlendshapeTargetKey> _generalTargets = new(48);
        private readonly List<float> _generalWeights = new(48);
        private readonly List<BlendshapeTargetKey> _mouthTargets = new(32);
        private readonly List<float> _mouthWeights = new(32);

        private FacialBlendshapeCompositorHost _compositor;
        private Component _source;

        public Component SourceComponent => _source;
        public string SourceName => _source != null ? _source.name : nameof(SemanticBlendshapeEmotionOutput);

        internal int ResolvedSemanticCount { get; private set; }

        private static readonly StandardBlendshape[] BindingSemantics =
            (StandardBlendshape[])Enum.GetValues(typeof(StandardBlendshape));

        /// <param name="model">
        ///     The recipes the planner evaluates. Only their channels can ever carry weight, so only
        ///     those are reported to the rig when missing. The controller rebuilds this binding with
        ///     the new model whenever the recipes change.
        /// </param>
        internal void Bind(Component owner, IStandardRigBinding rig, FacialBlendshapeCompositorHost compositor,
            CompiledEmotionModel model)
        {
            Unbind();
            _source = owner;
            _compositor = compositor;
            if (rig == null || compositor == null) return;

            var driven = new bool[ChannelCount];
            CompiledExpressionRecipe[] recipes = model?.Recipes ?? Array.Empty<CompiledExpressionRecipe>();
            foreach (CompiledExpressionRecipe recipe in recipes)
            foreach (EmotionExpressionChannel channel in recipe.Channels)
            {
                int index = (int)channel.Semantic;
                if (index >= 0 && index < ChannelCount) driven[index] = true;
            }

            var standard = rig as StandardRigBinding;
            using var report = StandardRigBinding.BeginBlendshapeBinding(rig);
            // Enum values have gaps; those numeric slots are not missing rig semantics.
            foreach (StandardBlendshape semantic in BindingSemantics)
            {
                int index = (int)semantic;
                var targets = new List<BlendshapeTargetKey>(2);
                if (CollectTargets(rig, standard, semantic, !driven[index], targets) <= 0) continue;
                _targetsBySemantic[index] = targets;
                ResolvedSemanticCount++;
            }
        }

        // Every semantic stays bound, so ResolvedSemanticCount and the targets are unchanged, but a
        // semantic no recipe drives is looked up without registering it as requested. Otherwise the
        // rig's missing-shapes warning lists shapes that nothing would ever write (all 58 semantics
        // were requested, so an ARKit rig always reported its 6 unmapped eyelid semantics).
        private static int CollectTargets(IStandardRigBinding rig, StandardRigBinding standard,
            StandardBlendshape semantic, bool probeOnly, List<BlendshapeTargetKey> targets)
        {
            if (!probeOnly || standard == null)
                return BlendshapeTargetCollector.CollectAllMatches(rig, semantic, targets);
            if (!standard.TryPeekBlendshape(semantic, out SkinnedMeshRenderer mesh, out int index) ||
                mesh.sharedMesh == null)
                return 0;
            return BlendshapeTargetCollector.CollectAllMatches(
                rig.FacialMeshes, mesh.sharedMesh.GetBlendShapeName(index), targets);
        }

        internal void Apply(float[] semanticWeights)
        {
            if (_compositor == null || semanticWeights == null) return;
            _generalTargets.Clear();
            _generalWeights.Clear();
            _mouthTargets.Clear();
            _mouthWeights.Clear();

            int count = Mathf.Min(ChannelCount, semanticWeights.Length);
            for (int i = 0; i < count; i++)
            {
                float weight = semanticWeights[i];
                List<BlendshapeTargetKey> targets = _targetsBySemantic[i];
                if (weight <= WriteEpsilon || targets == null) continue;

                bool mouth = IsMouthOrJaw((StandardBlendshape)i);
                List<BlendshapeTargetKey> targetBuffer = mouth ? _mouthTargets : _generalTargets;
                List<float> weightBuffer = mouth ? _mouthWeights : _generalWeights;
                for (int t = 0; t < targets.Count; t++)
                {
                    targetBuffer.Add(targets[t]);
                    weightBuffer.Add(weight);
                }
            }

            if (_generalTargets.Count > 0)
                _compositor.SubmitLayer(this, FacialBlendshapeLayers.EmotionGeneral,
                    _generalTargets, _generalWeights, _generalTargets.Count);
            else
                _compositor.ClearLayer(this, FacialBlendshapeLayers.EmotionGeneral);
            if (_mouthTargets.Count > 0)
                _compositor.SubmitLayer(this, FacialBlendshapeLayers.EmotionMouth,
                    _mouthTargets, _mouthWeights, _mouthTargets.Count);
            else
                _compositor.ClearLayer(this, FacialBlendshapeLayers.EmotionMouth);
        }

        internal void Unbind()
        {
            if (_compositor != null)
            {
                _compositor.ClearLayer(this, FacialBlendshapeLayers.EmotionGeneral);
                _compositor.ClearLayer(this, FacialBlendshapeLayers.EmotionMouth);
            }

            for (int i = 0; i < _targetsBySemantic.Length; i++)
                _targetsBySemantic[i] = null;
            ResolvedSemanticCount = 0;
            _compositor = null;
            _source = null;
        }

        private static bool IsMouthOrJaw(StandardBlendshape semantic) =>
            (int)semantic >= (int)StandardBlendshape.JawForward;
    }
}
