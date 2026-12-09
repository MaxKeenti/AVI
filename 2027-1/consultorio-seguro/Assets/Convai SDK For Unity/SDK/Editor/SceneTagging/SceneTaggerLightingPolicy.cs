using UnityEngine;

namespace Convai.Editor.SceneTagging
{
    // Presentation acceptance thresholds ported from the Convai Unreal plugin's SceneAutoTaggerCapture.cpp
    // (neutral capture lighting). Rendering remains pipeline-specific.
    internal static class SceneTaggerLightingPolicy
    {
        internal static bool ShouldAttemptHighlightRecovery(SceneTaggerImageQuality Metrics)
        {
            bool bBroadShoulderCompression = Metrics.ShoulderFraction >= 0.38f
                && Metrics.MedianLuminance >= 205.0f
                && Metrics.P90Luminance >= 238.0f;
            bool bLiteralClipping = Metrics.ClippedFraction >= 0.10f
                && Metrics.P90Luminance >= 248.0f;
            return Metrics.ForegroundSamples >= 64
                && Metrics.ForegroundFraction >= 0.02f
                && Metrics.LowChromaFraction >= 0.60f
                && (bBroadShoulderCompression || bLiteralClipping);
        }

        internal static float ComputeHighlightRecoveryExposureBias(SceneTaggerImageQuality Metrics)
        {
            float ShoulderSeverity = Mathf.Clamp(
                (Metrics.ShoulderFraction - 0.35f) / 0.55f, 0.0f, 1.0f);
            float MedianSeverity = Mathf.Clamp(
                (Metrics.MedianLuminance - 205.0f) / 45.0f, 0.0f, 1.0f);
            float P90Severity = Mathf.Clamp(
                (Metrics.P90Luminance - 238.0f) / 17.0f, 0.0f, 1.0f);
            float ClipSeverity = Mathf.Clamp(Metrics.ClippedFraction / 0.60f, 0.0f, 1.0f);
            float Severity = Mathf.Clamp(
                ShoulderSeverity * 0.35f
                    + MedianSeverity * 0.25f
                    + P90Severity * 0.20f
                    + ClipSeverity * 0.20f,
                0.0f,
                1.0f);
            return Mathf.Lerp(-0.75f, -2.0f, Severity);
        }

        internal static bool PreferHighlightRecovery(
            SceneTaggerImageQuality Original,
            SceneTaggerImageQuality Recovery)
        {
            if (Recovery.ForegroundSamples < Mathf.RoundToInt(Original.ForegroundSamples * 0.80f)
                || Recovery.MeanLuminance < 56.0f
                || Recovery.MedianLuminance < 72.0f
                || Recovery.P90Luminance < 150.0f)
            {
                return false;
            }
            float RequiredShoulderReduction = Mathf.Max(
                0.08f,
                Original.ShoulderFraction * 0.18f);
            bool bRecoveredHeadroom = Original.P90Luminance - Recovery.P90Luminance >= 6.0f
                && Original.ShoulderFraction - Recovery.ShoulderFraction >= RequiredShoulderReduction;
            bool bRecoveredTone = Recovery.ToneSpan >= Original.ToneSpan + 4.0f;
            bool bRecoveredDetail = Recovery.InteriorDetail >= Original.InteriorDetail + 0.50f
                && Recovery.InteriorDetail >= Original.InteriorDetail * 1.08f;
            return bRecoveredHeadroom && (bRecoveredTone || bRecoveredDetail);
        }

        internal static bool ShouldAttemptDarkRecovery(SceneTaggerImageQuality Metrics)
        {
            return Metrics.ForegroundSamples >= 64
                && Metrics.ForegroundFraction >= 0.02f
                && Metrics.MedianLuminance < 48.0f
                && Metrics.P90Luminance < 112.0f;
        }

        internal static bool PreferDarkRecovery(
            SceneTaggerImageQuality Original,
            SceneTaggerImageQuality Recovery)
        {
            if (Recovery.ForegroundSamples < Mathf.RoundToInt(Original.ForegroundSamples * 0.80f)
                || Recovery.ShoulderFraction > 0.24f
                || Recovery.ClippedFraction > 0.04f)
            {
                return false;
            }
            bool bMeaningfullyBrighter = Recovery.MedianLuminance >= Original.MedianLuminance + 14.0f
                && Recovery.P90Luminance >= Original.P90Luminance + 18.0f;
            bool bRetainsStructure = Recovery.ToneSpan >= Mathf.Max(18.0f, Original.ToneSpan * 0.85f)
                && Recovery.InteriorDetail >= Original.InteriorDetail * 0.80f;
            return bMeaningfullyBrighter && bRetainsStructure;
        }

        internal static bool ShouldAttemptDimensionalReadabilityFloorRecovery(
            SceneTaggerImageQuality Metrics,
            bool bSuppressDirectSpecularHighlights)
        {
            return !bSuppressDirectSpecularHighlights
                && Metrics.ForegroundSamples >= 64
                && Metrics.ForegroundFraction >= 0.02f
                && Metrics.P25Luminance <= 32.0f
                && Metrics.MedianLuminance < 52.0f
                && Metrics.P90Luminance <= 220.0f
                && Metrics.ShoulderFraction <= 0.10f
                && Metrics.ClippedFraction <= 0.01f;
        }

        internal static bool PreferDimensionalReadabilityFloorRecovery(
            SceneTaggerImageQuality Original,
            SceneTaggerImageQuality Recovery)
        {
            bool bOriginalBelowFloor = Original.ForegroundSamples >= 64
                && Original.ForegroundFraction >= 0.02f
                && Original.P25Luminance <= 32.0f
                && Original.MedianLuminance < 52.0f;
            bool bSafeCoverage = Recovery.ForegroundSamples >= 64
                && Recovery.ForegroundSamples >= Mathf.RoundToInt(
                    Original.ForegroundSamples * 0.90f)
                && Recovery.ForegroundFraction >= Original.ForegroundFraction * 0.90f;
            bool bMeaningfulLift = Recovery.P25Luminance >= Original.P25Luminance - 2.0f
                && Recovery.MedianLuminance >= Original.MedianLuminance + 8.0f;
            bool bSafeHighlights = Recovery.P90Luminance <= 220.0f
                && Recovery.ShoulderFraction <= 0.10f
                && Recovery.ClippedFraction <= 0.01f;
            bool bStructureRetained = Recovery.ToneSpan >= Mathf.Max(
                36.0f,
                Original.ToneSpan * 0.85f)
                && Recovery.InteriorDetail >= Mathf.Max(
                    3.0f,
                    Original.InteriorDetail * 0.85f);
            return bOriginalBelowFloor
                && bSafeCoverage
                && bMeaningfulLift
                && bSafeHighlights
                && bStructureRetained;
        }

        // Key-only: a non-metallic broad face stays specular-suppressed.
        internal static bool PreferSevereDarkDimensionalKeyRecovery(
            SceneTaggerImageQuality Original,
            SceneTaggerImageQuality Recovery,
            bool bSuppressDirectSpecularHighlights,
            bool bAllowSuppressedSpecularRecovery)
        {
            if (bSuppressDirectSpecularHighlights && !bAllowSuppressedSpecularRecovery)
            {
                return false;
            }
            bool bPinnedSevereDark = Original.ForegroundSamples >= 64
                && Original.ForegroundFraction >= 0.02f
                && Original.P25Luminance <= 20.0f
                && Original.MedianLuminance <= 24.0f
                && Original.P90Luminance < 112.0f;
            bool bSafeCoverage = Recovery.ForegroundSamples >= 64
                && Recovery.ForegroundSamples >= Mathf.RoundToInt(
                    Original.ForegroundSamples * 0.80f)
                && Recovery.ForegroundFraction >= Original.ForegroundFraction * 0.80f;
            bool bNoLowerToneRegression = Recovery.P25Luminance >= Original.P25Luminance - 2.0f
                && Recovery.MedianLuminance >= Original.MedianLuminance - 2.0f;
            bool bSafeHighlights = Recovery.P90Luminance <= 220.0f
                && Recovery.ShoulderFraction <= 0.12f
                && Recovery.ClippedFraction <= 0.01f;
            bool bUpperStructureRevealed = Recovery.P90Luminance >= Mathf.Max(
                    96.0f,
                    Original.P90Luminance + 32.0f)
                && Recovery.ToneSpan >= Mathf.Max(
                    64.0f,
                    Original.ToneSpan + 24.0f)
                && Recovery.InteriorDetail >= Mathf.Max(
                    5.0f,
                    Mathf.Max(
                        Original.InteriorDetail + 1.0f,
                        Original.InteriorDetail * 1.10f));
            return bPinnedSevereDark
                && bSafeCoverage
                && bNoLowerToneRegression
                && bSafeHighlights
                && bUpperStructureRevealed;
        }

        // Leaves about 35 code values of highlight headroom, between half a stop and one stop.
        internal static float ComputePlanarDiffuseExposureBias(SceneTaggerImageQuality Metrics)
        {
            float SafeP90 = Mathf.Max(64.0f, Metrics.P90Luminance);
            return Mathf.Clamp(Mathf.Log(220.0f / SafeP90, 2.0f), 0.50f, 1.0f);
        }

        internal static bool ShouldAttemptPlanarDiffuseExposureRecovery(
            SceneTaggerImageQuality Metrics,
            bool bSuppressDirectSpecularHighlights,
            bool bAllowSuppressedSpecularRecovery)
        {
            return bSuppressDirectSpecularHighlights
                && !bAllowSuppressedSpecularRecovery
                && Metrics.ForegroundSamples >= 64
                && Metrics.ForegroundFraction >= 0.02f
                && Metrics.P25Luminance < 52.0f
                && Metrics.MedianLuminance < 88.0f
                && Metrics.P90Luminance < 214.0f
                && Metrics.ShoulderFraction <= 0.16f
                && Metrics.ClippedFraction <= 0.01f;
        }

        internal static bool PreferPlanarDiffuseExposureRecovery(
            SceneTaggerImageQuality Original,
            SceneTaggerImageQuality Recovery)
        {
            if (Recovery.ForegroundSamples < Mathf.RoundToInt(Original.ForegroundSamples * 0.80f)
                || Recovery.ForegroundFraction < Original.ForegroundFraction * 0.80f
                || Recovery.P90Luminance > 224.0f
                || Recovery.MedianLuminance > 170.0f
                || Recovery.ShoulderFraction > 0.18f
                || Recovery.ClippedFraction > 0.015f)
            {
                return false;
            }
            bool bMedianLifted = Recovery.MedianLuminance >= Original.MedianLuminance + 10.0f;
            bool bUpperTonesPreserved = Recovery.P90Luminance >= Original.P90Luminance - 4.0f;
            bool bLowerQuartileLifted = Recovery.P25Luminance >= Original.P25Luminance + 8.0f;
            bool bStrongDistributionLift = Recovery.P25Luminance >= Original.P25Luminance + 4.0f
                && Recovery.MedianLuminance >= Original.MedianLuminance + 12.0f
                && Recovery.P90Luminance >= Original.P90Luminance + 20.0f;
            bool bLowerTonesLifted = bMedianLifted
                && bUpperTonesPreserved
                && (bLowerQuartileLifted || bStrongDistributionLift);
            bool bStructureRetained = Recovery.ToneSpan >= Mathf.Max(
                24.0f,
                Original.ToneSpan * 0.70f)
                && Recovery.InteriorDetail >= Mathf.Max(
                    1.5f,
                    Original.InteriorDetail * 0.75f);
            return bLowerTonesLifted && bStructureRetained;
        }
    }
}
