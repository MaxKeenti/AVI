using Convai.Domain.Abstractions;
using Convai.Modules.LipSync.Editor;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.LipSync
{
    public class ConvaiLipSyncDriftMonitorWindowTests
    {
        private sealed class Identity : MonoBehaviour, ICharacterIdentitySource
        {
            public string CharacterId => " char-1 ";
        }

        [Test]
        public void TrackIdOf_ReadsAndTrimsIdentityOnTheTargetsObject()
        {
            var go = new GameObject("Identity");
            try
            {
                Assert.That(ConvaiLipSyncDriftMonitorWindow.TrackIdOf(go.transform), Is.Null);
                go.AddComponent<Identity>();
                Assert.That(ConvaiLipSyncDriftMonitorWindow.TrackIdOf(go.transform), Is.EqualTo("char-1"));
            }
            finally { Object.DestroyImmediate(go); }
        }

        [Test]
        public void TrackIdOf_NullTarget_ReturnsNull() =>
            Assert.That(ConvaiLipSyncDriftMonitorWindow.TrackIdOf(null), Is.Null);
    }
}
