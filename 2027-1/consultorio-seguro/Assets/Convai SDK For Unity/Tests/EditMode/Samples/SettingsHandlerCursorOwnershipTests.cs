using System.Reflection;
using Convai.Runtime.Settings;
using Convai.Sample.UI.Settings;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Samples
{
    public sealed class SettingsHandlerCursorOwnershipTests
    {
        private sealed class TestSettingsHandler : SettingsHandler
        {
            internal override CursorLockMode CursorLockState { get; set; }
            internal override bool CursorVisible { get; set; }
        }

        [TestCase(CursorLockMode.Locked)]
        [TestCase(CursorLockMode.Confined)]
        public void SettingsHandler_PanelAndDisable_RestoreCapturedCursorState(CursorLockMode initialLockMode)
        {
            var go = new GameObject("SettingsHandler");
            try
            {
                go.SetActive(false);
                SettingsHandler handler = go.AddComponent<TestSettingsHandler>();
                var panelController = new ConvaiSettingsPanelController();
                SetPrivateField(handler, "_panelController", panelController);
                SetPrivateField(handler, "_initialized", true);
                handler.CursorLockState = initialLockMode;
                handler.CursorVisible = false;

                // Batch Editors cannot lock the native cursor. Drive the real handler with cursor
                // state that accepts both modes, retaining exact restoration and unsubscribe checks.
                InvokeLifecycle(handler, "OnEnable");
                panelController.Open();
                Assert.That(handler.CursorLockState, Is.EqualTo(CursorLockMode.None));
                Assert.That(handler.CursorVisible, Is.True);

                // A gameplay controller may relock the cursor while settings are still open.
                handler.CursorLockState = initialLockMode;
                handler.CursorVisible = false;
                InvokeLifecycle(handler, "LateUpdate");
                Assert.That(handler.CursorLockState, Is.EqualTo(CursorLockMode.None));
                Assert.That(handler.CursorVisible, Is.True);

                panelController.Close();
                Assert.That(handler.CursorLockState, Is.EqualTo(initialLockMode));
                Assert.That(handler.CursorVisible, Is.False);

                CursorLockMode nextLockMode = initialLockMode == CursorLockMode.Locked
                    ? CursorLockMode.Confined
                    : CursorLockMode.Locked;
                handler.CursorLockState = nextLockMode;
                panelController.Open();
                InvokeLifecycle(handler, "OnDisable");
                Assert.That(handler.CursorLockState, Is.EqualTo(nextLockMode),
                    "reopening must capture the latest gameplay cursor state");
                Assert.That(handler.CursorVisible, Is.False);

                panelController.Close();
                panelController.Open();
                Assert.That(handler.CursorLockState, Is.EqualTo(nextLockMode));
                Assert.That(handler.CursorVisible, Is.False,
                    "a disabled handler must no longer react to panel visibility");
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        private static void SetPrivateField(SettingsHandler handler, string name, object value)
        {
            FieldInfo field = typeof(SettingsHandler).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, $"Missing settings field {name}.");
            field.SetValue(handler, value);
        }

        private static void InvokeLifecycle(SettingsHandler handler, string methodName)
        {
            // Reflect on the base component so its private lifecycle callbacks run on the test double.
            MethodInfo method = typeof(SettingsHandler).GetMethod(methodName,
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null, $"Missing lifecycle callback {methodName}.");
            method.Invoke(handler, null);
        }
    }
}
