using Convai.Modules.BodyLanguage.Core.Policy;
using NUnit.Framework;

namespace Convai.Tests.EditMode.BodyLanguage
{
    /// <summary>
    ///     POCO coverage for <see cref="CameraDistanceLod" /> ( Feature D): anchor
    ///     exactness at the authored breakpoints, monotonicity across the whole domain, and the
    ///     slew-rate constant the controller applies on top of this pure mapping.
    /// </summary>
    public sealed class CameraDistanceLodTests
    {
        [TestCase(0f, 0.7f)]
        [TestCase(0.5f, 0.7f)]
        [TestCase(1f, 0.7f)]
        [TestCase(2.5f, 1.0f)]
        [TestCase(4f, 1.0f)]
        [TestCase(6f, 1.0f)]
        [TestCase(12f, 1.3f)]
        [TestCase(50f, 1.3f)]
        public void ScaleForDistance_AnchorsExactly(float distanceMeters, float expected) =>
            Assert.That(CameraDistanceLod.ScaleForDistance(distanceMeters), Is.EqualTo(expected).Within(1e-5f));

        [Test]
        public void ScaleForDistance_MidpointBetweenNearAndNeutral_IsHalfway()
        {
            float mid = (CameraDistanceLod.NearDistanceMeters + CameraDistanceLod.NeutralNearDistanceMeters) * 0.5f;
            float expected = (CameraDistanceLod.NearScale + CameraDistanceLod.NeutralScale) * 0.5f;

            Assert.That(CameraDistanceLod.ScaleForDistance(mid), Is.EqualTo(expected).Within(1e-4f));
        }

        [Test]
        public void ScaleForDistance_MidpointBetweenNeutralAndFar_IsHalfway()
        {
            float mid = (CameraDistanceLod.NeutralFarDistanceMeters + CameraDistanceLod.FarDistanceMeters) * 0.5f;
            float expected = (CameraDistanceLod.NeutralScale + CameraDistanceLod.FarScale) * 0.5f;

            Assert.That(CameraDistanceLod.ScaleForDistance(mid), Is.EqualTo(expected).Within(1e-4f));
        }

        [Test]
        public void ScaleForDistance_IsMonotoneNonDecreasing_AcrossTheDomain()
        {
            float previous = CameraDistanceLod.ScaleForDistance(0f);
            for (float d = 0f; d <= 20f; d += 0.1f)
            {
                float current = CameraDistanceLod.ScaleForDistance(d);
                Assert.That(current, Is.GreaterThanOrEqualTo(previous - 1e-5f),
                    $"Scale must never decrease as distance increases (d={d:F1}).");
                previous = current;
            }
        }

        [Test]
        public void ScaleForDistance_NegativeDistance_ClampsToNearScale() =>
            Assert.That(CameraDistanceLod.ScaleForDistance(-5f), Is.EqualTo(CameraDistanceLod.NearScale));

        [Test]
        public void MaxScaleChangePerSecond_MatchesTheAuthoredSlewRate() =>
            Assert.That(CameraDistanceLod.MaxScaleChangePerSecond, Is.EqualTo(0.5f),
                "The  spec pins the slew rate at 0.5 scale-units/second — a change here must be deliberate.");
    }
}
