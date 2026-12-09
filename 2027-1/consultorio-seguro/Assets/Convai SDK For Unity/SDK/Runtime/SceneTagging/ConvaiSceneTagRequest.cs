using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Convai.Runtime.SceneTagging
{
    /// <summary>
    ///     Capture detail for a Scene Auto Tagger run.
    /// </summary>
    public enum ConvaiSceneTagQuality
    {
        /// <summary>Smaller images, up to 16 objects per vision request. Faster and uses fewer requests.</summary>
        Fast = 0,

        /// <summary>Larger images, up to 9 objects per vision request. Slower, and reads fine detail better.</summary>
        Accurate = 1
    }

    /// <summary>
    ///     One object for the Scene Auto Tagger to name and describe.
    /// </summary>
    /// <remarks>
    ///     By default the object is every active mesh renderer under <see cref="Anchor" />, stopping at child
    ///     objects that carry their own <c>ConvaiWorldObject</c> or that are anchors of other targets in the
    ///     same request, and at objects that another target lists as explicit renderers, including their children. Pass <see cref="Renderers" />
    ///     to tag a caller-defined group instead, for example several meshes that together form one object but do
    ///     not share a parent.
    /// </remarks>
    public sealed class ConvaiSceneTagTarget
    {
        /// <summary>Longest accepted <see cref="Note" />, in UTF-16 code units.</summary>
        public const int MaxNoteLength = 300;

        /// <summary>
        ///     Most renderers one target can have. The native camera planner accepts at most this many renderers
        ///     per capture; split larger objects into several targets.
        /// </summary>
        public const int MaxRenderers = 4096;

        /// <summary>Creates a target.</summary>
        /// <param name="id">
        ///     Caller-owned identifier, unique within the request. It is returned unchanged on the matching
        ///     <see cref="ConvaiSceneTagObjectResult" /> and is never sent to Convai.
        /// </param>
        /// <param name="anchor">
        ///     Scene object that represents the target. Applying a result writes the metadata to this object.
        /// </param>
        /// <param name="renderers">
        ///     Optional explicit renderer set. When <c>null</c>, the anchor's active child renderers are used.
        ///     The set is copied, so later changes to the collection do not affect the target.
        /// </param>
        /// <param name="note">Optional correction for this object. See <see cref="Note" />.</param>
        public ConvaiSceneTagTarget(string id, GameObject anchor, IEnumerable<Renderer> renderers = null, string note = null)
        {
            Id = id;
            Anchor = anchor;
            Renderers = renderers?.ToArray();
            Note = note?.Trim() ?? "";
        }

        /// <summary>Caller-owned identifier, unique within the request.</summary>
        public string Id { get; }

        /// <summary>Scene object that represents the target and receives metadata on apply.</summary>
        public GameObject Anchor { get; }

        /// <summary>Explicit renderer set, or <c>null</c> to use the anchor's active child renderers.</summary>
        public IReadOnlyList<Renderer> Renderers { get; }

        /// <summary>
        ///     Correction for this object only, as in the window's <b>Analyze with note</b>, for example "This is a
        ///     reading lamp, not a microphone." The result reflects it unless the image clearly contradicts it. Use
        ///     <see cref="ConvaiSceneTagRequest.Focus" /> for guidance that applies to every object. Empty when not set.
        /// </summary>
        public string Note { get; }
    }

    /// <summary>
    ///     Input for a Scene Auto Tagger run: the objects to tag and the guidance the vision model receives.
    /// </summary>
    /// <remarks>
    ///     The request is read once when the run starts. Changing it afterwards does not affect that run. Existing
    ///     <c>ConvaiWorldObject</c> on an anchor is sent as the previous proposal, as in the window.
    /// </remarks>
    public sealed class ConvaiSceneTagRequest
    {
        /// <summary>
        ///     Largest number of targets one request accepts: the same as the window's largest discovery run (the
        ///     upper end of its <b>Candidate limit</b> setting).
        /// </summary>
        public const int MaxTargets = 300;

        /// <summary>Longest accepted <see cref="SceneDescription" />, in UTF-16 code units.</summary>
        public const int MaxSceneDescriptionLength = 800;

        /// <summary>Longest accepted <see cref="Focus" />, in UTF-16 code units.</summary>
        public const int MaxFocusLength = 400;

        /// <summary>
        ///     Convai character whose knowledge and voice shape the names and descriptions. Required, and the
        ///     project API key must have access to it.
        /// </summary>
        public string CharacterId { get; set; } = "";

        /// <summary>Objects to tag. Each needs a unique <see cref="ConvaiSceneTagTarget.Id" />.</summary>
        public IList<ConvaiSceneTagTarget> Targets { get; } = new List<ConvaiSceneTagTarget>();

        /// <summary>Optional description of the whole scene, for example "a small museum gallery".</summary>
        public string SceneDescription { get; set; } = "";

        /// <summary>Optional instructions for what descriptions should emphasize, for example "function and material".</summary>
        public string Focus { get; set; } = "";

        /// <summary>Capture detail. Defaults to <see cref="ConvaiSceneTagQuality.Fast" />.</summary>
        public ConvaiSceneTagQuality Quality { get; set; } = ConvaiSceneTagQuality.Fast;

        /// <summary>
        ///     When <c>true</c>, objects whose capture shows little visual detail (for example a plain box) are still
        ///     sent for analysis. When <c>false</c>, they are returned as
        ///     <see cref="ConvaiSceneTagObjectStatus.LowInformation" /> without a request.
        /// </summary>
        public bool IncludeLowInformation { get; set; }
    }
}
