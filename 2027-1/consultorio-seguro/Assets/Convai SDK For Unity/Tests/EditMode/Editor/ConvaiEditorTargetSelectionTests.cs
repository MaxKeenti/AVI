using System.Collections.Generic;
using Convai.Editor.UI;
using Convai.Tests.EditMode.Fixtures;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Editor
{
    /// <summary>
    ///     One test per clause of the rule Convai feature windows use to pick the character they
    ///     work on. See <see cref="ConvaiEditorTargetSelection" />.
    /// </summary>
    public sealed class ConvaiEditorTargetSelectionTests
    {
        private sealed class SelectionTarget : MonoBehaviour
        {
        }

        private readonly List<GameObject> _created = new();

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject go in _created)
            {
                if (go != null) Object.DestroyImmediate(go);
            }

            _created.Clear();
        }

        private GameObject Create(string name, Transform parent = null)
        {
            var go = new GameObject(name);
            if (parent != null) go.transform.SetParent(parent);
            _created.Add(go);
            return go;
        }

        private SelectionTarget CreateTarget(string name, Transform parent = null) =>
            Create(name, parent).AddComponent<SelectionTarget>();

        [Test]
        public void FollowAnyObject_SelectionUnderAListedTarget_ReturnsTheTargetsObject()
        {
            SelectionTarget target = CreateTarget("Character");
            GameObject child = Create("Child", target.transform);
            Assert.That(ConvaiEditorTargetSelection.FollowAnyObject(child, null, new[] { target }), Is.EqualTo(target.gameObject));
        }

        [Test]
        public void FollowAnyObject_PlainSceneObject_ReturnsThatObject()
        {
            GameObject subject = Create("Subject");
            Assert.That(ConvaiEditorTargetSelection.FollowAnyObject(subject, null, new SelectionTarget[0]), Is.EqualTo(subject));
        }

        [Test]
        public void FollowAnyObject_NothingSelected_KeepsCurrent()
        {
            GameObject subject = Create("Subject");
            Assert.That(ConvaiEditorTargetSelection.FollowAnyObject(null, subject, new SelectionTarget[0]), Is.EqualTo(subject));
        }

        [Test]
        public void InitialAnyObjectPick_PrefersSelectedPlainObject_OverTheOnlyCharacter()
        {
            GameObject subject = Create("New Character Root");
            SelectionTarget other = CreateTarget("Existing Character");
            Assert.That(ConvaiEditorTargetSelection.InitialAnyObjectPick(subject, null, new[] { other }, true),
                Is.SameAs(subject));
        }

        [Test]
        public void InitialAnyObjectPick_KeepsPlainObject_WhenFollowingIsOff()
        {
            GameObject subject = Create("Remembered Root");
            SelectionTarget other = CreateTarget("Selected Character");
            Assert.That(ConvaiEditorTargetSelection.InitialAnyObjectPick(other.gameObject, subject, new[] { other }, false),
                Is.SameAs(subject));
        }

        [Test]
        public void QueuedPick_ChangesTargetAndReportBeforeLayout_AndKeepsThemThroughRepaint()
        {
            SelectionTarget first = CreateTarget("First");
            SelectionTarget second = CreateTarget("Second");
            var chooser = new ConvaiEditorCharacterChooser<SelectionTarget>();
            int reportControls = 0;
            int changes = 0;
            chooser.EnableHeaderPicker(null, () =>
            {
                reportControls = chooser.Target == first ? 1 : 3;
                changes++;
            }, nameof(ConvaiEditorTargetSelectionTests), false, false);
            chooser.SetTarget(first);
            chooser.QueuePick(second);

            chooser.ApplyPick(EventType.MouseUp);
            chooser.ApplyPick(EventType.Repaint);
            Assert.That(chooser.Target, Is.SameAs(first));
            Assert.That(reportControls, Is.EqualTo(1));

            chooser.ApplyPick(EventType.Layout);
            Assert.That(chooser.Target, Is.SameAs(second));
            Assert.That(reportControls, Is.EqualTo(3), "The target-change callback must finish before controls are reserved.");
            int reservedControls = reportControls;

            // A menu callback can arrive after Layout has reserved the second character's report.
            chooser.QueuePick(first);
            chooser.ApplyPick(EventType.Repaint);
            Assert.That(chooser.Target, Is.SameAs(second));
            Assert.That(reportControls, Is.EqualTo(reservedControls));
            Assert.That(changes, Is.EqualTo(2));

            chooser.ApplyPick(EventType.Layout);
            Assert.That(chooser.Target, Is.SameAs(first));
            Assert.That(reportControls, Is.EqualTo(1));
            chooser.ApplyPick(EventType.Layout);
            Assert.That(changes, Is.EqualTo(3), "A queued pick is consumed once.");
        }

        [Test]
        public void QueuedPick_DestroyedTarget_DoesNotReplaceTheCurrentTarget()
        {
            SelectionTarget current = CreateTarget("Current");
            SelectionTarget destroyed = CreateTarget("Destroyed");
            var chooser = new ConvaiEditorCharacterChooser<SelectionTarget>();
            chooser.SetTarget(current);
            chooser.QueuePick(destroyed);
            Object.DestroyImmediate(destroyed.gameObject);

            chooser.ApplyPick(EventType.Layout);
            Assert.That(chooser.Target, Is.SameAs(current));
        }

        [Test]
        public void QueuedListPick_SelectsItsObjectOnlyWhenLayoutConsumesIt()
        {
            Object previousSelection = Selection.activeObject;
            try
            {
                SelectionTarget current = CreateTarget("Current");
                SelectionTarget picked = CreateTarget("Picked");
                Selection.activeGameObject = current.gameObject;
                var chooser = new ConvaiEditorCharacterChooser<SelectionTarget>();
                chooser.EnableListPane(null, null);
                chooser.SetTarget(current);
                chooser.QueuePick(picked);

                chooser.ApplyPick(EventType.Repaint);
                Assert.That(Selection.activeGameObject, Is.SameAs(current.gameObject));
                chooser.ApplyPick(EventType.Layout);
                Assert.That(chooser.Target, Is.SameAs(picked));
                Assert.That(Selection.activeGameObject, Is.SameAs(picked.gameObject));
            }
            finally
            {
                Selection.activeObject = previousSelection;
            }
        }

        // ------------------------------------------------------------------ Resolve

        [Test]
        public void Resolve_PrefersTheComponentOnTheSelectedObjectOrItsParents_OverOneOnItsChildren()
        {
            SelectionTarget parentTarget = CreateTarget("Character");
            GameObject head = Create("Head", parentTarget.transform);
            SelectionTarget childTarget = CreateTarget("Prop", head.transform);

            Assert.That(ConvaiEditorTargetSelection.Resolve<SelectionTarget>(head), Is.SameAs(parentTarget));
            Assert.That(
                ConvaiEditorTargetSelection.Resolve<SelectionTarget>(childTarget.gameObject),
                Is.SameAs(childTarget));
        }

        [Test]
        public void Resolve_FallsBackToAComponentOnTheSelectedObjectsChildren()
        {
            GameObject root = Create("Rig Root");
            SelectionTarget childTarget = CreateTarget("Character", root.transform);

            Assert.That(ConvaiEditorTargetSelection.Resolve<SelectionTarget>(root), Is.SameAs(childTarget));
        }

        [Test]
        public void Resolve_ReturnsNull_ForNothingSelectedOrAnUnrelatedObject()
        {
            CreateTarget("Character");
            GameObject light = Create("Light");

            Assert.That(ConvaiEditorTargetSelection.Resolve<SelectionTarget>(null), Is.Null);
            Assert.That(ConvaiEditorTargetSelection.Resolve<SelectionTarget>(light), Is.Null);
        }

        // ------------------------------------------------------------------ InitialPick

        [Test]
        public void InitialPick_PrefersTheSelectionsTarget_OverThePreviousOne()
        {
            SelectionTarget previous = CreateTarget("Previous");
            SelectionTarget selected = CreateTarget("Selected");

            SelectionTarget pick = ConvaiEditorTargetSelection.InitialPick(
                selected.gameObject, previous, new[] { previous, selected });

            Assert.That(pick, Is.SameAs(selected));
        }

        [Test]
        public void InitialPick_KeepsThePreviousTarget_WhenItIsAlive()
        {
            SelectionTarget previous = CreateTarget("Previous");
            SelectionTarget other = CreateTarget("Other");

            SelectionTarget pick = ConvaiEditorTargetSelection.InitialPick(
                Create("Light"), previous, new[] { previous, other });

            Assert.That(pick, Is.SameAs(previous));
        }

        [Test]
        public void InitialPick_SkipsADestroyedPreviousTarget_AndTakesTheOnlyTarget()
        {
            SelectionTarget previous = CreateTarget("Previous");
            SelectionTarget only = CreateTarget("Only");
            Object.DestroyImmediate(previous.gameObject);

            SelectionTarget pick = ConvaiEditorTargetSelection.InitialPick(null, previous, new[] { only });

            Assert.That(pick, Is.SameAs(only));
        }

        [Test]
        public void InitialPick_PicksNothing_WhenTheSceneHasSeveralTargetsAndNoHint()
        {
            SelectionTarget first = CreateTarget("First");
            SelectionTarget second = CreateTarget("Second");

            Assert.That(ConvaiEditorTargetSelection.InitialPick(null, null, new[] { first, second }), Is.Null);
            Assert.That(
                ConvaiEditorTargetSelection.InitialPick(null, null, new SelectionTarget[0]), Is.Null);
        }

        [Test]
        public void InitialPick_IgnoresASelectedTarget_ThatIsNotInTheScannedList()
        {
            SelectionTarget previous = CreateTarget("Previous");
            SelectionTarget unlisted = CreateTarget("Unlisted");

            SelectionTarget pick = ConvaiEditorTargetSelection.InitialPick(
                unlisted.gameObject, previous, new[] { previous });

            Assert.That(pick, Is.SameAs(previous));
        }

        // ------------------------------------------------------------------ FollowSelection

        [Test]
        public void FollowSelection_SwitchesToTheSelectionsTarget()
        {
            SelectionTarget current = CreateTarget("Current");
            SelectionTarget other = CreateTarget("Other");
            GameObject otherHead = Create("Head", other.transform);

            Assert.That(
                ConvaiEditorTargetSelection.FollowSelection(otherHead, current, new[] { current, other }),
                Is.SameAs(other));
        }

        [Test]
        public void FollowSelection_KeepsTheCurrentTarget_WhenTheSelectionHasNone()
        {
            SelectionTarget current = CreateTarget("Current");
            SelectionTarget[] targets = { current };

            Assert.That(
                ConvaiEditorTargetSelection.FollowSelection(Create("Light"), current, targets),
                Is.SameAs(current));
            Assert.That(ConvaiEditorTargetSelection.FollowSelection(null, current, targets), Is.SameAs(current));
        }

        [Test]
        public void FollowSelection_KeepsTheCurrentTarget_WhenTheSelectedTargetIsNotInTheScannedList()
        {
            SelectionTarget current = CreateTarget("Current");
            SelectionTarget unlisted = CreateTarget("Unlisted");

            Assert.That(
                ConvaiEditorTargetSelection.FollowSelection(unlisted.gameObject, current, new[] { current }),
                Is.SameAs(current));
        }

        [Test]
        public void PickAndFollow_IgnoreAPrefabAssetSelectedInTheProjectWindow()
        {
            // The scan returns scene objects only. A prefab asset does resolve to its component, so
            // it is the scanned list that keeps a window from retargeting to the asset and editing it.
            const string fixture = nameof(ConvaiEditorTargetSelectionTests);
            Camera current = Create("Scene Character").AddComponent<Camera>();
            GameObject source = Create("Character");
            source.AddComponent<Camera>();
            try
            {
                GameObject asset = PrefabUtility.SaveAsPrefabAsset(
                    source, TestAssetSandbox.Path(fixture, "Character.prefab"));
                Assert.That(EditorUtility.IsPersistent(asset), Is.True);
                Assert.That(ConvaiEditorTargetSelection.Resolve<Camera>(asset), Is.Not.Null);

                Camera[] targets = { current };
                Assert.That(ConvaiEditorTargetSelection.FollowSelection(asset, current, targets), Is.SameAs(current));
                Assert.That(ConvaiEditorTargetSelection.InitialPick(asset, current, targets), Is.SameAs(current));
                Assert.That(ConvaiEditorTargetSelection.FollowAnyObject(asset, current.gameObject, targets),
                    Is.SameAs(current.gameObject));
            }
            finally
            {
                TestAssetSandbox.Clear(fixture);
            }
        }

        [Test]
        public void FollowSelection_AfterACardClickSelectsItsObject_KeepsTheClickedTarget()
        {
            // A card click sets the target and then selects its GameObject; the selection change
            // that follows must resolve back to the same card, even when the card is a child of
            // another target.
            SelectionTarget parent = CreateTarget("Group");
            SelectionTarget clicked = CreateTarget("Member", parent.transform);

            Assert.That(
                ConvaiEditorTargetSelection.FollowSelection(clicked.gameObject, clicked, new[] { parent, clicked }),
                Is.SameAs(clicked));
        }
    }
}
