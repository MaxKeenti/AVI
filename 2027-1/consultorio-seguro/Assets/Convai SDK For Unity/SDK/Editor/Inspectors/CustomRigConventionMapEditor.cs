using Convai.Editor.Diagnostics;
using Convai.Editor.Inspectors.Framework;
using Convai.Editor.UI;
using Convai.Runtime.Embodiment.Rig;
using UnityEditor;
using UnityEngine;
using Severity = Convai.Editor.AI.ConvaiModuleFindingSeverity;

namespace Convai.Editor.Inspectors
{
    /// <summary>
    ///     Convai inspector for <see cref="CustomRigConventionMap" /> — lets a user map Convai's
    ///     semantic blendshape ids to the concrete blendshape names on a custom character rig, for
    ///     rigs that don't already follow a recognised naming convention.
    /// </summary>
    [CustomEditor(typeof(CustomRigConventionMap))]
    internal sealed class CustomRigConventionMapEditor : ConvaiInspectorEditor
    {
        private CustomRigConventionMap Map => (CustomRigConventionMap)target;

        protected override string Title => "Custom Rig Convention Map";
        protected override string Subtitle => "Blendshape name mapping";
        protected override string Purpose =>
            "Maps Convai's semantic blendshape ids to the blendshape names on this character's rig. " +
            "Assign this asset when a rig uses its own naming instead of a recognized convention.";

        private bool _configured;
        private Severity _worst;

        protected override ConvaiChipFacts? ChipFacts => SetupFacts(_configured, _worst);

        protected override void OnRefresh()
        {
            var shapes = Map.Blendshapes;
            _configured = shapes != null && shapes.Count > 0;
            _worst = Severity.Ok;
            if (!_configured) return;
            for (int i = 0; i < shapes.Count; i++)
                if (string.IsNullOrWhiteSpace(shapes[i].BlendshapeName))
                {
                    _worst = Severity.Warning;
                    break;
                }
        }
    }
}
