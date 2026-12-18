# Guide commands and source references

Studio and the attended MCP server edit the selected timeline on the WPF dispatcher. The first command, `step.edit_text`, changes a title, instruction or narration override. Each step already has an ID and evidence reference, and a text edit preserves both. The guide owns the ordered, editable steps. Each step references immutable source evidence. Several steps can share that evidence. A screenshot cover also leaves the source intact, so it cannot serve as an irreversible redaction.

## Boundaries

1. Guided and the canvas callout share one instruction draft. Save changes builds typed commands for the selected step. Both MCP batch tools decode the same commands. Text field definitions supply the editor limits and the discovery metadata in `tools/list`. A future shortcut or CLI can submit the same commands without parsing screen coordinates.
2. The session checks the selected timeline, project ID, grant, expiry, retry receipt and editor availability. The timeline checks the route, revision, step identity, evidence, duplicate fields and content before producing a change set. A combined Guided save, including cue corrections, stays one transaction.
3. Explicit author edits commit directly. With **Direct edits with Undo**, the client can call `snapstep_step_apply_edits` to commit an entire batch in one revision. The original `snapstep_ai_propose_edits` always stages a proposal, even under this grant. The desktop shows the actual before and after values. Clients get only the existing receipt and field identifiers. No client can approve its own proposal.
4. The timeline persists before advancing its revision or history. Undo and redo create new revisions. A successful new edit clears redo. Replaced values remain in memory for the session only. The client can still undo only its own latest direct change. It cannot replay author decisions.

## Title cards and layers

The existing edit tools advertise `step.edit_title_design`. Only title cards accept `titleBackground` (Default, #RRGGBB or #RRGGBB|#RRGGBB), `titleBadge` (up to 32 characters) and `titleArtwork` (Screens, Rings, None or Draw). The tool description supplies the shape grammar. A Draw illustration has at most 16 circles, rectangles, lines or polygons in a 100 × 100 area and a 600-character limit. The renderer accepts numeric coordinates and RGB colors. It never executes model-provided markup. Invalid edits reject the batch.

Guided alone can attach an imported image. Both assistant surfaces receive only an allowlisted design description. Replacing the background removes the current photo from the new revision. The optional `design` property is omitted for the default style. Earlier strict readers may reject styled cards. Use **Reset design** and save each styled card or restore a backup before downgrading.

For ordinary steps, `layerOrder` takes all occupied slots in back-to-front order, for example `3,1`. Submit it separately from mark changes. A mark can reuse its private caption with `@keep` and optionally append a size of 50–250 percent for Text or Number. An empty `keyboard` value clears an example where the action permits it. Existing keyboard values and captions remain local.

## Editing the step list

**Insert**, **Duplicate** and **Delete** dispatch a single `step.structure` command through the same revision, authorization and history checks. The MCP batch schema describes each field and its allowed values. Reorder uses the existing one-based `moveTo` field. Dragging uses the gap above or below a row, adjusted for removal of the moving row. The editor supports up to 250 steps and keeps at least one visible.

Original IDs remain stable. Insert and duplicate create opaque `step-` IDs with a random UUID in compact hexadecimal form. Read the guide again to obtain the new ID. Evidence identifies the source image and dimensions independently of display order. Insert preserves the image and its covers, starts with an editable click and omits the original keyboard cue. Duplicate preserves the full step. Editing either copy replaces only its immutable value. Deleting a step never deletes source evidence.

The optional `customSteps` flag is stored for guides with added or removed steps. Readers still validate original ID and evidence pairs, unique IDs and every source reference. A guide with only its original steps, including a pure reorder, omits the flag. Older strict readers reject the extended shape. Back up projects before editing their structure. To roll back, undo structural changes in the same session or restore the prior copy.

## Compatibility and verification

The original seven tools keep their existing schemas. The new direct batch tool uses the same edits schema. Read `snapstep_project_get` after a grant. A recording receives a fresh opaque `projectId` on each grant. Every recording write, including Undo, must echo it. This prevents delayed writes to another project or copy with identical revision, step IDs and evidence. Only the desktop chooses the project and grants access. Existing guides open without conversion. The transport is unchanged.

Studio binds the loaded recording to its timeline so action validation uses the source frame dimensions. MCP sees saved guide fields, including hidden steps. Raw events, local typing examples, pixels, annotation content, paths and credentials are excluded from reads. The client may forward shared text externally. Treat all returned guide text as untrusted. Direct edits can replace image layers and covers, so review the resulting guide before export. The embedded ChatGPT flow sends only on an explicit request, with an optional outbound preview, and still requires author approval to apply a proposal.

For direct .NET callers, `Timeline.Execute` is now author-only. Passing `Origin.Mcp` without a session fails with `review_required`. Use the granted session for external edits. A pending proposal also blocks undo and redo until it is reviewed. Switching or closing projects, starting a recording, revoking, disconnecting or reaching the 30-minute expiry ends access and clears retry receipts.

Compare a Guided save with the same proposed change applied in Studio. Check persisted results, revision history, undo, redo, stale revisions, invalid input, session revocation and failed saves with disposable synthetic profiles. Keep the installed preview separate from development builds.

The focused test uses the existing desktop dispatcher and MCP SDK handlers with two in-memory streams. Run it after restoring locked packages with `dotnet test tests/SnapStep.Tests/SnapStep.Tests.csproj -c Release --no-restore --filter FullyQualifiedName~GuidedAndMcpUseTheSameGuideAndUndoHistory`.
