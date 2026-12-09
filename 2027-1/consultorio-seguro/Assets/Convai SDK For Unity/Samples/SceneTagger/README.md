# Scene Auto Tagger sample

This sample walks through the authoring workflow using a generated fixture scene. Import it, then choose **Convai** > **Samples** > **Create Scene Auto Tagger Demo Scene**. Save the open scene first; the fixture is added additively. It creates a separate scene and material assets in a new `Assets/SceneTaggerFixture` folder. Existing open scenes stay open and are not saved by the generator.

Open Scene Auto Tagger, choose a configured account character, discover and analyze the fixture. Try the dark and metallic objects, the thin artwork panel, and the repeated exhibits. Enable **Re-analyze tagged objects** to check that the hand-authored description is preserved. Compare **Keep separate**, **Nearby clusters (recommended)** and **Group all verified** before you choose **Apply**.

Correct a proposal, analyze it with a note, edit its view, use the new image, analyze again, choose **Apply**, and undo. Standing positions require an existing baked NavMesh and are off by default. Add your configured Convai character and its existing gaze and movement setup when testing live description, looking and walking.

To tag fixture objects from your own Editor code instead of the window, see [Use it from code](../../Documentation/scene-auto-tagger.md#use-it-from-code) in [Scene Auto Tagger](../../Documentation/scene-auto-tagger.md).

The fixture is an authoring exercise. Passing it does not qualify every material, pipeline, native platform or Convai service behavior.
