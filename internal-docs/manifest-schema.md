# Manifest Schema

## Current Schema

AI Model Hub uses a single JSON manifest stored inside each package that depends on AI model files.

Recommended location:

- `Packages/<package-id>/model-hub-manifest.json`

Manifest stays on `version: 1` and supports:

- whole-repo dependencies
- optional (opt-in) models: model-level `optional`
- required explicit-file dependencies
- package-authored optional exact file paths inside one repo dependency
- per-file conversion defaults for `.onnx` files (`files[].conversion`)

```json
{
  "version": 1,
  "models": [
    {
      "id": "hf-internal-testing/tiny-random-bert",
      "revision": "main"
    },
    {
      "id": "onnx-community/tiny-clip-test-ONNX",
      "revision": "main",
      "files": [
        {
          "path": "onnx/model.onnx",
          "optional": false
        }
      ]
    },
    {
      "id": "julienkay/sentis-MiDaS",
      "revision": "main",
      "files": [
        {
          "path": "onnx/midas_v21_small_256.onnx",
          "optional": true
        },
        {
          "path": "onnx/dpt_swin2_tiny_256.onnx",
          "optional": true
        }
      ]
    }
  ]
}
```

Field intent:

- `version`: manifest format version
- `id`: canonical HuggingFace model id, also used as repo snapshot identity and runtime lookup key
- `revision`: branch, tag, or commit to resolve from HuggingFace
- `optional`: model-level opt-in; default/omitted means `false`. See [Optional Models](#optional-models)
- `files`: optional list of exact repo-relative file objects. Omit or leave empty for whole-repository scope.
- `files[].path`: exact repo-relative file path selected by this dependency owner
- `files[].optional`: whether the path is project-selectable instead of always required; default/omitted means `false`
- `files[].label`: display name for model pickers; trimmed, empty means none. It does not change the selection or its hash
- `files[].conversion`: manifest-default conversion recipe for an `.onnx` file: `quantization` (`none`, `float16`, `uint8`; omitted means `none`) and `inputShapes` (input name to full dimension list, `-1` dynamic). At least one key; parsed into `ModelDependencyFileDefinition.Conversion`. It does not change the selection hash; the recipe hash covers it. See [per-file-conversion-recipes.md](per-file-conversion-recipes.md#package-default)

Editor manifest authoring reads with `ManifestParser` and writes with `ManifestWriter`, both Newtonsoft. `ModelDependencyDefinition.Revision` keeps the revision as written, empty when omitted; `EffectiveRevision` resolves it to `main`. So the editor shows and saves what the file says: an explicit `main` stays, an omitted revision stays omitted, and adding one model does not rewrite the others. The writer leaves out defaults (`revision` when empty, `optional: false`, empty labels, no `conversion`). `FileSelectionPopup` keeps `conversion` for files that stay selected. `ProjectManifestAsset` stores it as `Quantization` and `InputShapes` on the file entry

Canonical HuggingFace model id definition:

- exact upstream HuggingFace `repo_id` string, usually `owner/name`
- store it unchanged in manifests, metadata, and runtime registries
- only serialize or sanitize it when deriving local folder names or paths
- do not invent separate display ids, package-local aliases, or duplicate `repository` fields for same identity

Manifest meaning:

- one entry resolves one upstream repo revision to one concrete commit
- one entry owns one canonical repo id for one manifest owner
- duplicate `id` values inside one manifest are invalid
- unknown properties at root, model, file, or `conversion` level are invalid, a non-boolean `optional`, a non-string `label`, and `conversion` on a non-`.onnx` file are invalid; a silently ignored key can widen a file-selective entry into a whole-repo download. The legacy `optionalFiles` key gets an error with a migration hint
- optional model variants must not be modeled as duplicate manifest rows with same `id`
- one entry may depend on whole repo, on explicit always-required files, or on required files plus optional files inside that repo
- the extension decides each selected file's format: `.onnx` is converted, `.sentis` is used as downloaded; see [import-and-generated-assets.md](import-and-generated-assets.md)
- a whole-repository dependency on a repository with both formats is invalid, so AI Model Hub never picks a format
- selecting an `.onnx` file adds its external weight files (`ModelFiles.GetCompanionFiles`)

File selection uses exact repo-relative paths first. Pattern-based authoring can layer on later if needed, but manifest truth is still concrete file selection.

## Optional Models

Model-level `optional: true` declares a model that each project opts into. It belongs in package manifests: a
package such as diffusers offers several large models that should not download when a project opens.

Rules:

- `ModelDependencyDefinition.Optional` carries the flag; `ManifestModelDraft`, `ManifestWriter`,
  `ManifestModelEntry` (manifest editor), and `ProjectManifestAsset` round-trip it
- the project manifest is the record. `EditorManifestDiscovery.ApplyProjectManifestUse` gives a package's
  optional model `IsEnabled` when a project manifest (Project Settings or a `ProjectManifestAsset`) has an entry
  for its repository. `ProjectOptionalFileSelectionSource.WriteModel` adds an entry without revision or files, or
  removes it
- `optional` in a project manifest is a discovery issue, and the entry is dropped: a project uses what it lists
- `OptionalSelectionMigration` moves the choices that `ProjectSettings` stored before (`_enabledOptionalModels`,
  `_optionalFileSelections`) to the Project Settings manifest once, and sets `_optionalSelectionsMigrated`
- `DiscoveredModelDependency.IsEnabled` is false only for an optional model that is not enabled. Such a dependency
  selects no file (`SelectedFiles`, `GetSelectedRepoPaths` are empty); `GetSelectedRepoPathsWhenEnabled` gives the
  files enabling would select, for the download size
- status is `DependencyState.NotEnabled` / `DependencyReasonCode.NotEnabled`: not `NeedsAttention`, no startup
  prompt; sync skips it with `SyncSkipReason.NotEnabled` (`not_enabled`); `RevisionConflictDetector` ignores it
- `RuntimeRegistryBuilder` writes it to `RuntimeRegistry.notEnabledModels`, so `RuntimeModels.Find` throws an error
  that says how to add the model. In the Editor (not batch mode) the load prompt asks first
  (`RuntimeModels.EditorOfferFiles`, see [runtime-loading.md](runtime-loading.md#load-prompt)): the card writes a
  project entry without a revision that lists only the files the package does not require; the async `Hub` calls
  wait for the sync and retry
- enabling selects the model's required files; file-level `optional` keeps its meaning inside an enabled model
- disabling keeps the cache and the import records; status reads `NotEnabled` again before any import state

## Optional Files

Optional files solve cases like MiDaS where one upstream repo contains several interchangeable ONNX variants and package authors do not want to force every project to download or import all of them.

Rules:

- optional file paths use same exact-path normalization as required file paths
- a path appears once in `files`; its `optional` flag carries required vs optional intent
- required file rows (`optional: false`) remain always-required and are not controlled by user toggles
- the project manifest entry for the repository lists the optional files the project uses, for every package
  that declares them optional. `ProjectOptionalFileSelectionSource.WriteOptionalFiles` keeps the entry's other
  files
- files the entry lists that no package declares stay a dependency of the project. Without its own `revision`
  (`DiscoveredModelDependency.DeclaredRevision`), that dependency takes the revision of the first declaring
  package, so a package update that moves the revision makes no conflict

## Effective Selection

Manifest no longer tells whole truth by itself once optional file rows exist.

Effective owner selection is:

1. all `files` entries where `optional` is false
2. plus every optional file that a project manifest entry for the repository lists
3. or whole-repo inventory when `files` is omitted or empty

The project's use stays in project manifests, so installed package manifests can remain immutable.

Selection storage rule:

- package manifest declares available selected files and which selected files are optional
- `ProjectSettings` (`ProjectSettings/Doji.AI.ModelHubSettings.asset`) records enabled optional file paths per owner id and model id
- status, download, import, and runtime registry logic all reason over effective selection, not raw manifest text alone

If the effective selection is empty because every model file is optional and none is enabled, status is `SelectionRequired` (**Choose files**), not an error, and AI Model Hub downloads nothing. A selection without any `.onnx`, `.sentis` or `.gguf` file is `InvalidSelection`. A `.gguf` file (`ModelFiles.IsGguf`) selects a model, but AI Model Hub neither converts nor loads it: it is delivered as a data file, and the package reads it from its path. `ModelFiles.SelectsModel` is the rule for selections, optional files and labels; `ModelFiles.IsModelFile` stays the rule for runtime model files.

## Selection Boundary

Important constraint:

- manifest-owned file selection describes what one dependency owner requires from one repo
- it does not redefine the download cache identity
- it does not mean the cache index should only list selected files
- `files` is owner dependency scope, not cache inventory

Simple maintainer translation:

- manifest says what owner needs
- the download cache says what source files are already present locally
- selected-file dependency does not force AI Model Hub to pretend repo snapshot only contains selected files

## Reference Alignment

This schema matches upstream HuggingFace concepts:

- `hf_hub_download(...)` handles one file
- `snapshot_download(...)` handles whole-repo or filtered multi-file snapshots
- `snapshot_download(...)` supports `allow_patterns` and `ignore_patterns` for partial repo download
- it resolves requested revision to concrete commit, stores `refs/<revision> -> <commit>`, and downloads files into `snapshots/<commit>/...`
- when sibling listing is unreliable, it falls back from repo info to `list_repo_tree(...)` before filtering files

AI Model Hub keeps manifest identity close to upstream:

- `id` is repo id
- `revision` is resolution input
- `files` narrows dependency scope inside repo when needed, with `optional` carrying project-selectable exact repo paths
