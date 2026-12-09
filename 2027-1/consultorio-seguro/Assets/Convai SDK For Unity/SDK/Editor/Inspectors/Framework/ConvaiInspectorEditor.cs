using System;
using System.Collections.Generic;
using System.Reflection;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.Ownership;
using Convai.Runtime.Components;
using Convai.Editor.UI;
using Convai.Editor.Utilities;
using Convai.Runtime.Actions;
using UnityEditor;
using UnityEngine;

namespace Convai.Editor.Inspectors.Framework
{
    /// <summary>
    ///     The single base class for every Convai component and asset inspector. It owns the
    ///     Convai editor frame — icon, accent title, muted subtitle, status pill, purpose strip, section
    ///     cards and the Play-mode Live section — so a concrete editor only declares what is specific
    ///     to it.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <b>Template Method.</b> <see cref="OnInspectorGUI" /> is sealed and owns the
    ///         <c>EnsureStyles → Update → header → body → live → footer → ApplyModifiedProperties</c> sequence.
    ///         This is deliberate: the two bases this class replaced had that sequence copy-pasted
    ///         into their subclasses, which is how a header ended up drawn twice on one editor and
    ///         omitted on another. Subclasses fill hooks; they never re-run the orchestration.
    ///     </para>
    ///     <para>
    ///         <b>Two body strategies.</b> <see cref="DrawBody" /> defaults to an attribute-driven
    ///         renderer that groups the target's serialized fields by
    ///         <see cref="ConvaiInspectorSectionAttribute" /> — the right choice for components whose
    ///         fields speak for themselves. An editor that needs bespoke copy per field, or draws
    ///         purely computed content, overrides <see cref="DrawBody" /> and takes the body over
    ///         completely while keeping the frame.
    ///     </para>
    ///     <para>
    ///         <b>No per-repaint model rebuilding.</b> The section model,
    ///         <see cref="SerializedProperty" /> handles, labels and state keys are built once per
    ///         enable in <see cref="RebuildInspectorModel" /> and never per repaint — an inspector
    ///         repaints continuously in Play mode. Expansion is cached in memory by
    ///         <see cref="ConvaiEditorSections" />, so a repaint never reads <see cref="EditorPrefs" />
    ///         (a registry hit on Windows).
    ///     </para>
    ///     <para>
    ///         What this does <em>not</em> claim is a zero-allocation repaint. Two things allocate by
    ///         necessity: the <see cref="Action" /> body closures the section idiom takes, and the
    ///         formatting of live telemetry text in derived inspectors, because
    ///         producing a string for IMGUI to draw allocates one. Both are confined to editor drawing
    ///         and neither grows with time; the runtime per-frame budget this package holds itself to is
    ///         a separate, stricter rule that applies to <c>SDK/Runtime</c> and <c>SDK/Modules</c>.
    ///     </para>
    ///     <para>
    ///         <b>Serialized pipeline preserved.</b> Every field still routes through
    ///         <see cref="SerializedObject" />, so Undo, prefab overrides and revert behave exactly as
    ///         they do in the default inspector.
    ///     </para>
    /// </remarks>
    internal abstract class ConvaiInspectorEditor : UnityEditor.Editor
    {
        #region Cached model

        private sealed class FieldRow
        {
            internal SerializedProperty Property;
            internal GUIContent Label;
        }

        private sealed class SectionRow
        {
            internal string Title;
            internal bool Advanced;
            internal string SectionId;
            internal readonly List<FieldRow> Fields = new();

            /// <summary>Draws <see cref="Fields" />. Bound once per build, so a repaint allocates no closure.</summary>
            internal Action DrawFields;
        }

        private const string SectionGlyph = ConvaiEditorGlyphs.Section;

        private const string LiveSectionId = "Live";
        private const string LiveSectionTitle = "Live";

        private List<SectionRow> _sections;
        private GUIContent _titleContent;
        private GUIContent _subtitleContent;
        private GUIContent _purposeContent;

        /// <summary><see cref="EditorStateHostId" />, read once rather than per section per repaint.</summary>
        private string _hostId;

        /// <summary><see cref="DrawLiveRows" />, bound once per enable for the same reason as <see cref="_chipAction" />.</summary>
        private Action _drawLiveRows;

        private ConvaiEditorRefreshTimer _refreshTimer;
        private bool _refreshedSinceEnable;

        /// <summary>A drag changed something; refresh once when it is released.</summary>
        private bool _dragEditPending;

        private string HostId => _hostId ??= EditorStateHostId;

        #endregion

        #region Declarative surface

        /// <summary>Header title. Defaults to the nicified component type name.</summary>
        protected virtual string Title =>
            target != null ? ObjectNames.NicifyVariableName(target.GetType().Name) : string.Empty;

        /// <summary>Muted line under the title (for example "Action Behavior"). Null hides it.</summary>
        protected virtual string Subtitle => null;

        /// <summary>One-line purpose under the header. Each concrete inspector supplies one.</summary>
        protected virtual string Purpose => null;

        /// <summary>The setup tone declared by the feature.</summary>
        protected virtual ConvaiSetupTone Tone => ConvaiSetupTone.Required;

        /// <summary>The cached verdict and current runtime state that decide this header's chip.</summary>
        protected virtual ConvaiChipFacts? ChipFacts => null;

        protected ConvaiChipFacts SetupFacts(bool configured, ConvaiModuleFindingSeverity worst, bool busy = true,
            bool switchedOff = false, bool? started = null, bool reportsRuntime = true) =>
            ConvaiChipFacts.For(target, reportsRuntime && _isSceneBehaviour, configured, worst, Tone, busy, switchedOff, started);

        private ConvaiOwnershipNotice.ReadOnlyAssetNotice _readOnlyNotice;
        internal bool GuardsSdkAsset => _readOnlyNotice != null;
        private bool _isSceneBehaviour;
        private bool _chipOpensTroubleshooter;

        /// <summary>
        ///     The Convai capability this inspector belongs to — <c>convai.actions</c>,
        ///     <c>convai.gaze</c>. Set it and the status chip becomes a way into the Troubleshooter,
        ///     opened on this character and scrolled to this capability.
        /// </summary>
        /// <remarks>
        ///     Null means the chip stays an inert label, which is the right answer for a component
        ///     whose capability has no checks behind it yet: a chip that opens a report with nothing
        ///     to say about it would be a worse lie than the dead pixel it replaced.
        /// </remarks>
        protected virtual string TroubleshooterModuleId => null;

        /// <summary>
        ///     Opens the Troubleshooter on the Convai Character this inspector's target belongs to,
        ///     expanded at <paramref name="moduleId" /> and flashing <paramref name="findingId" />.
        /// </summary>
        protected void OpenTroubleshooter(string moduleId = null, string findingId = null)
        {
            var component = target as Component;
            ConvaiTroubleshooterWindow.ShowFor(
                component != null ? component.gameObject : null, moduleId, findingId);
        }

        /// <summary>
        ///     The chip's click handler, bound once per enable. Built here rather than in the draw
        ///     path because a delegate created per repaint is a per-repaint allocation, and this
        ///     inspector repaints continuously in Play mode.
        /// </summary>
        private Action _chipAction;


        /// <summary>Namespace for this editor's persisted section state.</summary>
        protected virtual string EditorStateHostId => GetType().Name;

        /// <summary>
        ///     The label the generated sections draw for the field at <paramref name="fieldName" />, or
        ///     null to use the field's own name and tooltip. Override for a field whose name runs past
        ///     the label column; the serialized name stays as it is.
        /// </summary>
        protected virtual GUIContent FieldLabel(string fieldName) => null;

        /// <summary>
        ///     Seconds between two <see cref="OnRefresh" /> calls. Raise it for an inspector whose
        ///     refresh is heavy, such as a scene validation.
        /// </summary>
        protected virtual double RefreshIntervalSeconds => 0.25d;

        #endregion

        #region Lifecycle hooks

        /// <summary>Builds the cached inspector model. Overrides must call the base implementation.</summary>
        protected virtual void OnEnable()
        {
            _chipAction = () => EditorApplication.delayCall += OpenChipTarget;
            _drawLiveRows = DrawLiveRows;
            _refreshAfterPress = () => { if (this) { InvalidateRefresh(); Repaint(); } };
            UnityEngine.Object findingTarget = target;
            _canRunFinding = () => this && findingTarget && target == findingTarget;
            _refreshedSinceEnable = false;
            Undo.undoRedoPerformed += InvalidateRefresh;
            RebuildInspectorModel();
        }

        /// <summary>Releases the template's subscriptions. Overrides must call the base implementation.</summary>
        protected virtual void OnDisable() => Undo.undoRedoPerformed -= InvalidateRefresh;

        /// <summary>
        ///     Called once per pass after <see cref="SerializedObject.Update" /> and before any
        ///     drawing — the place to refresh dirty cached state. Never scan scenes per repaint;
        ///     flag-and-refresh instead.
        /// </summary>
        protected virtual void OnBeforeInspectorGUI()
        {
        }

        /// <summary>
        ///     Throttled refresh of expensive cached state — setup inspection, a scene report, a rig
        ///     walk. Called on the first pass after enable, then at most once every
        ///     <see cref="RefreshIntervalSeconds" /> and only on <see cref="EventType.Layout" />, through
        ///     <see cref="ConvaiEditorRefreshTimer" />. Runs before <see cref="OnBeforeInspectorGUI" />.
        ///     A pass that edits a serialized property or changes a control invalidates it, and so does
        ///     an Undo or Redo; call <see cref="InvalidateRefresh" /> after any other change that should
        ///     show at once. While a slider, a field or the colour picker is dragged the interval
        ///     applies, and releasing the drag refreshes once.
        /// </summary>
        protected virtual void OnRefresh()
        {
        }

        /// <summary>
        ///     Asks for <see cref="OnRefresh" /> on the next Layout pass, without waiting out the
        ///     interval — after a fix button, for instance, so the user sees the result of their click.
        /// </summary>
        protected void InvalidateRefresh() => _refreshTimer.Invalidate(immediately: true);

        /// <summary>Extra Convai-styled blocks drawn between the header/purpose strip and the body.</summary>
        protected virtual void DrawHeaderExtras()
        {
        }

        /// <summary>
        ///     The inspector body. Defaults to the attribute-driven section renderer; override to
        ///     draw a bespoke body while keeping the Convai editor frame.
        /// </summary>
        protected virtual void DrawBody() => DrawGeneratedSections();

        /// <summary>
        ///     Drawn at the end of a generated section's body, under its fields, with the section's
        ///     name: the place for a message about those fields (a missing reference, say) in an
        ///     inspector that keeps the generated body.
        /// </summary>
        protected virtual void DrawGeneratedSectionEnd(string sectionId)
        {
        }

        /// <summary>
        ///     Whether this inspector has a Play-mode readout. When true, the template draws the Live
        ///     section around <see cref="DrawLiveRows" /> and keeps the inspector repainting while
        ///     the editor plays.
        /// </summary>
        protected virtual bool HasLiveRows => false;

        /// <summary>
        ///     The rows of the Live section, drawn inside its body panel. Only called in Play mode, and
        ///     only when <see cref="HasLiveRows" /> is true; the template owns the section's id, title,
        ///     glyph, accent and fold, and <see cref="LiveBackground" /> sets its body fill. Draw a label
        ///     and a fact with <see cref="ConvaiEditorTheme.KeyValueRow" />, and telemetry numbers in a
        ///     grid with <see cref="LiveCell" />.
        /// </summary>
        protected virtual void DrawLiveRows()
        {
        }

        /// <summary>
        ///     Fill of the Live section's body panel, read each pass, so an inspector can tint it by
        ///     runtime state. Null keeps the card surface.
        /// </summary>
        protected virtual Color? LiveBackground => null;

        /// <summary>
        ///     The last rows of the inspector, drawn after the Live section so they stay last in Play
        ///     mode too: the "Open &lt;Window Name&gt;" link to a feature window goes here.
        /// </summary>
        protected virtual void DrawFooter()
        {
        }

        #endregion

        private Action _repaint;

        /// <summary>
        ///     Orchestrates one inspector pass. Sealed by design — see the Template Method note in the
        ///     class remarks. An editor that genuinely needs full control should derive from
        ///     <see cref="UnityEditor.Editor" /> instead of taking this frame and then discarding it.
        /// </summary>
        public sealed override void OnInspectorGUI()
        {
            using var pass = ConvaiEditorDrawPass.Begin(_repaint ??= Repaint);
            if (_sections == null)
                RebuildInspectorModel();
            if (_sections == null)
                return;

            // Cleared so this pass can tell whether one of its own controls changed something, and
            // restored after it so an enclosing scope still sees a change made before or during it.
            bool changedBefore = GUI.changed;
            GUI.changed = false;
            try
            {
                serializedObject.Update();
                if (_refreshTimer.ShouldRefresh(_refreshedSinceEnable, RefreshIntervalSeconds))
                {
                    _refreshedSinceEnable = true;
                    RefreshChipTarget();
                    OnRefresh();
                }

                OnBeforeInspectorGUI();

                ConvaiChipFacts? facts = ChipFacts;
                ConvaiEditorTheme.InspectorHeader(
                    _titleContent, _subtitleContent, facts?.Chip.Content, facts?.Chip.Tint ?? ConvaiEditorTheme.StatusReady,
                    ConvaiEditorLinks.DocsUnitySdkUrl, facts.HasValue && facts.Value.ReportsSetupWork && _chipOpensTroubleshooter ? _chipAction : null);
                if (_purposeContent != null)
                {
                    ConvaiEditorTheme.WrappedLabel(_purposeContent, ConvaiEditorTheme.MutedWrapped);
                    GUILayout.Space(ConvaiEditorTheme.SpaceS);
                }

                DrawHeaderExtras();
                using (_readOnlyNotice?.BeginAssetEdit() ?? default)
                    DrawBody();

                // Through the template's own closure form, so a section DrawLiveRows opens inside
                // the body is closed before the body ends, as in any other section.
                if (ShowsLiveSection)
                    DrawSection(
                        LiveSectionId, LiveSectionTitle, ConvaiEditorGlyphs.Live, _drawLiveRows,
                        accent: ConvaiEditorTheme.StatusInfo, bodyBackground: LiveBackground);

                CloseSectionCard();
                DrawFooter();
                CloseSectionCard();

                // An edit shows in the cached state at once rather than a refresh interval later. A
                // drag changes the value every frame, so it is left to the interval and refreshes once
                // when it is released.
                bool edited = serializedObject.ApplyModifiedProperties() || GUI.changed;
                bool dragging = GUIUtility.hotControl != 0;
                if (edited && (dragging || IsColorPickerDrag(Event.current)))
                {
                    _dragEditPending |= dragging;
                }
                else if (edited || (_dragEditPending && !dragging))
                {
                    _dragEditPending = false;
                    InvalidateRefresh();
                }

            }
            finally
            {
                GUI.changed |= changedBefore;
            }
        }

        private void OpenChipTarget()
        {
            if (!this || !target) return;
            RefreshChipTarget();
            if (_chipOpensTroubleshooter) OpenTroubleshooter(TroubleshooterModuleId);
        }

        private void RefreshChipTarget() =>
            _chipOpensTroubleshooter = _isSceneBehaviour && !string.IsNullOrEmpty(TroubleshooterModuleId)
                && ConvaiEditorTargetSelection.Resolve<ConvaiCharacter>(((Component)target).gameObject) != null;

        /// <summary>
        ///     The colour picker window sends one change per frame while the user drags in it, with no
        ///     hot control in this inspector.
        /// </summary>
        private static bool IsColorPickerDrag(Event current) =>
            current is { type: EventType.ExecuteCommand, commandName: "ColorPickerChanged" };

        /// <summary>
        ///     When the template draws the Live section: in Play mode, for an inspector that has live
        ///     rows. Edit Mode draws nothing. The one place this policy lives.
        /// </summary>
        private bool ShowsLiveSection => HasLiveRows && EditorApplication.isPlaying;

        /// <summary>Keeps the Live section current: repaints continuously while it is shown.</summary>
        public sealed override bool RequiresConstantRepaint() => ShowsLiveSection;

        private Action _refreshAfterPress;
        private Func<bool> _canRunFinding;

        /// <summary>Draws this inspector's setup rows and refreshes after a row action completes.</summary>
        protected void DrawSetupCheck(IReadOnlyList<ConvaiSetupFinding> checks, Action drawAfterRows = null,
            string blockerConsequence = null, bool setUpResolvesWarnings = false)
        {
            CloseSectionCard();
            if (!ConvaiEditorSections.Begin(HostId, ConvaiSetupChecklist.SectionId, ConvaiSetupChecklist.Title,
                    ConvaiEditorGlyphs.Validation, accent: ConvaiSetupChecklist.Accent(checks, Tone),
                    summary: ConvaiSetupChecklist.Summary(checks, Tone))) return;
            try
            {
                using var body = ConvaiEditorSections.Body();
                RunAfterPass(ConvaiSetupChecklist.DrawRows(checks, Tone, setUpResolvesWarnings: setUpResolvesWarnings));
                ConvaiSetupChecklist.DrawVerdict(checks, blockerConsequence);
                try { drawAfterRows?.Invoke(); }
                finally { CloseSectionCard(); }
            }
            finally { ConvaiEditorSections.End(); }
        }

        protected void RunAfterPass(ConvaiFindingCommand command)
        {
            if (command.HasCommand) ConvaiSetupChecklist.RunLater(command, _refreshAfterPress, _canRunFinding);
        }

        #region Model

        /// <summary>
        ///     Rebuilds the cached header content, section model and property handles from the current
        ///     target. Call after changing what <see cref="Title" /> or <see cref="Purpose" /> return.
        /// </summary>
        protected void RebuildInspectorModel()
        {
            _sections = null;
            if (target == null)
                return;

            _isSceneBehaviour = target is Behaviour && !EditorUtility.IsPersistent(target);
            _readOnlyNotice = target is ScriptableObject && ConvaiAssetOwnership.IsSdkAsset(target)
                ? new ConvaiOwnershipNotice.ReadOnlyAssetNotice(target) : null;
            _titleContent = new GUIContent(Title);
            _subtitleContent = string.IsNullOrEmpty(Subtitle) ? null : new GUIContent(Subtitle);
            _purposeContent = string.IsNullOrEmpty(Purpose) ? null : new GUIContent(Purpose);

            Type targetType = target.GetType();
            var metadata = new List<ConvaiInspectorFieldMetadata>();
            var labels = new Dictionary<string, GUIContent>(StringComparer.Ordinal);

            SerializedProperty iterator = serializedObject.GetIterator();
            bool enterChildren = true;
            while (iterator.NextVisible(enterChildren))
            {
                enterChildren = false;
                string fieldName = iterator.propertyPath;
                if (fieldName == "m_Script")
                    continue;

                FieldAttributes attributes = GetFieldAttributes(targetType, fieldName);

                string label = ConvaiEditorUnits.WithUnitSuffix(iterator.displayName);
                labels[fieldName] = FieldLabel(fieldName) ?? new GUIContent(
                    label, string.IsNullOrEmpty(attributes.Tooltip) ? label : attributes.Tooltip);
                metadata.Add(new ConvaiInspectorFieldMetadata(
                    fieldName, attributes.Section, attributes.Order, attributes.Advanced));
            }

            List<ConvaiInspectorSectionModel> models = ConvaiInspectorSectionLayout.Build(metadata);
            var sections = new List<SectionRow>(models.Count);
            for (int s = 0; s < models.Count; s++)
            {
                ConvaiInspectorSectionModel model = models[s];
                var row = new SectionRow
                {
                    Title = model.Name,
                    Advanced = model.Advanced,
                    SectionId = model.Name
                };
                row.DrawFields = () =>
                {
                    DrawFields(row);
                    DrawGeneratedSectionEnd(row.SectionId);
                };

                for (int f = 0; f < model.FieldNames.Count; f++)
                {
                    string fieldName = model.FieldNames[f];
                    SerializedProperty property = serializedObject.FindProperty(fieldName);
                    if (property == null)
                        continue;

                    row.Fields.Add(new FieldRow { Property = property, Label = labels[fieldName] });
                }

                if (row.Fields.Count > 0)
                    sections.Add(row);
            }

            _sections = sections;
        }

        /// <summary>
        ///     What the section renderer needs to know about one serialized field, after the
        ///     reflection that answers it has been paid for once.
        /// </summary>
        private readonly struct FieldAttributes
        {
            internal FieldAttributes(string section, int order, bool advanced, string tooltip)
            {
                Section = section;
                Order = order;
                Advanced = advanced;
                Tooltip = tooltip;
            }

            internal string Section { get; }
            internal int Order { get; }
            internal bool Advanced { get; }
            internal string Tooltip { get; }
        }

        /// <summary>
        ///     Field attributes by component type, resolved once per type per domain.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         <b>Why this is cached and the rest of the model is not.</b> The section model,
        ///         property handles and labels are rebuilt per enable because they belong to one
        ///         <see cref="SerializedObject" />. The attributes do not — they are a property of the
        ///         C# type, identical for every instance of it and for the whole life of the loaded
        ///         assembly.
        ///     </para>
        ///     <para>
        ///         <b>Why it matters.</b> Resolving them means a <see cref="FieldInfo" /> lookup up the
        ///         base-type chain plus two <see cref="Attribute" /> materialisations, which .NET does
        ///         not cache, for every visible field. A character carrying eight Convai components at
        ///         thirty to forty fields each paid that fifteen hundred to twenty-five hundred times
        ///         on <em>every</em> selection click — the one cost in this framework that grew with
        ///         the number of Convai components on the object, which is exactly the shape a real
        ///         character has.
        ///     </para>
        ///     <para>
        ///         <b>Why it cannot go stale.</b> Attributes only change when the script changes, and a
        ///         script change reloads the domain, which discards this dictionary with the rest of
        ///         the editor's statics. There is nothing to invalidate by hand.
        ///     </para>
        /// </remarks>
        private static readonly Dictionary<Type, Dictionary<string, FieldAttributes>> AttributesByType = new();

        private static FieldAttributes GetFieldAttributes(Type targetType, string fieldName)
        {
            if (!AttributesByType.TryGetValue(targetType, out Dictionary<string, FieldAttributes> byField))
            {
                byField = new Dictionary<string, FieldAttributes>(StringComparer.Ordinal);
                AttributesByType[targetType] = byField;
            }

            if (byField.TryGetValue(fieldName, out FieldAttributes cached))
                return cached;

            FieldInfo field = FindField(targetType, fieldName);
            var section = field?.GetCustomAttribute<ConvaiInspectorSectionAttribute>();
            var tooltip = field?.GetCustomAttribute<TooltipAttribute>();

            var resolved = new FieldAttributes(
                section?.Section, section?.Order ?? 0, section?.Advanced ?? false, tooltip?.tooltip);
            byField[fieldName] = resolved;
            return resolved;
        }

        private static FieldInfo FindField(Type type, string fieldName)
        {
            for (Type current = type; current != null; current = current.BaseType)
            {
                FieldInfo field = current.GetField(
                    fieldName,
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (field != null)
                    return field;
            }

            return null;
        }

        #endregion

        #region Default body renderer

        /// <summary>Renders the attribute-driven sections built by <see cref="RebuildInspectorModel" />.</summary>
        protected void DrawGeneratedSections()
        {
            for (int s = 0; s < _sections.Count; s++)
                DrawGeneratedSection(_sections[s]);
        }

        private void DrawGeneratedSection(SectionRow section)
        {
            CloseSectionCard();

            // Every generated section collapses. An all-advanced section starts collapsed and is
            // session-scoped, so beginners meet only the essentials and it returns to the safe
            // default next launch; a regular section starts open and its fold persists as a
            // layout preference.
            ConvaiEditorSections.Draw(
                HostId, section.SectionId, section.Title, SectionGlyph, section.DrawFields,
                defaultExpanded: !section.Advanced, sessionScoped: section.Advanced);
        }

        /// <remarks>
        ///     Every field, a list included, is drawn as the Inspector draws it: a list's label lines
        ///     up with the labels around it and its foldout arrow sits in the body's padding to the
        ///     left, as every other foldout's does.
        /// </remarks>
        private static void DrawFields(SectionRow section)
        {
            for (int f = 0; f < section.Fields.Count; f++)
            {
                FieldRow field = section.Fields[f];
                EditorGUILayout.PropertyField(field.Property, field.Label, true);
            }
        }

        #endregion

        #region Section state

        /// <summary>
        ///     Whether <see cref="DrawSection(string,string,string,bool,Color?,string)" /> left a
        ///     section card open for the body that follows. Closed by <see cref="DrawSectionBody" />,
        ///     by the next section, or by the end of the pass — so a caller that draws its body
        ///     directly still balances.
        /// </summary>
        private bool _sectionCardOpen;

        /// <summary>
        ///     <b>The</b> collapsible-section idiom for Convai editors: draws the section card and its
        ///     colour-coded header, and returns whether the body should be drawn. Follow an expanded
        ///     section with <see cref="DrawSectionBody" />, which draws the recessed, indented body
        ///     panel and closes the card.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         Expansion is owned by <see cref="ConvaiEditorSections" /> — persisted per
        ///         <see cref="EditorStateHostId" /> and <paramref name="sectionId" />, cached so a
        ///         repaint never touches <see cref="EditorPrefs" />. An editor holding its own <c>_showX</c> bool per section
        ///         has to re-implement that persistence, or forgets to and its folds reset on every
        ///         selection change; there is nothing left here for a call site to get wrong.
        ///     </para>
        ///     <para>
        ///         This is the only section entry point for an inspector, by design, and it draws
        ///         exactly what <see cref="ConvaiEditorSections.Draw" /> draws for a window. Offer a
        ///         card-less variant, a caller-owned-expansion overload and the raw frame primitive
        ///         alongside it and editors pick different ones, after which their sections stop
        ///         looking alike — exactly the divergence a design system exists to prevent.
        ///     </para>
        /// </remarks>
        /// <param name="sectionId">Stable id for persisted expansion. Never localise it.</param>
        /// <param name="title">Section title, in Title Case.</param>
        /// <param name="glyph">A <see cref="ConvaiEditorGlyphs" /> constant, chosen by meaning.</param>
        /// <param name="defaultExpanded">
        ///     Whether the section starts open the first time a user meets it. Advanced or diagnostic
        ///     sections pass <c>false</c> so beginners meet only the essentials.
        /// </param>
        /// <param name="accent">
        ///     Colours the glyph, title and underline together. Defaults to the brand accent
        ///     (configuration); pass <see cref="ConvaiEditorTheme.StatusInfo" /> for Play-mode
        ///     telemetry and <see cref="ConvaiEditorTheme.StatusWarn" /> for validation.
        /// </param>
        /// <param name="summary">
        ///     Optional right-aligned state summary so a collapsed section still reports what it
        ///     holds.
        /// </param>
        protected bool DrawSection(
            string sectionId, string title, string glyph,
            bool defaultExpanded = true, Color? accent = null, string summary = null)
        {
            CloseSectionCard();
            _sectionCardOpen = ConvaiEditorSections.Begin(
                HostId, sectionId, title, glyph, defaultExpanded, accent, summary);
            return _sectionCardOpen;
        }

        /// <summary>
        ///     <see cref="GUIContent" />-titled form, for editors that already cache their section
        ///     titles as content (which is what keeps a repaint allocation-free).
        /// </summary>
        protected bool DrawSection(
            string sectionId, GUIContent title, string glyph,
            bool defaultExpanded = true, Color? accent = null, string summary = null) =>
            DrawSection(sectionId, title.text, glyph, defaultExpanded, accent, summary);

        /// <summary>
        ///     Draws a whole section — card, header and body — in one call. <b>Prefer this form.</b>
        /// </summary>
        /// <remarks>
        ///     The two-step form asks the caller to remember that an expanded
        ///     <see cref="DrawSection(string,string,string,bool,Color?,string)" /> must be followed by
        ///     <see cref="DrawSectionBody" />, and quietly does something slightly wrong if it is not:
        ///     the body renders without its recessed panel and indent. Passing the body in makes that
        ///     mistake unrepresentable. Reach for the two-step form only when the body genuinely cannot
        ///     be expressed as one closure — for instance when it has to return out of the enclosing
        ///     method partway through.
        /// </remarks>
        protected void DrawSection(
            string sectionId, string title, string glyph, Action body,
            bool defaultExpanded = true, Color? accent = null, string summary = null,
            Color? bodyBackground = null)
        {
            if (DrawSection(sectionId, title, glyph, defaultExpanded, accent, summary))
                DrawSectionBody(body, bodyBackground);
        }

        /// <inheritdoc cref="DrawSection(string,string,string,Action,bool,Color?,string,Color?)" />
        protected void DrawSection(
            string sectionId, GUIContent title, string glyph, Action body,
            bool defaultExpanded = true, Color? accent = null, string summary = null,
            Color? bodyBackground = null) =>
            DrawSection(sectionId, title.text, glyph, body, defaultExpanded, accent, summary, bodyBackground);

        /// <summary>Draws <paramref name="draw" /> inside a section body panel.</summary>
        /// <remarks>
        ///     A section drawn inside the body nests: it opens its own card, which is closed before the
        ///     body ends, and the outer card is closed after.
        /// </remarks>
        protected void DrawSectionBody(Action draw, Color? background = null)
        {
            bool cardOpen = _sectionCardOpen;
            _sectionCardOpen = false;

            using (ConvaiEditorSections.Body(background))
            {
                draw?.Invoke();
                CloseSectionCard();
            }

            if (cardOpen)
                ConvaiEditorSections.End();
        }

        /// <summary>
        ///     Ends the section card left open by an expanded <see cref="DrawSection" />. Called
        ///     automatically by <see cref="DrawSectionBody" />, the next <see cref="DrawSection" />
        ///     and the end of the pass; call it directly after drawing a section's content by hand
        ///     (without <see cref="DrawSectionBody" />) when unrelated content follows.
        /// </summary>
        protected void CloseSectionCard()
        {
            if (!_sectionCardOpen)
                return;

            _sectionCardOpen = false;
            ConvaiEditorSections.End();
        }

        #endregion

    }
}
