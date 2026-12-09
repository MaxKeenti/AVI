using System.Collections.Generic;
using System.Reflection;
using Convai.Modules.Emotion.Profiles;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Emotion
{
    /// <summary>
    ///     Persona-baseline data-model tests for <see cref="ConvaiEmotionProfile" /> and
    ///     <see cref="EmotionExpressivenessEntry" />: <c>OnValidate</c> clamps and
    ///     <see cref="ConvaiEmotionProfile.GetExpressivenessGain" />.
    /// </summary>
    [TestFixture]
    public sealed class EmotionProfilePersonaBaselineTests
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
        public void OnValidate_ClampsBaselineIntensity()
        {
            ConvaiEmotionProfile profile = ConvaiEmotionProfile.CreateDefault();
            try
            {
                SetPrivateField(profile, "baselineIntensity", 5f);
                InvokeOnValidate(profile);
                Assert.That(profile.BaselineIntensity, Is.EqualTo(1f));

                SetPrivateField(profile, "baselineIntensity", -2f);
                InvokeOnValidate(profile);
                Assert.That(profile.BaselineIntensity, Is.EqualTo(0f));
            }
            finally
            {
                Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void OnValidate_ClampsExpressivenessGain()
        {
            ConvaiEmotionProfile profile = ConvaiEmotionProfile.CreateDefault();
            try
            {
                var entries = new List<EmotionExpressivenessEntry>
                {
                    new("joy", 10f),
                    new("anger", -3f)
                };
                SetPrivateField(profile, "expressiveness", entries);

                InvokeOnValidate(profile);

                Assert.That(profile.GetExpressivenessGain("joy"), Is.EqualTo(2f));
                Assert.That(profile.GetExpressivenessGain("anger"), Is.EqualTo(0f));
            }
            finally
            {
                Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void GetExpressivenessGain_IsCaseInsensitive()
        {
            ConvaiEmotionProfile profile = ConvaiEmotionProfile.CreateDefault();
            try
            {
                var entries = new List<EmotionExpressivenessEntry> { new("Joy", 1.5f) };
                SetPrivateField(profile, "expressiveness", entries);

                Assert.That(profile.GetExpressivenessGain("joy"), Is.EqualTo(1.5f));
            }
            finally
            {
                Object.DestroyImmediate(profile);
            }
        }
    }
}
