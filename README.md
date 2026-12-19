# SnapStep 2.0

Download the [Windows x64 installer from GitHub Releases](https://github.com/rleonard55/SnapStep/releases/latest). To build from source, use the .NET 10 SDK on Windows x64 and follow the [build and test commands](docs/ASSISTANT.md#build-and-verification) and [installer packaging instructions](docs/ASSISTANT.md#windows-installer). Standard builds include action sounds and all four background music tracks. Local audio overrides are optional. The bundled Getting Started demo includes its own narration.

The editor follows the Windows app theme and starts with no project open. Choose **Open demo project** on the home screen to see a walkthrough captured in SnapStep. Press **Play** to watch it or edit your local copy to practice. The demo is also available under **Settings → Projects**. Use synthetic windows and approved training content. This build does not publish tutorials or connect to ServiceNow.

SnapStep checks this repository for newer stable releases at startup. Open **Settings → Updates** to check manually or download a verified update and start Windows Installer. Use **Copy version** when reporting a problem and **Release notes** to see what changed.

## Upgrade from SnapSteps 1.x

Run the 2.x Windows installer to upgrade a registered SnapSteps 1.x installation. Setup closes the old Studio when it can do so normally, installs 2.x, and redirects standard SnapSteps shortcuts after installation succeeds. Finish any active recording and quit from the tray if prompted. The 1.x files and recordings remain on disk. To return to 1.x, launch `SnapSteps.exe` from its original installation folder or rerun the 1.x installer to restore its shortcuts.

On the home screen, choose **Open older recording…** and select the recording’s `session.json` file, usually under **Documents → SnapSteps → Recordings**. Save it as a new `.snapstep` file. The importer copies directions, recorded actions, and available screenshots. Legacy blur masks become permanent solid covers in the imported copy. See [older recording compatibility](docs/ASSISTANT.md#older-recording-compatibility).

## Move an editable recording

Each new recording saves as one **`.snapstep` file**. It’s a ZIP that SnapStep opens directly. Hover over the project name in Steps to see the file path, or choose **Settings → Show in folder** to locate it. Wait for narration to finish preparing, close the project, then copy the file to a writable local folder on another PC. In a compatible SnapStep build, choose **Open project** or press **Ctrl+O**. Edits save back into the file.

**Keep project files private.** They are unencrypted. Anyone with the file can recover original screenshots, even under cover annotations, and inspect hidden steps, captured values and narration. Use **Export** to create a reviewed copy for viewers.

If SnapStep cannot save a new recording in the chosen folder, it tries to open a recovery `.snapstep` file in the default Projects folder. You can find that file through **Open project** or **Settings → Projects → Show in folder**.

## Start a recording

1. Select **New recording** and type over the selected project name, or keep the suggestion. Use **Browse** to choose where to save the `.snapstep` file. Choose **Screen**, **Window**, **Region**, or **Clean browser**. Screen and Region initially select the monitor containing SnapStep. Each screen tile shows a local snapshot. For Region, choose **Select region** and drag a rectangle on that display. Use the refresh icon next to the source choices to update the current previews. SnapStep remembers the source type and **Include in recording** options when you choose **Start recording**. For the first recording, screenshots, text entry and shortcuts are on, narration follows Voice, and microphone transcription is off. Narration sends visible scripts, including the title card, to Microsoft Edge when the recording saves. Screenshots can show text even when text capture is off.
2. For a tutorial that opens an app from **Start**, choose **Screen** on the display where you will click Start, type in Windows Search and open the result. A region must include the taskbar button and search field. Window mode stays with one app.
3. Work in the selected area. The floating bar opens along the lower edge when possible and shows status and action count. Drag its title if it covers something you need. Use **Pause** and **Resume** as needed. Leaving the selected window pauses window capture. Screen and Region can include other apps and notifications. Choose **Stop** to finish. With screenshots enabled, the last available frame after your last action becomes a **Final screen** slide.
4. SnapStep saves supported text automatically and opens the timeline. Select a typing step in **Guided** to change or clear **Text to type**, then choose **Save changes**. Look for **Review typing** when an example is missing. For some new recordings, **Local OCR** can suggest a value from the field image. Check the suggestion before saving. Editing text does not change captured pixels. Choose **Open project** in the top bar or press **Ctrl+O** to select a `.snapstep` file. Choose **Settings → Close project** to return home.

SnapStep captures clicks relative to the selected source, drags, simplified movement paths and mouse wheel direction. Nearby wheel movements in one direction form a single **Scroll** step. Playback shows the direction, pointer and captured images. It does not reproduce the exact distance. Open recordings that include scroll steps in Preview 18 or later. On new recordings, SnapStep saves the bounds and role of the clicked control when Windows UI Automation provides a usable match. Camera framing and instruction placement use those bounds. Older recordings, unsupported controls and clicks moved outside the control use the click point. Open new projects with Preview 26 or later. When Windows supplies a control label, SnapStep uses it in the step title and directions. File Explorer search clicks and typing use the fixed label **Search**. Unidentified clicks use the marker and its position in the window. With text recording enabled, the project keeps the final value of a supported field, including any pre-existing text. Field changes and keyboard activity wake the reader. A final check on focus change helps preserve quick edits. A control that never reports an accessible change may still be missed. Playback types the corrected value into a temporary field at the recorded target. Older recordings use an estimated field size. In a supported arithmetic display, a simple calculation such as **12 + 4** can become one editable typing step before you click **Equals**. If you type the numbers and click **Plus**, the recorder keeps the two typing steps separate when it recognizes the operator and observes both values. For fast entry, a visible completed equation and matching clicks can recover missed digits when you click **Equals**. Check the inferred values in **Guided**. Screenshots remain independent and can show earlier text. SnapStep does not save microphone audio, raw printable keystrokes, clipboard contents or continuous video. See [recording limits](docs/ASSISTANT.md#window-recording).

New recordings start with editable narration drafts written from the captured actions. The drafts introduce the walkthrough, call out named controls, read supported keyboard shortcuts in plain language, and prompt viewers to check the final screen when one is captured. Open **Guided → Narration** to review or edit the words. SnapStep generates the drafts locally. The existing **Generate narration** setting controls whether SnapStep prepares spoken audio on save.

### Record in a clean browser

Choose **New recording → Clean browser** and select Microsoft Edge or Google Chrome. **Start recording** opens the selected browser in Guest mode with a temporary profile, so you start without your browser account, usual tabs, cookies, history, or extensions. Open the site in the address bar and keep the workflow in that window. Tabs in that window are included. If SnapStep cannot verify Guest mode, try the other browser. **Stop** closes the session and removes its profile. Files you download outside the profile stay in their download location.

### Optional microphone transcript

**New recording → Transcribe microphone** starts off. Turn it on to use local Windows dictation during recording. **Assistant → Review or edit transcript…** lets you correct or delete the saved text. The transcript stays separate from the steps and viewer exports.

**Portable projects are unencrypted.** Anyone with the project or a copy can read the transcript. To give ChatGPT context, review the text and select **Send transcript with this request**. This shares the entire transcript for one request, even when you select a single step.

## Edit and play slides

**Undo** and **Redo** restore saved edits while the guide is open. Ctrl+Z and Ctrl+Y work outside text and combo boxes. Guided and authorized MCP edits use the [same guide command](design/GUIDE-COMMANDS.md). The following changes apply to the current source build. An older installed preview keeps its original behavior.

- **Settings → Local OCR suggestions** starts on for each session. When Guided opens an unnamed click, SnapStep looks for nearby text in a small crop of the saved screenshot using Windows on this PC. **Use suggestion** fills the editable title and instruction. Check them before choosing **Save changes**. Screenshots and crops stay local. Suggestions require a supported Windows recognition language.

- **Title card** opens new recordings with a three-second introduction. With narration, the card stays up for at least three seconds and gives viewers a short beat after the voice finishes. Edit **Tutorial title** and **What viewers will learn** in Guided. Use **Import image** for a local PNG or JPEG, or choose a color, gradient and illustration. To design a custom card, select it and ask Assistant to “Use a teal gradient and draw a calculator on the right.” Check the preview, then apply or dismiss it. Clear **Generate narration** before recording if you want to review the suggested wording before Microsoft receives it. For an existing recording, choose **+ Title card** beside Steps. Hide or delete the card if you prefer to start with the first action.
- **Steps** shows a distinct icon and color for each action. Drag a card to reorder. Hover over a card or tab to it to reveal **More actions**. Select the chevron or right-click the card to duplicate, delete, move, or insert a step. Hover between cards or tab to the gap to reveal **+**. Insert reuses the image and its annotations with a new click and empty typing field. Duplicate copies the current edits. Delete removes a step from the guide and exports while retaining the original source capture. Keep one visible step. Save any draft first. Expand **Step details** below the canvas to see the capture reference and dimensions.
- **Re-record steps** — Right-click the step to replace and choose **Re-record step…**, or right-click the first step in a range and choose **Re-record range…**. Choose the source and record the new actions. In **Review replacement**, select each captured step to inspect its screenshot, instruction and captured typing. **Apply replacement** saves the swap as one undoable edit. Title cards are edited separately. To replace a final screen, record an action with screenshots on and stop when the new result is visible.
- **Compatibility** — Older previews can reject projects with newer fields. Projects that contain a saved replacement capture require Preview 46 or later. Undo in the open session or restore a copy saved before the replacement to return to the earlier content.
- **Guided** lets you change directions, the demonstration and its timing. Click the instruction directly on the canvas or edit **On-screen instruction** in the panel. Both share one draft. Enter finishes inline editing, Shift+Enter adds a line, and Esc cancels the inline changes. Choose **Set target** or, for a drag or move, **Set end point**, then click the canvas. You can also drag the points directly. Expand **Position & timing** for coordinates, mouse path, duration and callout position. Expand **Narration** to see the automatic script or enter custom narration. **Preview this step** plays the current draft in place and returns to the same editing position. With Voice on, Microsoft Edge processes uncached narration, including draft scripts. Use **Save changes** to commit the step or **Discard** to clear its draft.
- **Edit screenshot** starts in **Select**. Choose **Arrow**, **Box**, **Text** or **Cover**, then drag to draw. **More** contains **Highlight**, **Number** and **Underline**. Use the color swatches and caption in the inspector. Expand **Background** for a form, list or confirmation template. Drag to move or resize a mark. With the canvas focused, arrow keys nudge the selected mark by 1% of the image width or height, and Shift+arrow moves it by 10%. Press Delete or use the trash button to remove it. Select overlapping items in **Layers** and move them forward or back. Use the zoom selector below the canvas. Hold Space and drag, or middle-drag, to pan. Use the Undo and Redo buttons or press Ctrl+Z and Ctrl+Y to step through annotation edits. Use **Save** or **Discard** in the inspector footer. **Export PNG** saves a flattened image. Share that PNG to keep the covered areas hidden. The project keeps the original capture.
- The numbered timeline sits above the playback controls. Each visible step has a thumbnail, an action label, and a title inside its segment when space permits. Segment widths match the planned playback time and stay steady during playback. Hover over a narrow segment for the full step preview. **Play** starts at the playhead. **Restart** plays from the beginning. The buttons beside Play skip to the previous or next visible step. Use the speed selector beside Next to play at 0.5× to 2×. Microsoft Edge narration starts on with Ava Neural. In Studio and the offline HTML replay, the instruction plays before each animated action. The playhead advances while the voice loads and speaks, then continues through the action. The time scale includes narration and shorter idle holds. The total is an estimate until the audio timings are known. **Pause** holds the current camera framing. Scrub to inspect any frame. Click the person speaking to toggle narration. Hover over the speaker button at the right to adjust Master, Narration and Music, or to choose a voice or track. Press the button or use Up or Down from the keyboard to enter the controls. Escape closes the list or popup. Blue highlights show active audio and a slash marks muted audio. Open **Voice settings** to choose a voice, listen to a slide or edit its script. The Edge voice list is cached locally for immediate selection. SnapStep refreshes the list in the background when due and keeps the last successful list while offline. While Voice is on, saving edits prepares missing narration in the background. Prepared narration travels with the project. SnapStep reuses matching clips until the script or voice changes. Microsoft processes uncached scripts.
- **Settings → Playback → Action sounds** controls the recorded clicks, scrolling, dragging, shortcuts, typing and the completion bell. The setting starts on and is remembered on this device. Use **Effects** in the player’s volume menu to adjust its level independently of narration. Scrubbing is silent.
- The playback volume menu and **Settings → Playback** offer Professional Learning, Silent Horizon, Soft Focus, and Tech Pulse. New recordings start with Professional Learning at 5%. Use the music note button to mute music or bring it back at the same level. The track loops quietly through the guide, including narration. The project file remembers the track and volume.

## Export a tutorial

To add a required question, select a step and choose **Guided → Knowledge check → Add question**. Enter two to four answers, mark the correct one, and save. In **Offline replay (.html)** and **Interactive walkthrough (.html)**, the question appears after the slide. A correct answer unlocks the next activity. Answers stay in the current session. Projects with saved questions require Preview 42 or later.

Save the step, finish any pending review, then choose **Export**. Pick offline replay HTML, interactive walkthrough HTML, knowledge article HTML, editable Word, PDF handout, MP4 or an agent skill. Viewer exports can include saved typing and shortcuts for visible steps. Edit or clear typing in **Guided** before exporting. Check screenshots separately for visible data. You can check **I reviewed these images and text for sharing** immediately. Previous and Next are optional. Changing the format, resolution, export details or narration clears the confirmation. Exports are unencrypted.

**Preview before sharing.** Switch formats to see the selected step in the export window. Use **Play step** or scrub the silent replay and video previews. Narration and browser layout can affect final timing and placement. PDF shows the rendered page. Word and article previews approximate the layout in the destination app. Use **Fit width** for detail and **Fit page** for an overview. Skill preview shows the entire generated file. Previewing stays local.

Online Edge narration starts on for offline replay and MP4. Export reuses cached audio and sends only missing scripts for visible steps to Microsoft. Use **Include action sounds** to export mouse, shortcut and typing sounds. This follows the player setting by default. The export dialog lets you choose a different background track or volume for this file. For a silent export choose **Off** for music and clear both audio checkboxes. The exported files play offline. The replay fills the browser window. Use **F** or the full-screen button to hide browser chrome. Hover or tap for playback controls. The HTML replay animates the pointer. For MP4, choose **480p**, **720p** (default) or **1080p**. The estimated file size updates with the resolution and narration setting. All three use H.264 at 24 fps. Actual size varies with compression and speaking speed. Studio, HTML replay and video start with the full screenshot, ease in toward the target and pull back before a different area. Nearby actions stay zoomed and pan smoothly to the next target. Studio shows the step number inside the instruction card. During playback, a hollow glowing circle marks the click point. It keeps the same visual size as the camera zooms. Typing highlights the field instead. The editor keeps the draggable ring for precise positioning. Typing overlays fit the recorded field when its dimensions are available. Screenshots and annotations scale together. Title and result slides stay wide. A different aspect ratio leaves narrow bars beside or above the image. PDF uses image-based pages. Article HTML embeds images and contains no script. Check how the target knowledge editor handles them before publishing.

The article, Word and PDF share a navy and blue layout with a title band, prerequisites, numbered actions and a separate result. Replay and MP4 use matching focus rings and light instruction cards. Skill files keep the same section headings in plain Markdown.

### Export an interactive walkthrough

Choose **Interactive walkthrough (.html)** for an offline exercise. Under **Learner modes**, choose **Both (learner chooses)**, **Guided practice only**, or **Quiz only**. The export uses the visible slides in their saved order. Use **Previous** and **Next** to review the images and directions. For each typing action, confirm or replace **Sample text for this action** with a synthetic value. Slides with **Type after action** require both the click and the text. For consecutive actions that belong to one walkthrough step, select the second and later slides and turn on **Join the previous walkthrough step**. These settings apply to this export.

Open the exported file in a browser with JavaScript enabled. The start screen offers a choice when both modes are included. **Guided practice** outlines the active area, changes the cursor to match the action, and offers a stronger outline through **Show hint**. **Quiz** asks learners to locate each click target and select the recorded text field before typing. Both modes display any annotations saved on the screenshot and support Tab to focus a target and Enter or Space to activate it.

Learners perform each action, enter the exact sample and select **Check text**, or answer a saved knowledge check. Incorrect attempts keep the activity open. The completion recap shows first-try results, along with hints used in Guided practice or incorrect attempts in Quiz. **Restart** returns to the start screen. Refreshing also clears the current attempt.

Visible drag, scroll, shortcut and move actions require a retake, a supported action in **Guided**, or hiding the slide before export. A click or typing action needs a screenshot or an authored replacement image. Recheck authored directions and screenshot pixels after replacing a sample value. The file embeds the reviewed images and sample values, so share it only with the intended audience.

### Export a reusable skill

Choose **Export → Agent skill (SKILL.md)**. Give the task a descriptive title, add the purpose and prerequisites, and describe the starting app and screen and the expected result. Review the generated text. Choose a parent folder to create a named folder containing `SKILL.md`. Copy that folder to a compatible agent's skills directory. The file itself grants no access and runs no code.

The skill lists required inputs and visible actions in order. Each action includes a check, available control labels and roles, and a cue for the next action when present. It asks the agent to explain the task or, when requested, perform it with the user's authorized tools. It uses placeholders for typing. Review authored text, labels and keyboard shortcuts for sensitive content. Replace vague markers with control names in Guided before exporting. A skill has no screenshots, recorded audio, transcript or narration.

The **Knowledge article** option creates a script-free HTML page with a short introduction, optional prerequisites, numbered instructions and embedded images. Title cards and results stay outside the action count. Check the imported layout before publishing.

## Use the assistant

The assistant writes for a beginner. It favors short directions starting with an action verb, keeps known control labels and asks about uncertain targets. Review proposed edits before applying them.

1. Open **Assistant** to ask for edits, or switch to **Guided** to edit fields manually. Select the **Revision history** icon beside Redo to restore a version from the open session as a new, undoable edit. Entries from previous sessions show the change log only.
2. Connect once with **Continue with ChatGPT** and choose a model. Opening Assistant restores a saved session and the last model if it is still available. **Send request** immediately sends the prompt and selected guide content to OpenAI. The dropdown switches to **Review request** if you prefer to inspect each request and choose **Send once**. SnapStep remembers this choice. **Allow mouse and keyboard edits** and **Edit screenshots and annotations** start checked. Clear either option to exclude that layout information. Existing keyboard values and screenshot pixels are excluded. Review proposed changes, then use **Apply changes** or **Dismiss**.
3. To use an external MCP client, close the preview first. Configure your client to launch the same executable with `--mcp` over standard input and output. Open the project you want to edit in that window. Under **Settings → MCP**, confirm **Direct edits with Undo** to authorize the attached client for up to 30 minutes. It can read saved guide text including hidden steps and may share that text externally. Grant only for content you can share. Use **Revoke access** at any time. Changing or closing the project ends access.

SnapStep uses the Microsoft Edge Read Aloud online catalog. The [Assistant and recording notes](docs/ASSISTANT.md) describe the integration boundaries and verification limits.

## Design review

Open the [offline design prototype](design/SnapStep-Review.html) in a browser from your checkout to explore 203 screens. It illustrates the authoring workflow with synthetic data.

The first release is a Windows tutorial authoring tool. A person records one selected window, reviews evidence and produces an offline replay and a knowledge article from the same approved revision. None of the demonstration controls performs a real recording, external request, deletion or export. No production data is needed.

## Review the two stories

| Entry | IT administrator | Office author |
| --- | --- | --- |
| First run | [Create a configuration item](design/SnapStep-Review.html#Awelcome) | [Reserve a room](design/SnapStep-Review.html#Bwelcome) |
| Capture | [Window boundary](design/SnapStep-Review.html#Aready) | [Window boundary](design/SnapStep-Review.html#Bready) |
| Editing | [Guided Studio](design/SnapStep-Review.html#Aedit) | [Guided Studio](design/SnapStep-Review.html#Bedit) |
| Assistant | [Proposed instruction](design/SnapStep-Review.html#Aproposal) | [Proposed instruction](design/SnapStep-Review.html#Bproposal) |
| Privacy | [Solid mask](design/SnapStep-Review.html#Amask) | [Solid mask](design/SnapStep-Review.html#Bmask) |
| Author review | [Check revision](design/SnapStep-Review.html#Areview) | [Check revision](design/SnapStep-Review.html#Breview) |
| Outputs | [HTML selection](design/SnapStep-Review.html#Aexport) | [HTML selection](design/SnapStep-Review.html#Bexport) |

Open the [screen inventory](design/screens.csv) for screen names, dimensions, and local routes. In the local prototype, select **Show links** to reveal the active areas. Use the screen picker to jump to a specific state, **Other story** for the matching scenario, arrow keys for screen order and Escape for the previous view.

1. Choose either story. Continue with ChatGPT or work offline. Create a project, confirm one window and start recording. Check pause, focus loss, resume and stop.
2. Review the saved evidence. Compare the original scope with the masked evidence selected for a draft. Decline the request to try the local route.
3. Select the hotspot, instruction and step. Switch studios. Review, accept or dismiss an assistant suggestion. Inspect the effect of changing an approved tutorial.
4. Review the privacy mask and source purge separately. Proceed through author review to both HTML previews. Inspect later practice, document and video concepts from the success screen.
5. In the local copy, open MCP from the starting screen. Grant a scoped session, deny its recording request and revoke access. Check both recovery and narrow-window examples.

## What is ready for review

- [Design language](design/SnapStep-Review.html#Afoundation), [component states](design/SnapStep-Review.html#Akit), [workflow overview](design/SnapStep-Review.html#Aflow) and [release gates](design/SnapStep-Review.html#Agates) are in the offline prototype.
- The local review has the complete screen set and includes navigation and compact-layout fixes. It uses Windows system fonts where available.
- Screens illustrate representative states. Interactive areas switch among predefined examples. Field input, focus recovery, storage, capture, security and AI behavior still need runtime validation.

## Review checks

Playwright opened the local review in Chromium and found 203 reachable screens and 4,439 navigation targets. No destination was missing. The scan found no empty screens, browser script errors, external requests or overflow in the measured visible elements.

Each route below ran in both stories. The eight walkthroughs exercised 170 clicks.

| Route | End state checked |
| --- | --- |
| Sign in, record, lose focus, resume, apply a suggestion, mask evidence, approve and preview both HTML outputs | Practice completes after a hint and sample input |
| Pair an MCP client, grant a session, deny a recording request and revoke the session | Client access shows as revoked |
| Preview, approve, choose narration and captions, then export a video | Video completion screen appears |
| Work offline, save, use the local draft, mask and purge evidence, approve and edit again | Previous approval shows as invalid |

## Handoff

Read [Workflow and engineering decisions](design/HANDOFF.md) for workflow and architecture context.

**The assistant preview is separate from capture qualification.** Review the two stories, privacy and approval boundaries, automation scope, accessible layouts and the offline design screens. Full capture qualification, AI enrichment of images and export milestones remain open. Tests used a dedicated synthetic window. No external deployment was performed.
