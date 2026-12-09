using System;
using Convai.Editor.UI;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Editor.Ownership
{
    /// <summary>The words shared by every personality block.</summary>
    internal static class ConvaiPersonalityText
    {
        internal static readonly GUIContent CharacterType = new("Character Type");
        internal const string NoAssetTitle = "Using SDK Defaults";
        internal const string UndoHint = "You can undo it (Ctrl+Z).";
        internal static string ConfirmTitle(string typeName) => $"Apply The {typeName} Character Type?";
        internal static string ConfirmMessage(string description, string overwrites) =>
            $"{description}\n\n{overwrites} {UndoHint}";
    }

    /// <summary>One feature's character types and their application to an editable asset.</summary>
    internal sealed class ConvaiCharacterTypes<TAsset> where TAsset : Object
    {
        private readonly Func<TAsset, int> _indexOf;
        private readonly Action<TAsset, int> _apply;

        internal ConvaiCharacterTypes(GUIContent[] labels, Func<TAsset, int> indexOf,
            string overwrites, Action<TAsset, int> apply)
        {
            Labels = labels;
            _indexOf = indexOf;
            Overwrites = overwrites;
            _apply = apply;
        }

        internal GUIContent[] Labels { get; }
        internal string Overwrites { get; }
        internal int IndexOf(TAsset asset) => _indexOf(asset);
        internal void Apply(TAsset target, int index) => _apply(target, index);
    }

    /// <summary>Draw controls only with an asset; finish with this character's copy receipt.</summary>
    internal readonly struct ConvaiPersonalityBlockScope : IDisposable
    {
        private readonly Component _owner;
        internal ConvaiPersonalityBlockScope(bool hasAsset, Component owner)
        {
            HasAsset = hasAsset;
            _owner = owner;
        }
        internal bool HasAsset { get; }
        public void Dispose()
        {
            if (HasAsset && _owner != null) ConvaiCopyReceipts.Draw(_owner);
        }
    }

    /// <summary>
    ///     The personality block: ownership notice, Character Type, controls and copy receipt,
    ///     over the shared copy-on-write seam.
    /// </summary>
    /// <remarks>
    ///     Gaze, Emotion and Body Animation each keep their own preset table, copier and controls.
    ///     Everything around those is the same for all three, so it lives here once and a copy made
    ///     from one module's button, dial or MCP tool lands, records and reports the same way as in
    ///     the others.
    /// </remarks>
    internal sealed class ConvaiPersonalityHelper<TAsset, TOwner>
        where TAsset : Object
        where TOwner : Component
    {
        private readonly IConvaiSettingsCopier _copier;
        private readonly Func<TOwner, Object> _resolveAssignedAsset;

        private readonly ConvaiCharacterTypes<TAsset> _characterTypes;
        private readonly Action<TAsset, TOwner> _drawCharacterTypeRow;
        private readonly string _noAssetMessage;
        private readonly GUIContent _noAssetOffer;
        private readonly Action<TOwner> _noAssetAction;

        /// <summary>Builds a block with the shared Character Type picker.</summary>
        internal ConvaiPersonalityHelper(IConvaiSettingsCopier copier, Func<TOwner, Object> resolveAssignedAsset,
            ConvaiCharacterTypes<TAsset> characterTypes, string noAssetMessage,
            GUIContent noAssetOffer, Action<TOwner> noAssetAction)
            : this(copier, resolveAssignedAsset, (Action<TAsset, TOwner>)null,
                noAssetMessage, noAssetOffer, noAssetAction)
        {
            _characterTypes = characterTypes;
            _drawCharacterTypeRow = DrawSharedRow;
        }

        /// <summary>Builds a block with a feature's own Character Type row.</summary>
        internal ConvaiPersonalityHelper(IConvaiSettingsCopier copier, Func<TOwner, Object> resolveAssignedAsset,
            Action<TAsset, TOwner> drawCharacterTypeRow, string noAssetMessage,
            GUIContent noAssetOffer, Action<TOwner> noAssetAction)
        {
            _copier = copier;
            _resolveAssignedAsset = resolveAssignedAsset;
            _drawCharacterTypeRow = drawCharacterTypeRow;
            _noAssetMessage = noAssetMessage;
            _noAssetOffer = noAssetOffer;
            _noAssetAction = noAssetAction;
        }

        /// <summary>Draws the notice and type row before the caller's controls.</summary>
        internal ConvaiPersonalityBlockScope Begin(TAsset asset, TOwner owner, bool drawNotice = true)
        {
            if (asset == null)
            {
                DrawNoAsset(owner);
                return default;
            }

            if (drawNotice) DrawSharingNotice(asset, owner);
            _drawCharacterTypeRow(asset, owner);
            EditorGUILayout.Space(ConvaiEditorTheme.SpaceXS);
            return new ConvaiPersonalityBlockScope(true, owner);
        }

        /// <summary>Draws the cached shared-asset notice independently of a folding section.</summary>
        internal void DrawSharingNotice(TAsset asset, TOwner owner)
        {
            ConvaiAssetOwnership ownership = OfCachedFor(asset);
            if (ownership.Kind == ConvaiAssetOwnershipKind.ProjectShared)
                DrawNotice(ownership, asset, owner);
        }

        /// <summary>The no-asset state and its one offer, applied after the draw pass.</summary>
        internal void DrawNoAsset(TOwner owner)
        {
            ConvaiEditorTheme.InfoBox(ConvaiPersonalityText.NoAssetTitle, _noAssetMessage);
            if (owner != null && ConvaiEditorTheme.GhostButtonLayout(_noAssetOffer))
                RequestNoAsset(owner);
        }

        // Keep closure construction out of the ordinary unshared/no-click draw paths.
        private void DrawNotice(ConvaiAssetOwnership ownership, TAsset asset, TOwner owner) =>
            ConvaiOwnershipNotice.Draw(ownership, owner != null ? () =>
                EditorApplication.delayCall += () =>
                {
                    if (asset != null && owner != null && _resolveAssignedAsset(owner) == asset)
                        MakeUnique(asset, owner);
                } : null);

        private void RequestNoAsset(TOwner owner) => EditorApplication.delayCall += () =>
        {
            if (owner != null && _resolveAssignedAsset(owner) == null) _noAssetAction(owner);
        };

        private void DrawSharedRow(TAsset asset, TOwner owner)
        {
            int selected = _characterTypes.IndexOf(asset);
            string explanation = selected >= 0 ? _characterTypes.Labels[selected].tooltip
                : ConvaiEditorProfileField.CustomCaption;
            int clicked;
            using (new EditorGUI.DisabledScope(!CanEdit(asset, owner)))
                clicked = ConvaiEditorTheme.PresetPicker(ConvaiPersonalityText.CharacterType,
                    _characterTypes.Labels, selected, explanation);
            if (clicked < 0 || clicked == selected) return;
            RequestCharacterType(asset, owner, clicked);
        }

        private void RequestCharacterType(TAsset asset, TOwner owner, int clicked)
        {
            GUIContent label = _characterTypes.Labels[clicked];
            ConfirmAndApply(asset, owner,
                () => ConvaiEditorFeedback.Confirm(ConvaiPersonalityText.ConfirmTitle(label.text),
                    ConvaiPersonalityText.ConfirmMessage(label.tooltip, _characterTypes.Overwrites), "Apply"),
                target => _characterTypes.Apply(target, clicked));
        }

        /// <summary>
        ///     Whether the user may drive the controls. False only when the SDK owns the asset and
        ///     there is no character to make a copy for.
        /// </summary>
        internal bool CanEdit(TAsset asset, TOwner owner) =>
            owner != null || ConvaiAssetOwnership.IsProjectAsset(asset);

        /// <summary>Who owns an asset, for draw paths, reusing the shared throttled scan.</summary>
        internal ConvaiAssetOwnership OfCachedFor(TAsset asset) =>
            ConvaiAssetOwnership.OfCached(asset, _resolveAssignedAsset);

        /// <summary>
        ///     The asset a write must go to, giving this character its own copy of the SDK's shipped
        ///     settings first when that is what it is looking at.
        /// </summary>
        /// <remarks>
        ///     The imperative counterpart of <see cref="ConvaiOwnedEdit" />, for writes that do not go
        ///     through a draw-pass scope. Same copier, so both routes produce the same copy.
        /// </remarks>
        internal TAsset EnsureWritable(TAsset asset, TOwner owner)
        {
            ConvaiCopyOnWriteResult result = ConvaiCopyOnWrite.EnsureWritable(
                asset, owner, () => _copier.CopyForOwner(asset, owner));

            if (!result.Succeeded)
            {
                if (!string.IsNullOrEmpty(result.FailureReason))
                    ConvaiEditorFeedback.ReportLater("Settings Copy Failed", result.FailureReason);
                return null;
            }

            if (result.Copied) ConvaiCopyReceipts.Record(owner, result.AssetPath, result.Target);
            return result.Target as TAsset;
        }

        /// <summary>
        ///     Duplicates an asset for one character alone and assigns the copy. Headless: no dialogs,
        ///     no selection changes, so the inspector button and the MCP tools share it.
        /// </summary>
        internal bool TryMakeUnique(TAsset asset, TOwner owner, out ConvaiCopyOnWriteResult result)
        {
            result = _copier.CopyForOwner(asset, owner);
            if (!result.Succeeded) return false;

            ConvaiCopyReceipts.Record(owner, result.AssetPath, result.Target);

            // This character no longer reads the old asset, so every ownership notice on screen
            // must stop describing an arrangement that ended the moment the copy landed.
            ConvaiAssetOwnership.Invalidate();
            return true;
        }

        /// <summary>
        ///     <see cref="TryMakeUnique" /> for a button: reports a failure in a dialog and pings the
        ///     new asset so the user can see where it landed.
        /// </summary>
        internal void MakeUnique(TAsset asset, TOwner owner)
        {
            if (asset == null || owner == null) return;

            if (TryMakeUnique(asset, owner, out ConvaiCopyOnWriteResult result))
            {
                EditorGUIUtility.PingObject(result.Target);
                return;
            }

            ConvaiEditorFeedback.ReportLater(
                "Settings Copy Failed",
                string.IsNullOrEmpty(result.FailureReason)
                    ? "These settings could not be copied for this character."
                    : result.FailureReason);
        }

        /// <summary>
        ///     Confirms and applies after the current IMGUI pass. A modal raised from inside a layout
        ///     scope discards the layout state the enclosing scope is about to close.
        /// </summary>
        internal void ConfirmAndApply(TAsset asset, TOwner owner, Func<bool> confirm, Action<TAsset> apply)
        {
            bool ownerBound = !ReferenceEquals(owner, null);
            EditorApplication.delayCall += () =>
            {
                if (!IsCurrentTarget(asset, owner, ownerBound) || !confirm() ||
                    !IsCurrentTarget(asset, owner, ownerBound)) return;

                TAsset target = EnsureWritable(asset, owner);
                if (target != null) apply(target);
            };
        }

        private bool IsCurrentTarget(TAsset asset, TOwner owner, bool ownerBound) =>
            asset != null && (!ownerBound || owner != null && _resolveAssignedAsset(owner) == asset);
    }
}
