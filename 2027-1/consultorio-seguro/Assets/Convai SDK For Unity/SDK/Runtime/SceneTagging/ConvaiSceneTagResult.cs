using System.Collections.Generic;

namespace Convai.Runtime.SceneTagging
{
    /// <summary>
    ///     Why a Scene Auto Tagger run, or the analysis of one object, did not succeed.
    /// </summary>
    public enum ConvaiSceneTagFailure
    {
        /// <summary>No failure.</summary>
        None = 0,

        /// <summary>
        ///     The request was rejected before or by the service: a missing or malformed character ID, duplicate or
        ///     empty target IDs, a missing or shared anchor, a renderer listed by two targets, text over its limit, or an
        ///     image the service refused.
        /// </summary>
        InvalidRequest = 1,

        /// <summary>No Convai API key is saved in the project settings.</summary>
        MissingApiKey = 2,

        /// <summary>The API key is invalid, or it has no access to the character.</summary>
        Unauthorized = 3,

        /// <summary>The account's plan usage limit is reached.</summary>
        UsageLimitReached = 4,

        /// <summary>Requests were rate limited and still failed after waiting and retrying.</summary>
        RateLimited = 5,

        /// <summary>The service returned an error it could not recover from. Retrying later may succeed.</summary>
        ServiceError = 6,

        /// <summary>
        ///     No usable answer arrived: the service could not be reached, or the native client could not read its
        ///     answer. The native client reports both the same way.
        /// </summary>
        NetworkError = 7,

        /// <summary>The service answered, but the answer did not describe the object that was sent.</summary>
        InvalidResponse = 8,

        /// <summary>
        ///     The Scene Auto Tagger native libraries are missing, damaged, or not available on this platform.
        /// </summary>
        NativeCoreUnavailable = 9,

        /// <summary>
        ///     No usable image of the view could be captured. Returned by <c>DescribeViewAsync</c>; <c>TagAsync</c>
        ///     reports capture problems per object as <see cref="ConvaiSceneTagObjectStatus.CaptureFailed" />.
        /// </summary>
        CaptureFailed = 10
    }

    /// <summary>
    ///     Outcome for one target of a Scene Auto Tagger run.
    /// </summary>
    public enum ConvaiSceneTagObjectStatus
    {
        /// <summary>The object has a name and description.</summary>
        Tagged = 0,

        /// <summary>The object was not sent for analysis because the run stopped first. See the run's failure.</summary>
        NotAnalyzed = 1,

        /// <summary>
        ///     The object cannot be tagged: its anchor is inactive or not in a loaded scene, it has no enabled mesh
        ///     renderers, it has more than <see cref="ConvaiSceneTagTarget.MaxRenderers" /> renderers, or it belongs to a
        ///     Convai character or player.
        /// </summary>
        NotEligible = 2,

        /// <summary>No usable image of the object could be captured.</summary>
        CaptureFailed = 3,

        /// <summary>
        ///     The capture shows too little visual detail to describe, and
        ///     <see cref="ConvaiSceneTagRequest.IncludeLowInformation" /> was <c>false</c>.
        /// </summary>
        LowInformation = 4,

        /// <summary>The object was sent, but no usable description came back. See the object's failure.</summary>
        AnalysisFailed = 5
    }

    /// <summary>
    ///     Stage of a running Scene Auto Tagger run.
    /// </summary>
    public enum ConvaiSceneTagPhase
    {
        /// <summary>Rendering an image of each object.</summary>
        Capturing = 0,

        /// <summary>Waiting for the vision service to describe the captured objects.</summary>
        Analyzing = 1
    }

    /// <summary>
    ///     Progress report for a running Scene Auto Tagger run.
    /// </summary>
    public readonly struct ConvaiSceneTagProgress
    {
        /// <summary>Creates a progress report.</summary>
        public ConvaiSceneTagProgress(ConvaiSceneTagPhase phase, int completed, int total)
        {
            Phase = phase;
            Completed = completed;
            Total = total;
        }

        /// <summary>Current stage.</summary>
        public ConvaiSceneTagPhase Phase { get; }

        /// <summary>Objects finished in the current stage.</summary>
        public int Completed { get; }

        /// <summary>Objects in the current stage.</summary>
        public int Total { get; }
    }

    /// <summary>
    ///     Name and description proposed for one target, or the reason there is none.
    /// </summary>
    public sealed class ConvaiSceneTagObjectResult
    {
        internal ConvaiSceneTagObjectResult(string id, ConvaiSceneTagObjectStatus status, ConvaiSceneTagFailure failure,
            string name, string description, float confidence, string message, object handle)
        {
            Id = id;
            Status = status;
            Failure = failure;
            Name = name ?? "";
            Description = description ?? "";
            Confidence = confidence;
            Message = message ?? "";
            Handle = handle;
        }

        /// <summary>The <see cref="ConvaiSceneTagTarget.Id" /> of the target this result belongs to.</summary>
        public string Id { get; }

        /// <summary>Outcome for this target.</summary>
        public ConvaiSceneTagObjectStatus Status { get; }

        /// <summary>
        ///     Why analysis failed when <see cref="Status" /> is <see cref="ConvaiSceneTagObjectStatus.AnalysisFailed" />;
        ///     otherwise <see cref="ConvaiSceneTagFailure.None" />.
        /// </summary>
        public ConvaiSceneTagFailure Failure { get; }

        /// <summary><c>true</c> when <see cref="Status" /> is <see cref="ConvaiSceneTagObjectStatus.Tagged" />.</summary>
        public bool IsTagged => Status == ConvaiSceneTagObjectStatus.Tagged;

        /// <summary>Proposed object name, or an empty string when the object is not tagged.</summary>
        public string Name { get; }

        /// <summary>Proposed object description, or an empty string when the object is not tagged.</summary>
        public string Description { get; }

        /// <summary>The model's confidence in the proposal, from 0 to 1. Zero when the object is not tagged.</summary>
        public float Confidence { get; }

        /// <summary>Human-readable detail for a result that is not tagged. Empty when tagged.</summary>
        public string Message { get; }

        /// <summary>Opaque link to the capture this result came from. Only the SDK reads it.</summary>
        internal object Handle { get; }

        /// <summary>
        ///     Returns a copy of this result with caller-edited text, for example to apply a corrected name. The copy
        ///     keeps the link to the original capture.
        /// </summary>
        /// <param name="name">Replacement name.</param>
        /// <param name="description">Replacement description.</param>
        public ConvaiSceneTagObjectResult WithText(string name, string description) =>
            new(Id, Status, Failure, name, description, Confidence, Message, Handle);
    }

    /// <summary>
    ///     A short name and a description of the environment in a view, or the reason there is none.
    /// </summary>
    public sealed class ConvaiSceneDescriptionResult
    {
        internal ConvaiSceneDescriptionResult(ConvaiSceneTagFailure failure, string message, string name, string description, float confidence)
        {
            Failure = failure;
            Message = message ?? "";
            Name = name ?? "";
            Description = description ?? "";
            Confidence = confidence;
        }

        /// <summary><c>true</c> when a name and description were returned.</summary>
        public bool Succeeded => Failure == ConvaiSceneTagFailure.None;

        /// <summary>Why there is no description, or <see cref="ConvaiSceneTagFailure.None" />.</summary>
        public ConvaiSceneTagFailure Failure { get; }

        /// <summary>Human-readable detail for <see cref="Failure" />. Empty on success.</summary>
        public string Message { get; }

        /// <summary>Short label for the setting, such as "Hotel lobby". Empty on failure.</summary>
        public string Name { get; }

        /// <summary>
        ///     Description draft of the visible environment as a whole, suitable as
        ///     <see cref="ConvaiSceneTagRequest.SceneDescription" /> after review. Empty on failure.
        /// </summary>
        public string Description { get; }

        /// <summary>The model's confidence, from 0 to 1. Zero on failure.</summary>
        public float Confidence { get; }
    }

    /// <summary>
    ///     Result of a Scene Auto Tagger run.
    /// </summary>
    public sealed class ConvaiSceneTagResult
    {
        internal ConvaiSceneTagResult(ConvaiSceneTagFailure failure, string message, IReadOnlyList<ConvaiSceneTagObjectResult> objects)
        {
            Failure = failure;
            Message = message ?? "";
            Objects = objects ?? new ConvaiSceneTagObjectResult[0];
        }

        /// <summary><c>true</c> when the run finished without a run-level failure. Check each object's status as well.</summary>
        public bool Succeeded => Failure == ConvaiSceneTagFailure.None;

        /// <summary>
        ///     Run-level failure: an invalid request, missing credentials, unavailable native libraries, or an
        ///     account problem that stopped the run. <see cref="ConvaiSceneTagFailure.None" /> otherwise.
        /// </summary>
        public ConvaiSceneTagFailure Failure { get; }

        /// <summary>Human-readable detail for <see cref="Failure" />. Empty on success.</summary>
        public string Message { get; }

        /// <summary>
        ///     One result per target, in request order. Empty when <see cref="Failure" /> is
        ///     <see cref="ConvaiSceneTagFailure.InvalidRequest" /> because the request itself was rejected.
        /// </summary>
        public IReadOnlyList<ConvaiSceneTagObjectResult> Objects { get; }
    }
}
