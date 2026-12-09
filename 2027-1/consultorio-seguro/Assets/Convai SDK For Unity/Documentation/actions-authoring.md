# Actions authoring

This page covers authoring actions without code: the Actions Editor, Scene Knowledge, action
targets and the Troubleshooter checks. Read it when you add or rename actions and targets, or when
a check flags a character. Get a first action working with [Quick start](actions.md#quick-start)
in Actions first; to write your own behavior, see [Extending actions](actions-extending.md).

## Convai Actions component

The Convai Actions component (`ConvaiActionConfigSource`) sits on the same GameObject as
`ConvaiCharacter` and holds the character's actions, Known Objects, Known Characters and optional
initial attention object. When the character connects, it sends each action's rendered template
and each target's name and description or bio. Behavior bindings stay in Unity.

- Each action is bound to one behavior component on the character or one of its children. An
  action with no bound behavior never runs and is not sent.
- Duplicate action names are filtered case-insensitively; the first one wins.
- When no action is valid and offered, the character sends no actions at all; see
  [Where actions are configured](actions.md#where-actions-are-configured).

Its Inspector is a summary card: action counts, the worst finding, a read-only list (eight rows,
then it scrolls, grouped by category when there are any) and **Open Troubleshooter**,
**Recheck** and **Open Actions Editor**. It never changes data; author in the Actions Editor.

## Actions Editor

Open **Convai** > **Actions Editor**. The toolbar has a **Character** picker (it selects the
scene's only Convai Character for you) with **Follow Selection**, a search field, a filter
(**All**, **Needs Attention**, **Not Offered**), a **Group** dropdown, the **Add Action** catalog
and a **⋯** menu. The header chip shows **Ready**, **Needs Attention**, **Action Needed** or
**Not Set Up**. The mode switcher picks **Actions**, **Scene Knowledge**, **Character Settings**
or **Live**. Every change can be undone and marks the scene dirty; nothing is saved for you.
Scene Knowledge and Character Settings are read-only in Play Mode.

### Actions mode

The left pane lists one card per action with a status dot (green ready, yellow needs attention,
red action needed); **↑** and **↓** reorder and **✕** removes. Selecting a card shows four boxes:

| Box | What you set there |
| --- | --- |
| **Command** | **Name**, description, **Offer This Action** and **When It Finishes**, with a live preview of the template the character reads |
| **Scene Behavior** | The bound **Action Behavior**: pick from the **▾** list of behaviors on the character, or assign one |
| **Try It** | Test Run in Play Mode, Preview in Edit Mode; see [Test Run and Preview](#test-run-and-preview) |
| **Parameters & Timing** | Parameters, **Target** requirement, **Timeout (s)**, failure policy override and the speech wait |

**Add Action** lists every behavior that carries `[ConvaiActionArchetype]`, built-in or your own,
plus **Custom (Empty)** for an unbound action, with a **Recommended** section first. A character
with no actions shows four starter cards: **Walk To Target**, **Follow The Player**,
**Look At Target** and **Play Gesture**. The bottom strip reads `All actions ready` or
**N to Fix**.

- Right-click a card for **Duplicate**, **Copy**, **Paste** and **Delete**, across characters and
  Editor sessions. Ctrl-click or Cmd-click and Shift-click select several cards for a bulk card
  with **Offer**, **Stop Offering**, **Duplicate**, **Delete** and, in Play Mode, **Run In Order**.
- **⋯** > **Export Actions** writes JSON (**Export Actions + Scene Knowledge…** adds the Known
  lists and initial attention) and **Import Actions** reads it, asking once whether name
  collisions **Keep Both**, **Skip These** or **Overwrite**. Imported scene knowledge never
  replaces an entry of the same name.
- A pasted or imported action binds to a behavior of the same type on the character when one
  exists; otherwise pick one in **Action Behavior**.

### Categories

A category is an optional label you file an action under, such as `Counter` or `Tour`, for
organization only: it is never sent to the Convai service and cannot change which action the
character chooses. It is trimmed, capped at 48 characters and compared ignoring case
(`ConvaiActionDefinition.Category`, `NormalizeCategory`, `IsSameCategory`). Right-click a row and
choose **File Under Category**, or drag a row onto a category header. **Group** arranges the list
by **Source**, **Category**, **Status** or **Behavior**, and a header's **⋯** menu renames or
removes a category without deleting actions. **Suggest Categories** appears once a character has
eight or more actions and none is filed; it writes nothing until you accept.

### Scene Knowledge mode

Scene Knowledge authors the character's Known Objects and Known Characters and its
**Initial Attention** (one of the Known Objects, or **(None)**). Each entry answers three
questions:

| Field | What it is |
| --- | --- |
| **Name** | What the character calls it, and what a player can ask for. |
| **Description** or **Bio** | The sentence the Convai service receives so the character understands what it is. |
| **Scene Object** | The GameObject the entry stands for. Without one the character can talk about the entry but never walk to it, look at it or use it. |

Each entry reports the state of its link:

| State | What it means | What the row offers |
| --- | --- | --- |
| **Linked** | The entry points at a scene object. | **Use Object's Name** appears when the entry's name and its object's name differ. |
| **Answered by a scene target** | A Convai Action Target with this exact name supplies the object at run time. | **Link It** writes the object down, so the link survives a rename. |
| **Text Only** | Deliberately nothing in the scene; the character knows the name and does not act on it. | None |
| **No scene object yet** | The entry claims to be actionable and nothing can act on it. This is an error. | **Find In Scene** links the one object with that name, or offers a menu when several match. |

**Unity-Only Settings (Optional)** holds two fields that are never sent to the service:

- **Aliases**: extra words that match this entry exactly. Use them for wording the looser matching
  steps would miss ("lamp" for a lantern); see [Resolution ladder](#resolution-ladder).
- **Where To Stand**: where the character walks to or aims when it acts on this entry. Empty means
  the object itself. Character entries have it too, so the character stops at talking distance.

Drop GameObjects from the Hierarchy onto the Known Objects or Known Characters card to add linked
entries. Below the lists:

- **Find Targets In Your Scene** lists every Convai Action Target in the open scenes as **Known**
  (matches an entry), **Automatic** (no entry, but it reaches this character on its own) or
  **Not Known** (neither; **Add** creates a linked entry).
- **Add From Your Scene** takes a dropped GameObject and offers **Add Target Component**
  (recommended) or **Add Described Entry Only**. A dropped prefab asset becomes a **Text Only**
  entry.
- **Sent To Convai** previews exactly what the character sends at connect.

### Two ways a character learns your scene

| Channel | **Known Objects** and **Known Characters** | Convai Action Target component |
| --- | --- | --- |
| Where you author it | On the character, in Scene Knowledge | On the object itself |
| Scope | That one character | Every character, or the ones you list in **Visible To** |
| When the service hears about it | When the character connects | Right after connect, once the conversation starts |
| If the object does not exist at run time | Still known, because it is fixed text | Not known; it exists only while the component is enabled |
| Follows spawns and despawns | No | Yes |

An object with a Convai Action Target needs no Known Objects entry; it introduces itself. When both
name the same thing, the entry wins: the service receives the entry's description, and editing the
component's description appears to do nothing. The Actions Editor marks such an entry
**Overrides Target**. If the entry has no object of its own, the runtime takes the object,
interaction point and aliases from the component and keeps the entry's description.

Use the component for ordinary props and anything spawned at run time. Use an entry to describe
something in your own words, to address several objects as one, or for something that never exists
as a GameObject. Do not copy every target into an entry: that freezes each description and makes
the component stop mattering.

### Character Settings mode

Character Settings edits the character's Action Runner and Action Feedback, the same settings as
their own Inspectors. A missing component shows **Add Action Runner** or **Add Action Feedback**.

| Action Runner setting | What it does |
| --- | --- |
| **While Busy** (default `Queue`) | A new batch while one runs: `Queue` runs it afterward, `ReplaceCurrent` cancels current work and clears the queue, `DropIncoming` ignores it. |
| **If A Step Fails** (default `StopBatch`) | `StopBatch` abandons the rest of a batch after any step that does not succeed; `ContinueBatch` runs the later steps. An action can override it. |
| **Speech Wait Limit (s)** (default 2) | An action set to wait for the character to finish speaking runs anyway after this many seconds. |
| **Action Time Limit (s)** (default 60) | The longest any action may run before it times out. An action's own **Timeout (s)** always wins, and `0` removes the limit. It counts game time, so it pauses with `Time.timeScale`. |
| **Stop When Player Speaks** (default off) | The player starting to speak cancels the running batch and clears the queue. Needs an `EmbodimentContext` on the character, which any embodiment module adds. |
| **Lifelike Reactions** (default on) | Gaze, Body Language and Emotion react to each action; see [Performance reactions](actions-extending.md#performance-reactions). |

Action Feedback sends at most one item per batch: the first failure, cancellation or timeout,
otherwise a summary of the actions that succeeded. Failure and success each take a mode:

| Mode | Effect |
| --- | --- |
| `Off` | Nothing is sent. |
| `SilentContext` | The character learns the outcome without replying. Default for successes. |
| `NarrateInCharacter` | The character says it in its own words and language. Default for failures. |
| `ScriptedSpeech` | An authored line is spoken as written, with `{action}`, `{target}` and `{reason}` replaced. |

A step a behavior declines is never narrated. The spoken-feedback cooldown (`CooldownSeconds`,
default 10 s) and a reply in progress both turn a narration into `SilentContext` instead of dropping
it. `OnFeedbackComposed(string fact, bool narrated)` fires for every outcome it composes.

### Test Run and Preview

The **Try It** box runs the selected action without a conversation:

- **In Play Mode it is a Test Run.** Pick a target from **Target** (it lists everything the
  character knows, including targets that registered at run time), fill in parameters, and click
  **Run Now**. **Run In Order** queues several actions in the **Ordered Run List** for
  **Run All In Order**. A run goes through the same Action Runner path a real command takes, so a
  ✓ means the action works. Each run reports ✓ or ✗, a duration and, on ✗, the reason;
  **Show In Timeline** opens it in Live mode. A test run skips the wait for speech. For an action
  that is not offered, **Run Now** becomes **Run Anyway**, which changes nothing about its
  availability.
- **In Edit Mode it is a Preview.** Type a phrase to see which target it resolves to and at which
  step, or why nothing matches. Nothing runs.

### Live mode

**Live** selects itself when Play Mode starts, if the character has an Action Runner, and shows:

- **Now Performing**: the running batch, one line per step, and how many batches are queued.
- **Timeline**: recent batches and test runs; click a step for its failure reason.
- **Scene Knowledge (live)**: every target the Action Runner resolves against, with availability.
- **Feedback Log**: what Action Feedback composed, newest first.
- **Commands That Never Ran**: every dropped command with its reason.
- **Insights**: per action, run count, completed, failed and declined, average and slowest
  duration and the last failure. **Copy Report** copies it as a Markdown table.

After Play Mode the tab reads **Session Review** and keeps the Timeline and Insights until the next
session; outside Play Mode with nothing recorded it reads **Not Running**. Live mode records only
while the window is open, in the Editor only, and nothing leaves the machine.

Under **Advanced**, **Send A Raw Command** sends an action name with optional target and
parameter text straight to the Action Runner (Editor code can add preset buttons with an
`IConvaiActionDebugPresetProvider` registered through `ConvaiActionDebugPresetRegistry.Register`),
**Test Target Matching** resolves a name against the Action Runner's targets, and
**Runtime Action Updates** shows what the service has confirmed and sends a
`ConvaiActionConfigPatch` while the character is connected.

## Where action behaviors live

Action behaviors sit on the Convai Character by default, which is what the setup flows and samples
produce. A character that uses much of the built-in library can end up with 20 or more and move
them to a child object to keep its Inspector readable. Both layouts run identically, and can mix.

To adopt it, assign the child to **Action Behaviors Object** on the Convai Actions component. Its
Inspector offers **Create The Child Object** once the character has six or more behaviors. From
then on, the Actions Editor, starter sets, the Troubleshooter's fixes and the
`Convai.ConfigureActions` Convai tool add new behaviors there. Keep the child at position 0,
rotation 0, scale 1; the Troubleshooter warns if it is moved, deactivated or not part of the
character.

### Moving the ones you already have

Once a behaviors object is assigned, the Inspector's bottom strip shows **Behaviors On**, the
object's name and a badge such as **2 On Character**; its **…** button holds these commands:

1. Create the child object. **Create The Child Object** creates and assigns it.
2. Choose **Copy The Character's Behaviors Across**. Each behavior is copied with its settings,
   and this character's actions and the copies' references to each other are repointed at the
   copies. Nothing is deleted.
3. Check the action list. Every action should still show a bound behavior.
4. Choose **Remove The Copied Originals**.
5. Run **Convai** > **Troubleshooter**. It should be clean before you play.

Steps 2 and 4 are one undo step each. **Remove The Copied Originals** removes a behavior only when
a copy of its type exists on the behaviors object and nothing in the open scene still points at
the original; anything else stays and is named in the report, such as a **Run In Order** step, a
**Raise Unity Event** target or your own script. For a prefab instance, the report says the scan
saw only the open scene. Do not delete before copying: the actions still run, because a behavior
rebinds by type at run time, but the Actions Editor and the Troubleshooter show them unbound.

## Naming actions

The action name the service returns is matched against your actions in three passes, stopping at
the first that answers:

1. **Exact**, ignoring case.
2. **Prefix**: the returned text begins with an action's name and ends it on a word boundary, so
   `Follow Me(mode='follow')` reaches `Follow Me`. Where several fit, the longest name wins.
3. **Content words**: the same comparison ignoring `a`, `an`, `the` and punctuation, so
   `Light Room` reaches `Light The Room`.

Words must still match in order and in full: `Walk Toward The Bench` does not reach `Walk To`. If
two actions reduce to the same words (`Light Room` and `Light The Room`), neither is chosen and the
command is reported as unknown; give them distinct names. Matching does not fix two actions that
mean the same thing: no two actions should claim the same trigger phrases in their descriptions.

## Dynamic action targets

Objects and characters that spawn or appear after connect can become targets without editing the
Convai Actions component. An authored target always wins a name collision with a runtime one.

### Convai Action Target

**Add Component** > **Convai** > **Actions** > **Convai Action Target** makes a GameObject a target
while the component is enabled; disabling it withdraws it. Enable order never matters. A blank name
logs one warning and the target stays unregistered.

| Field | What it is |
| --- | --- |
| **Name** | What the character calls it (default: the GameObject's name). |
| **Kind** | **Object** or **Character**. |
| **Description** or **Bio** | What the service is told about it. |
| **Aliases** | Extra words that match it exactly. Never sent. |
| **Interaction Point** | Where the character walks to or aims (default: this transform). **Create Point** adds one. |
| **Visible To** | **All Characters**, or **Specific Characters** with a **Characters** list. |

**Check A Phrase** in its Inspector tests a phrase against this target's name and aliases. The
Scene view draws the interaction point with a handle to move it.

### Convai Action Target Group

**Add Component** > **Convai** > **Actions** > **Convai Action Target Group** is a named, ordered
set of Convai Action Targets that a character can address as one, such as "the paintings". Set
**Name**, **Description** (sent to the service), **Members**, and **Order Matters** (a tour, or an
unordered set). While enabled, the group's name resolves like an authored object whose GameObject
is the group's own, so a behavior resolves the name and reads `Members` and `IsOrdered`.
Count Target Group works this way.

### Runtime registration API

`character.Actions` (`ConvaiCharacterActions`) registers targets from spawner or inventory code. A
target that needs aliases or an interaction point is a `ConvaiActionTarget` added from code, with
`ApplyTo` set to `SpecificCharacters` to scope it to one character.

| Member | What it does |
| --- | --- |
| `RegisterObject(name, description, gameObject = null)` | Adds an object target. |
| `RegisterCharacter(name, bio, gameObject = null)` | Adds a character target. |
| `UnregisterTarget(name)` | Removes every target registered through the two calls above with that name, ignoring case. It does not touch authored targets or components; disable those. |
| `SetTargetAvailable(name, available)` | Marks any target available or unavailable, whatever its source, so a despawned object can go unavailable at once. |
| `Targets` | A read-only snapshot of every target this character can see now. |
| `SetActionAvailable(actionName, available)` | Stops or resumes offering an action for this session, over its **Offer This Action** setting. A stale command for an unavailable action is declined. |
| `IsActionAvailable(actionName)` | Whether an action is offered now; `false` for a name that matches no action. |

```csharp
// Puzzle solved: stop offering "unlock the vault" for the rest of the session.
character.Actions.SetActionAvailable("unlock the vault", false);

if (character.Actions.IsActionAvailable("open the door"))
    Debug.Log("The door is still one of this character's offered actions.");
```

An empty name on any of these calls does nothing and logs one warning.
`ConvaiCharacter.DynamicContext.SetCurrentAttentionObject` accepts runtime targets as well as
authored ones.

### Resolution ladder

A target name from the service is matched against everything the character knows in five steps,
with no fuzzy scoring:

| Step | Match | Notes |
| --- | --- | --- |
| 1. Exact | Name, ignoring case | None |
| 2. Alias | **Aliases**, ignoring case | None |
| 3. Normalized | Drops a leading "the", "a" or "an" and extra spaces | `"the red key"` becomes `"red key"` |
| 4. Unique contains | One name contains the other | Only when exactly one candidate matches; more is ambiguous and matches nothing |
| 5. Nearest | Breaks a tie at one step | Uses the acting character's position; without one, the first match wins |

Unavailable targets are skipped at every step. Every match that is not exact, and every ambiguous
one, logs once at Debug verbosity with the step and the candidates; turn the `Actions` category to
Debug while tuning names.

### Interaction points

Movement, pointing and gaze behaviors act on a target's interaction point, or on the target's own
transform when it has none. Walk To Target and Lead Player To Target first use an
**Object Standing Positions** component (`ConvaiObjectMovementPoints`, which the
[Scene Auto Tagger](scene-auto-tagger.md) generates) when the target has one and the character is
on the NavMesh: the character walks onto the nearest reachable point and faces its direction.
Otherwise the walk stops the action's arrive distance short of the interaction point.

### Mid-session sync with the Convai service

Every `character.Actions` change, including `SetActionAvailable`, also reaches the service. A
burst of changes goes out as one update, and the update never makes the character reply. It
carries the full current list of offered actions, objects and characters (names with descriptions
or bios only), and the service replaces its lists with it. Unavailable, empty-named and
duplicate-named entries are left out; a duplicate or empty entry logs once at Debug verbosity and
the first one is kept. Aliases, interaction points, availability and GameObject links stay in
Unity.

A large list is sent as separate updates for actions, objects and characters. When one list alone
passes 12 KiB, nothing is sent and a warning names the list; register fewer targets or shorten
their descriptions. After a connect or reconnect, the character sends its runtime targets again,
because a new service session does not remember the previous one.

## Troubleshooter checks

Open **Convai** > **Troubleshooter**, or **Open Troubleshooter** in the Actions Editor or the
Convai Actions Inspector. It picks the scene's only Convai Character for you. Each check shows a
status, an explanation and, when the fix is safe and mechanical, a **Fix** button:

- The Convai Actions component and the Action Runner are present (fix: add the component).
- The character has at least one action (points at **Add Action**).
- Every action has a bound behavior (opens the Actions Editor at that action).
- Known targets have a scene object.
- Every Convai Action Target in the scene reaches the character (fix: add a Known entry).
- The component an action's behavior needs on the character is present, such as
  `ConvaiNavMeshLocomotion` for Walk To Target (fix: add it).
- The component an action's behavior needs on its target is on a known target, its children or its
  parents (fix, when there is exactly one known target: add it). [Actions catalog](actions-catalog.md)
  says which behaviors need one.
- Configuration findings: blank or duplicate action names, blank or duplicate parameter names,
  connectors out of order, a `Choice` parameter with no choices, a bound component that is not an
  action behavior, a risky target requirement, a name used in both target lists, an empty scene
  object reference, a missing description or bio, an invalid initial attention object, and every
  action turned off. The same findings are logged when the character connects.

**Fix All (N)** lists the fixes, asks, then applies them as one undo step and checks again. Each
section has its own **Fix These (N)**. Click **Recheck** after changes elsewhere.

## Common pitfalls

- An object-only action receives a character target: the target resolved as a character and the
  action requires an object, and the step reports, for example,
  `Action 'Pick Up' target 'Player' required Object but resolved Character. Remaining batch will abort.`
  Set the target requirement to `Either` for generic movement, or split the action into object and
  character variants.
- The Action Runner receives a command and does nothing useful: the runner is missing or disabled,
  the action is missing, its behavior is invalid or the target has no scene object. Run the
  Troubleshooter, read [Step outcome logging](actions-extending.md#step-outcome-logging), and watch
  Live mode.
- A batch stops partway: a step did not succeed under `StopBatch`. See
  [Common pitfalls](actions-extending.md#common-pitfalls) in Extending actions.
- Editing a Convai Action Target's description changes nothing: a Known entry with the same name
  overrides it. Edit the entry, or remove it.
- A target name in a log does not match: add an alias, or rename the target. See
  [When nothing happens](actions.md#when-nothing-happens).

## See also

- [Actions](actions.md): what actions are, and why one did not run.
- [Actions catalog](actions-catalog.md): every built-in action behavior.
- [Extending actions](actions-extending.md): write your own action behavior.
- [Actions integration tutorial](actions-integration-tutorial.md): a custom action from start to finish.
