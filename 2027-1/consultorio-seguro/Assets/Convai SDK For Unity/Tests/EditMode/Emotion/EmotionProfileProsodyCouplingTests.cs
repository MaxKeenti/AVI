using System.Reflection;
using Convai.Modules.Emotion.Profiles;
using NUnit.Framework;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Emotion
{
    /// <summary>
    ///     Data-model tests for <see cref="ConvaiEmotionProfile" />'s <c>prosodyCoupling</c>
    ///     field: <c>OnValidate</c> clamp01 and NaN fallback. The default and per-temperament
    ///     values live alongside the other demeanor preset checks in
    ///     <see cref="EmotionProfileDemeanorPresetTests" />.
    /// </summary>
    [TestFixture]
    public sealed class EmotionProfileProsodyCouplingTests
    {
        private static void SetPrivateField(object target, string fieldName, object value)
        {
            FieldInfo field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(field, $"Missing field {fieldName}.");
            field.SetValue(target, value);
        }

        private static void InvokeOnValidate(ConvaiEmotionProfile profile)
        {
            MethodInfo onValidate = typeof(ConvaiEmotionProfile).GetMethod(
                "OnValidate", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(onValidate, "ConvaiEmotionProfile must declare OnValidate.");
            onValidate.Invoke(profile, null);
        }

        [Test]
        public void OnValidate_ClampsProsodyCoupling_ToUnitRange()
        {
            ConvaiEmotionProfile profile = ConvaiEmotionProfile.CreateDefault();
            try
            {
                SetPrivateField(profile, "prosodyCoupling", 5f);
                InvokeOnValidate(profile);
                Assert.That(profile.ProsodyCoupling, Is.EqualTo(1f));

                SetPrivateField(profile, "prosodyCoupling", -5f);
                InvokeOnValidate(profile);
                Assert.That(profile.ProsodyCoupling, Is.EqualTo(0f));
            }
            finally
            {
                Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void OnValidate_NaNFallsBackToZero()
        {
            ConvaiEmotionProfile profile = ConvaiEmotionProfile.CreateDefault();
            try
            {
                SetPrivateField(profile, "prosodyCoupling", float.NaN);

                InvokeOnValidate(profile);

                Assert.That(profile.ProsodyCoupling, Is.EqualTo(0f));
            }
            finally
            {
                Object.DestroyImmediate(profile);
            }
        }
    }
}
