using System;
using System.Collections.Generic;
using System.Linq;
using Convai.Editor.UI;
using UnityEngine;

namespace Convai.Editor.SceneTagging
{
    /// <summary>Shared review rules for list rows, counts and bulk actions.</summary>
    internal static class SceneTaggerReview
    {
        private static readonly string[] RelevanceReasons = { "useful object scale", "large object", "small object", "multiple visible parts", "multiple materials", "recognizable object label", "structural surface", "authored object name", "plain engine shape", "authored panel surface", "low geometric detail", "low visual detail" };
        internal static bool Eligible(SceneTaggerRow row) => row.IsCurrent && row.Status != SceneTaggerStatus.Applied && !Working(row);
        internal static bool Removable(SceneTaggerRow row) => row.Status != SceneTaggerStatus.Applied && !Working(row);
        internal static bool Ready(SceneTaggerRow row) => Complete(row) && row.Status != SceneTaggerStatus.Applied;
        internal static bool Complete(SceneTaggerRow row) => row.IsCurrent && string.IsNullOrEmpty(row.Error) && !row.PendingAnalysis && string.IsNullOrWhiteSpace(row.Note) && (row.Status == SceneTaggerStatus.Ready || row.Status == SceneTaggerStatus.Applied);
        internal static bool Attention(SceneTaggerRow row) => !row.IsCurrent || row.Status == SceneTaggerStatus.Attention || row.Status != SceneTaggerStatus.Skipped && !string.IsNullOrEmpty(row.Error);
        internal static bool NeedsAnalysis(SceneTaggerRow row) => !Complete(row) && !Attention(row) && row.Status != SceneTaggerStatus.Skipped;
        internal static bool NeedsIncludedAnalysis(SceneTaggerRow row) => row.Included && Eligible(row) && NeedsAnalysis(row);
        /// <summary>Failed rows that a retry can still reach: present in the scene, unapplied and not already running.</summary>
        internal static string NeedAttention(int count) => count == 1 ? "1 needs attention" : $"{count} need attention";
        internal static bool Retryable(SceneTaggerRow row) => Attention(row) && Eligible(row);
        internal static string SummaryTitle(SceneTaggerState state) => state switch
        {
            SceneTaggerState.NeedsAttention => "Analysis Finished With Problems",
            SceneTaggerState.Cancelled => "Analysis Cancelled",
            _ => "Analysis Complete"
        };
        internal static string ConfidenceLabel(SceneTaggerRow row) => Complete(row) ? $"{row.Confidence:P0} (uncalibrated)" : "pending";
        internal static bool HasUsableImage(SceneTaggerRow row) => row.Evidence?.Png != null && (string.IsNullOrEmpty(row.Evidence.Failure) || row.Evidence.LowInformation);
        internal static bool Working(SceneTaggerRow row) => row.Status == SceneTaggerStatus.Capturing || row.Status == SceneTaggerStatus.Analyzing;
        // Queued rows belong to the active run, so their old state and recovery advice would be misleading.
        private const string Queued = "Queued for analysis in this run.";
        // Names the single-row button in the detail pane that retries this row.
        private static string RetryAction(SceneTaggerRow row) => HasUsableImage(row) ? "Analyze Saved Image" : "Auto Recapture & Analyze";
        internal static string Status(SceneTaggerRow row, bool queued = false)
        {
            if (!row.IsCurrent) return "Object Missing";
            if (row.Status == SceneTaggerStatus.Applied) return "Applied";
            if (Working(row)) return "Processing";
            if (queued) return "Waiting";
            if (row.Status == SceneTaggerStatus.Skipped) return "Skipped";
            if (Attention(row)) return ConvaiEditorChips.NeedsAttention.Content.text;
            if (row.PendingAnalysis || !string.IsNullOrWhiteSpace(row.Note)) return "Needs Analysis";
            if (Complete(row)) return row.Included ? "Included" : "Not Included";
            return "Not Analyzed";
        }
        internal static string Recovery(SceneTaggerRow row, bool queued = false)
        {
            if (!row.IsCurrent) return "The reviewed object no longer exists in the current editor scene.";
            if (queued) return Queued;
            if (!string.IsNullOrEmpty(row.Note)) return "A refinement note is saved. Analyze the note or clear it before Apply.";
            if (!string.IsNullOrEmpty(row.Error)) return $"{row.Error}\nTo retry, choose {RetryAction(row)}.";
            if (row.PendingAnalysis) return $"This saved view has not been analyzed. Choose {RetryAction(row)}.";
            return Complete(row) ? "Review the image and suggested text before applying." : $"Exploration stopped before this object was analyzed. Choose {RetryAction(row)}.";
        }
        internal static string Tooltip(SceneTaggerRow row, bool queued = false) => (row.IsCurrent ? DisplayPath(row.Target) : "Object missing") +
            $"\nLocal relevance: {row.Significance:P0} ({Reasons(row)})\nSource: {SourceLabel(row)}\n" + Recovery(row, queued) + (string.IsNullOrEmpty(row.Note) ? "" : "\nSaved refinement note: " + row.Note);
        /// <summary>Hierarchy path for display. <see cref="SceneTaggerDiscovery.StablePath" /> stays the ordering key.</summary>
        internal static string DisplayPath(GameObject target)
        {
            string path = target.name;
            for (Transform parent = target.transform.parent; parent; parent = parent.parent) path = parent.name + "/" + path;
            return path;
        }
        internal static string Reasons(SceneTaggerRow row)
        {
            var reasons = new List<string>();
            if (row.Explicit) reasons.Add("explicitly selected");
            for (int i = 0; i < RelevanceReasons.Length; i++) if ((row.SignificanceReasons & (1u << i)) != 0) reasons.Add(RelevanceReasons[i]);
            return reasons.Count == 0 ? "eligible scene geometry" : string.Join(", ", reasons);
        }
        internal static string EvidencePlaceholder(SceneTaggerRow row, bool queued = false)
        {
            if (Working(row) || queued) return "The selected object's saved image will appear here.";
            if (row.Source == SceneTaggerSource.MetadataCache || row.Source == SceneTaggerSource.IdenticalGeometry) return "This suggestion was reused. The previous image was not saved.";
            if (!string.IsNullOrEmpty(row.Error)) return "No usable image was saved for this object. Choose Auto Recapture & Analyze.";
            if (row.Status == SceneTaggerStatus.Candidate) return "No image was saved before exploration stopped. Choose Auto Recapture & Analyze.";
            return "No saved image is available for this suggestion.";
        }
        internal static string EvidenceCaption(SceneTaggerRow row, bool editing, bool queued = false)
        {
            if (editing) return "Adjust this isolated view. Use View saves it for later batch analysis; Use & Analyze saves and analyzes it now. The object and Scene view camera are not moved.";
            if (queued) return Queued;
            if (!string.IsNullOrEmpty(row.Error)) return HasUsableImage(row) ? "This image is still available. To retry, choose Analyze Saved Image, or Edit View first if the image itself is wrong." : "No usable image was captured. To retry, choose Auto Recapture & Analyze.";
            if (row.PendingAnalysis) return "Saved view needs analysis. The suggestion and score still belong to the previous image. Choose Analyze Saved Image.";
            if (row.Status == SceneTaggerStatus.Candidate) return HasUsableImage(row) ? "Exploration stopped before this image was analyzed. Choose Analyze Saved Image." : "Exploration stopped before an image was captured. Choose Auto Recapture & Analyze.";
            if (row.Source == SceneTaggerSource.AdjustedView) return "This adjusted view was used for the object's most recent description.";
            return "Image used for this suggestion. It may differ from the Scene view.";
        }
        internal static string SourceLabel(SceneTaggerRow row) => row.Source switch
        {
            SceneTaggerSource.IdenticalGeometry => "Identical geometry",
            SceneTaggerSource.AdjustedView => "Adjusted view",
            SceneTaggerSource.RestoredReview => "Restored review (no saved image)",
            SceneTaggerSource.ReleasedImage => "Applied result (image released)",
            SceneTaggerSource.MetadataCache => "Metadata cache (no saved image)",
            _ => "Capture"
        };
        internal static string SearchText(SceneTaggerRow row) =>
            string.Join(" ", row.Name, row.Target ? row.Target.name : "", row.Description, row.Note, row.Error, SourceLabel(row));

        // Keep the selected row searchable under the text it had when editing began.
        internal static bool Matches(SceneTaggerRow row, string search, string editingSnapshot = null) =>
            string.IsNullOrEmpty(search) || SearchText(row).IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0 ||
            editingSnapshot != null && editingSnapshot.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0;

        internal static IOrderedEnumerable<SceneTaggerRow> Sort(IEnumerable<SceneTaggerRow> rows) => rows.OrderByDescending(r => r.Status == SceneTaggerStatus.Ready || r.Status == SceneTaggerStatus.Applied)
            .ThenByDescending(r => r.Confidence).ThenByDescending(r => r.Significance)
            .ThenBy(r => r.Target ? r.Target.name : r.GlobalId, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal);
    }
}
