# Repository Moves, Renames and Deletions

How AI Model Hub behaves when a Hugging Face repository changes its id or
disappears. Checked on 2026-12-01 against the code and the live Hub, after 23
tiny test repositories moved from `julienkay/tiny-*` to `doji-tech/tiny-*`
with `HfApi.move_repo`.

Summary: the design treats the manifest id as the identity of a model, like
`huggingface_hub` treats `repo_id`. A move is handled correctly but is, for
AI Model Hub, a new model: new cache folder, new download, new conversion,
and project settings that must follow the id by hand. The one real bug found
(ids that differ only in letter case escaped the one-revision rule) is fixed.

## What the Hub does

Checked with `curl` on a moved repository:

| Request with the old id | Answer |
|---|---|
| `/api/models/<old>/revision/<rev>` | `307` to `/api/models/<new>/revision/<rev>` |
| `/api/models/<old>/tree/<commit>` | `307` to the new id |
| `/<old>/resolve/<commit>/<file>` | `307` to `/<new>/resolve/...` |
| A missing revision on an existing repository | `404`, `X-Error-Code: RevisionNotFound` |
| A missing commit in a resolve URL | `404`, `X-Error-Code: EntryNotFound` |
| A repository that does not exist (API or resolve) | `401` |

The redirect lasts only until someone creates a new repository at the old id.

## 1. Old id still in a manifest

Current behavior:

- `UnityWebRequest` follows redirects (default limit 32); neither AI Model Hub
  nor `tools.doji.downloads` sets `redirectLimit`. Sync, the tree listing, the
  file downloads, the model card and player downloads all work through the
  redirect.
- The cache keys on the **requested** id. The revision API answers with the
  new id, but `HttpClient.GetRepositoryInventoryAsync` takes the Hub's
  spelling only when it differs in letter case
  ([HttpClient.cs:202](../tools.doji.model-hub/Editor/Cache/HttpClient.cs:202)).
  The old id stays in `models--julienkay--*`, as in `huggingface_hub`, which
  names the folder from the `repo_id` the caller passed.
- The index entry, import binding, shared import, converted store and runtime
  registry all use the requested id, so two ids never share a cache folder or a
  setup record through a redirect. Status reads the local cache only, so the
  redirect never shows there.

Risk: low. A project that keeps the old id keeps working while the redirect
lives. A player with `download` delivery has the old id in its registry and
depends on the redirect for its whole life
([RuntimeDownloader.cs:64](../tools.doji.model-hub/Runtime/Locator/RuntimeDownloader.cs:64)).
If the old id is taken again, its pinned commit is gone there (`404`), and the
player cannot download.

Recommendation: no code change. Package authors should switch manifests to
the new id when they release next. For models the author does not control,
`bundle` delivery protects shipped players from moves and deletions.

## 2. New id, same pinned revision

Current behavior: a new cache folder (`models--doji-tech--*`), so every file
downloads again; blobs are reused only inside one repository folder, like
upstream. The converted store is per repository folder
([ConvertedModelStore.cs:60](../tools.doji.model-hub/Runtime/Conversion/ConvertedModelStore.cs:60))
and shared imports are per repository
([ProjectPaths.cs:34](../tools.doji.model-hub/Editor/Import/ProjectPaths.cs:34)),
so ONNX files are converted again too.

Risk: none for correctness. Files of two ids never mix: folders, blobs, index
entries, locks, shared imports and converted models are all separate. The cost
is disk and time, the same as `huggingface_hub`.

Recommendation: accept it. Reusing blobs across repository folders by etag
would be a new feature; the cost of one re-download per move does not justify
it now.

## 3. Orphaned folders of the old id

Current behavior: nothing deletes them on its own, by design: the cache is
shared with other projects and Python, so no project can know that an id is
unused everywhere. They are visible:

- the cache disk usage window counts them as "Not used by this project"
  ([CacheTiles.cs:41](../tools.doji.model-hub/Editor/UI/CacheTiles.cs:41),
  [CacheDiskUsageWindow.cs:189](../tools.doji.model-hub/Editor/UI/CacheDiskUsageWindow.cs:189));
- Model Hub's cached model list shows them under "Not in this project"
  ([ModelHubWindow.CachedModels.cs:39](../tools.doji.model-hub/Editor/UI/ModelHubWindow.CachedModels.cs:39));
- both offer Remove from Cache, one model at a time, after a dialog.

Converted models of the old id stay in the converted store, and the old import
binding stays in `Library/Doji/ModelHub/imports/bindings`. Neither breaks
anything.

Risk: disk only.

Recommendation: no automatic cleanup. A "remove every model not in this
project" action would delete models that other projects use; leave it to the
per-model Remove from Cache.

## 4. Repository deleted, private, gated, or revision gone

Current behavior in the Editor: the revision lookup runs first and turns `401`,
`403` and `404` into one message
([HttpClient.cs:326](../tools.doji.model-hub/Editor/Cache/HttpClient.cs:326),
[HubAccess.cs:31](../tools.doji.model-hub/Runtime/Core/HubAccess.cs:31)):
"Hugging Face has no public model '<id>' at revision '<rev>'. Check the id and
revision." This is right for a deleted or private repository and for a deleted
branch or a commit lost to a force push. A gated repository passes the lookup;
its file download fails with "The model is gated or private"
([HubAccess.cs:20](../tools.doji.model-hub/Runtime/Core/HubAccess.cs:20)).

Files already in the cache stay `Ready`: status never asks the Hub, so a
pinned commit keeps working offline after its repository is gone.

Current behavior in players (`download` delivery): there is no revision lookup.
The resolve URL answers `401` for a gated, private or deleted repository and
`404` for a lost commit or file. `RuntimeDownloader` maps them to
`HubAccess.PinnedFileDenied` ("gated or private, or no model has this id on
Hugging Face any more") and `HubAccess.PinnedFileNotFound` ("no file ... at
commit ...; the commit is no longer on Hugging Face")
([HubAccess.cs](../tools.doji.model-hub/Runtime/Core/HubAccess.cs),
[RuntimeDownloader.cs](../tools.doji.model-hub/Runtime/Locator/RuntimeDownloader.cs)).
Before 2026-12-01, a deleted repository said only "gated or private", and a
lost commit gave the downloader's generic "Download of '<url>' failed". Covered
by `HubAccessTests.Runtime_GatedFile_SaysModelIsGatedOrPrivate` and
`Runtime_MissingCommit_SaysCommitIsGone`.

Risk: medium for shipped players with `download` delivery: they fail in the
field when the model leaves Hugging Face. The user manual says to bundle models
whose owners you do not control.

## 5. Owner renames and case-only renames

Owner rename: the Hub redirects every repository of the old owner, so it is
case 1 for each model.

Case-only rename (`owner/model` to `owner/Model`): Hub ids ignore case.
`CachePaths.ResolveRepositoryFolderName` reuses an existing folder whose name
differs only in case
([CachePaths.cs:276](../tools.doji.model-hub/Runtime/Cache/CachePaths.cs:276)),
so both spellings share one cache folder on every file system, and the player
registry matches ids without case
([RuntimeRegistry.cs:308](../tools.doji.model-hub/Runtime/Locator/RuntimeRegistry.cs:308)).

Bug, fixed: the one-revision rule compared ids with letter case
([StatusModels.cs:283](../tools.doji.model-hub/Editor/Status/StatusModels.cs:283)).
Two packages that spell one repository differently and pin different revisions
both became `Ready`. They then shared one cache folder, and the build gave both
the same StreamingAssets path on a case-insensitive file system, so one player
entry could load the other revision's file. The rule now groups ids without
case; covered by
`StatusServiceTests.BuildStatusReport_ReturnsFailedWhenIdsThatDifferOnlyInCaseRequestDifferentRevisions`.

Rules for letter case of ids, after this review:

- Ignore case wherever an id selects state that both spellings share: the
  cache folder, the one-revision rule, model loads (player registry and the
  Editor's not-set-up message, `EditorRuntimeCatalog.DescribeDeclared`),
  delivery and conversion overrides in Project Settings, and manifest
  conversion defaults (`ProjectModelRecipeSource.GetManifestDefault`). The last
  three matched with case before, so a respelled manifest lost its conversion
  settings, and a load in other case got "add a manifest entry" instead of
  "sync it". Covered by `MissingModelMessageTests`,
  `ProjectImportServiceTests.ProjectSettings_ConversionOverride_IgnoresLetterCaseOfTheId`
  and `ProjectModelRecipeSource_ManifestDefaultIgnoresLetterCaseOfTheId`.
- Keep case where an id is shown or typed: Model Hub lists each spelling as
  its own row, and the `model_hub_*` commands refuse a `--repo` in other case
  with "Did you mean '<id>'?" (`ModelHubAutomationTests.GetStatus_RefusesUnknownRepository`),
  so output always names the manifest's spelling.

## 6. Places that assume an id never changes

Every per-model record uses the manifest id as its key. None follows a
redirect, so after a manifest switches to a new id each of these must follow by
hand, or it silently stops applying:

| Record | Where | After an id change |
|---|---|---|
| Delivery and conversion overrides | `ProjectSettings/Packages/tools.doji.model-hub` (`ProjectSettings.cs`) | Old entries stay and no longer apply; the new id uses defaults |
| Enabled optional models and files | project manifest entries (`EditorManifestDiscovery.cs:143`) | Must be enabled again for the new id |
| Import bindings and shared imports | `Library/Doji/ModelHub/imports` (`ProjectPaths.cs`) | Old ones stay unused; the new id is set up again |
| Code that loads models | `Hub.LoadModelAsync("<id>", ...)` in packages and projects | Must use the new id; a lookup by the old id finds no manifest entry |
| Serialized references | `HubModelReference._repoId` in scenes and assets (`HubModelReference.cs:22`) | Must be updated; they do not follow the manifest |
| Player registry | `StreamingAssets` registry and bundled paths (`Hub.cs:348`) | Rebuilt from the manifest at the next build |
| Cache and converted store | shared cache, data root | Covered in sections 2 and 3 |

Risk: medium for package authors. A move changes the manifest, the code
strings, serialized references and any project overrides together, and nothing
reports a reference or override that still names the old id.

Recommendation: no new feature now. Treat a move like any other id change in a
package release: change the manifest, every `LoadModelAsync` id and every
serialized reference in one commit, and say in the changelog that project
overrides for the model must be set again.

## Related fix: pinned commits without a ref

Found during this review, not caused by moves. `huggingface_hub` writes no
`refs/<commit>` file for a commit-hash revision. Status and the import read
only the ref, so a snapshot that Python downloaded at a pinned commit showed
as "Not downloaded". `CachePaths.GetCachedCommit` now falls back to
`snapshots/<commit>` for a full commit hash, like `try_to_load_from_cache`.
The Editor sync still writes `refs/<commit>` on purpose; see
[download-and-cache.md](download-and-cache.md).
