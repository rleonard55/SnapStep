# Windows Studio handoff

**Implementation status.** The [Assistant Studio preview](../docs/ASSISTANT.md) exercises a shared editor, ChatGPT sign-in, text suggestions and eight local MCP tools for the explicitly granted open guide. A separate recorder captures bounded pointer actions and optional reviewed window images. Full capture qualification remains outstanding. The full architecture and release criteria below still apply to recorded projects.

## Decisions and scope

The December 14, 2026 AI Tutorial Recorder specification governs the product. Retain the October walkthrough editor’s direct manipulation, conditional properties, synchronized step selection and progressive disclosure. Implement a new open-source C# application using .NET 10 and WPF. Existing SnapSteps projects remain untouched. There is no v1 import, collection outside recording sessions, live simulation against a website or automatic publishing in the initial scope.

The first end-to-end milestone ends with the same reviewed revision exported to both a self-contained offline HTML player and a script-free knowledge article. The later simulation, document, video, browser adapter and deployment screens have separate release gates. Do not expose an output in a release until its renderer is qualified.

## Studio behavior

- Use a single active project, revision, step ID, selected object, playback position and undo history. Switching Guided and Assistant Studio changes the right pane. Returning to Guided restores the prior inspector selection.
- The navigator owns structure. The canvas owns placement. The inspector edits the selected object. The timeline owns playback and duration. Show coordinates and source details under Advanced.
- Persist user-authored changes as a new working revision. Autosave completed transactions and display recovery and save failures. Merge and split preserve ordered source references. Manual explanatory content has explicit author provenance.
- Route ordinary explicit reversible commands directly to the undoable working timeline. Stage generated text, bulk edits, inferred grouping and masks as comparisons. Require an explicit choice to apply each proposed batch. Recheck the base revision at apply time and surface conflicts without replacing newer edits.
- Default the Windows UI to the system theme. At 1440×900 use a 248 px navigator and 352 px inspector. At 1280×720 use the collapsed navigator and compact properties. At 1024×640 keep the active step visible and use on-demand panes. Validate at 100% and 150% scaling, including keyboard-only access, Windows contrast themes, reduced motion and screen readers.
- Use Segoe UI Variable where installed and Segoe UI as the Windows fallback. The design reference uses a 4 px spacing grid. Keep the active hotspot distinct from focus and represent warnings with both a label and an icon. Restore focus to the invoking control after dialogs.

## Data flow and protection

| Boundary | Decision and failure behavior |
| --- | --- |
| Target scope | The author selects and starts one window. Recheck eligibility before accepting an interaction or frame. Pause on focus loss, a changed window or an unknown boundary. Require deliberate resume. Never fall back to a monitor. |
| Observation | Use a dedicated UI Automation worker and selected-window graphics capture. Record semantic actions and bounded visual states with monotonic timing, DPI, crop transforms and normalized target bounds. Discard ineligible events. Record loss counts and uncertainty. |
| Sensitive input | No printable key stream, clipboard history or credential values. Use placeholders for ambiguous text. Mask or discard suspect images locally before storage or model submission. Keep recorder controls out of the image. |
| Save | Stop and commit without waiting for inference. Use a versioned SQLite project and local content-addressed assets with restrictive user access. Recover only complete writes. Preserve explicit gaps and validate any imported paths and sizes. |
| Draft | Start from deterministic event grouping. Each proposed action and outcome references available event IDs. Missing evidence requires manual correction or a clearly labeled suggestion. |
| Redaction | Create new protected pixels, discard hidden content and regenerate dependent thumbnails, annotations, text, audio and previews. Never ship original layers or hidden values. Block downstream use when regeneration fails. |
| Purge | Require explicit desktop approval. Identify shared references and derivatives first. Immediately exclude the affected data from reads and jobs, clear affected undo history and invalidate approval. Remove assets, caches and references. Surface partial cleanup and keep the project blocked until verified. External exports are beyond the project’s control. |
| Release | The author checks every included image and text, resolves blockers and approves the revision. Bind approval to protected content and selected output settings. Revalidate before writing. Editing invalidates approval. Exporters consume the approved snapshot only. |

A protected project folder, system encryption and audit data minimization are implementation requirements. Storage and purge guarantees require measurement including SQLite journals, cached derivatives and recovery copies. Do not describe logical deletion as secure erasure of storage media.

## Internal assistant and ChatGPT

Use the official [open-source sign-in flow](https://developers.openai.com/siwc/token-sharing-open-source) with a system browser, installation identity, PKCE, validated loopback callback, state and nonce. Check granted scopes and eligible models for the chosen account and workspace. Keep credentials in Windows-protected storage. Do not reuse Codex credentials or forward the author’s sign-in to an MCP client.

1. Offer **Continue with ChatGPT** for setup and offline authoring. Restore a connected account and preferred eligible model on opening Assistant. Show the one-time plan-use notice, connected workspace, usage management, sign-out, declined access, quota and reauthorization states. Follow the [sign-in interface guidance](https://developers.openai.com/siwc/ui-ux-guidelines).
2. Show the destination and selected scope beside **Send request**. Only pressing the action sends guide context. A dropdown switches to **Review request** for a detailed preview and one-time send. Remember the choice. Keep pixels and existing keyboard values local. Show proposed changes before the author applies them. Honor organizational blocks. Keep demonstrations synthetic until data handling, retention, training, region, tenant and contract requirements have undergone independent review.
3. Use supported streaming Responses requests with `store: false`. This setting alone establishes no contractual retention guarantee. Include only the approved context. Treat UI text and model responses as untrusted. Do not grant arbitrary desktop control, remote tools or unrestricted retrieval. Respect the [current capability limits](https://developers.openai.com/siwc/token-sharing-open-source/preview-limitations).
4. Validate the result against the project revision, proposed edits, source references, uncertainty and warning fields before presenting it. A failed stream, invalid response, timeout or cancellation leaves the local draft intact. Never switch providers or resubmit evidence silently.
5. Log provider, model version, purpose, request identifier, state, elapsed time and usage when available. Exclude captured content, private paths, tokens and raw prompts. Show cancellation and limit handling to the author. Measure cost, completion time and unsupported actions on synthetic examples before choosing operating budgets.

## MCP capability matrix

The following names describe the full planned tool families. The [preview tool inventory](../docs/ASSISTANT.md#local-mcp-tools) lists the implemented subset. The internal assistant and external bridge share the application's revision and validation services. Keep read, propose, mutate and approval-request operations separate.

| Family | Desktop counterpart | Permitted operation and essential test |
| --- | --- | --- |
| `snapstep_project_*` | Library | Create, list, open and save granted projects by opaque ID. Reject cross-project IDs and arbitrary filesystem paths. |
| `snapstep_capture_*` | Recorder | Request a target and start, pause, resume within scope and stop. Test rejection of silent start and target replacement. |
| `snapstep_evidence_*` | Source inspector | Read permitted event details and bounded image crops. Verify denied and purged evidence is unavailable. |
| `snapstep_step_*` | Navigator | Add, edit, order, merge, split, hide and undo. Verify source lineage and conflicts after a concurrent edit. |
| `snapstep_canvas_*` | Canvas | Position callouts, targets, masks and annotations. Reject out-of-range positions and stale frame IDs. |
| `snapstep_privacy_*` | Privacy center | Review findings, propose masks and request purge. The model cannot confirm its own deletion request. |
| `snapstep_ai_*` | Assistant | Request enrichment, submit evidence-linked suggestions, compare and cancel. Reject invented evidence references. |
| `snapstep_review_*` | Review | Inspect blockers and request sign-off. The desktop author is the sole approval authority. |
| `snapstep_export_*` | Outputs | Preview and generate approved formats, report job status and cancel. Reject stale revisions and unauthorized destinations. |
| `snapstep_simulation_*` | Practice | Configure allowed synthetic expectations, hints and retries. Reject source application actions. |
| `snapstep_media_*` | Multimedia | Adjust narration, captions and timings. Reject requests for unapproved evidence or an unconfigured voice service. |
| `snapstep_system_*` | Preferences | Inspect capabilities, policy and minimal diagnostics. Never expand client grants or return credentials. |

Use the [C# MCP SDK](https://csharp.sdk.modelcontextprotocol.io/v1/concepts/transports/transports.html) with a local stdio bridge and a same-user authenticated channel to the attended desktop. Pair only when enabled. Bind grants to client, project, operations, content class and time. The illustrated 30-minute expiry is a design default. End access at revocation, session expiry or disconnection. Later remote access requires a separate authenticated transport review.

MCP access can itself transmit data externally. For editing, obtain an explicit time-limited grant to the open project. The client can read saved guide text including hidden steps. Exclude source recordings, pixels and demonstration input. Treat access to any future evidence or release tools as a separate decision. Enforce limits in the application service even if a client supplies conflicting arguments. Use explicit schemas, bounded responses, pagination, cancellation, expected revisions, request identifiers, idempotency for retries and metadata-only audit entries. Provide no generic shell, filesystem, live-browser or database tools.

## Implementation gates after design review

| Gate | Evidence required before continuing |
| --- | --- |
| 0 · Feasibility | Synthetic application with menu, typing, selection, drag and visible save result. Test scoped capture and control exclusion at 100% and 150% DPI, ≤10 px alignment, zero excluded events and images, UIA timeout, protected windows and loss of focus. Measure capture overhead, bounded queue behavior and resource budgets. Verify authorized sign-in and the local MCP connection separately. |
| 1 · Capture | Reopen a 20-action native/browser fixture in order. Verify safe text, shortcuts, drag, scroll, click variants, menus and before/after associations. Recover completed records after a crash or disk-full event. Submit the demo and privacy results for review before enrichment. |
| 2 · Authoring | Produce both HTML formats from one approved revision. Verify offline replay, no network requests, escaped script-free article, and a 30-step 1080p benchmark targeting under 15 MB without sacrificing readability. Validate the article in an authorized ServiceNow test instance before claiming compatibility. Test redaction propagation, permanent purge, agent permission failures, revocation and offline editing. |
| 3 · Training | Check click and sample-input simulations, hints, retry and skip. Verify captioned Word and PDF pagination. Expand interaction types only after the base simulation is qualified. |
| 4 · Multimedia | Check timing, speech, captions, pointer transforms, 480p, 720p and 1080p readability, encoder licensing, file size and render cancellation. |
| 5 · Distribution | Review signing, licensing, update rollback, support diagnostics, retention, release policy and any remote or browser adapter. Verify restore from a compatible project backup before schema promotion. |

Review long sessions, 50+ steps, duplicate frames, permission denial, model failure, overlapping windows and display changes. Record missing events, processing failures and manual recovery actions. Roll back an unqualified build to the previous signed build with a compatible protected project backup. Never restore purged source evidence through rollback.
