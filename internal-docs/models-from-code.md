# Models the code asks for (proposal)

Status: built in Model Hub. [What was deleted and what was added](#what-was-deleted-and-what-was-added) lists what
was built differently. [runtime-loading.md](runtime-loading.md#load-prompt) describes the load prompt as built. The
diffusers changes in [Diffusers, the hardest consumer](#diffusers-the-hardest-consumer) are not built yet. When they
ship, move what stays true into the other documents and delete this one.

A developer pastes a loading snippet, for example from a package README:

```csharp
var pipe = Flux3KleinPipeline.FromSingleFile("AtomicChat/FLUX-3-Image-Klein-GGUF",
    "FLUX-3-Image-Klein-Q8_0.gguf", "text_encoders/Qwen3-VL-4B-Instruct-Q8_0.gguf", "vae/ae.safetensors");
```

No manifest lists the repository. Today the load fails with an error, and the developer must find the Model Hub
window, add the repository, and choose the files by hand. This document proposes how Model Hub handles every state
of such a load, and removes the separate "enabled" state of optional models and files.

## Principles

- **The code's request is the user's intent.** A load of a model that the project does not use yet is not a
  mistake to report. It is a request to add the model, and Model Hub makes that one click.
- **A model loads only when the project uses it and the files are here.** No load works in the Editor and then fails
  in a build. A model in the cache but in no manifest does not load until the project adds it.
- **Nothing large downloads without a click.** The prompt shows the files and the download size first.
- **The manifests are the only record of what a project uses.** There is no second, hidden selection state.
- **A project uses one set of files per repository.** Who listed a file does not change whether code can load it.

## States of a load

A load depends on three things: whether a manifest lists the files for this project, whether the files are here
(set up in the Editor, bundled, or downloaded on the device), and where the code runs.

| Listed for the project | Files here | Editor | Batch mode, CI | Player |
|---|---|---|---|---|
| yes | yes | loads | loads | loads |
| yes | no | **prompt** (below), with **Download** | error that names `model_hub_sync` | `Download` delivery: async downloads, then loads; sync: error that names the async API |
| no | any | **prompt**, with **Add** | error that names the manifest entry to add | error with the manifest entry to add |
| (a file or folder path) | yes / no | loads / `FileNotFoundException` | same | same |

"Listed for the project" means: a required file of a package manifest, or a file of the project manifest. An
optional file of a package manifest is not listed until the project manifest lists it (see below).

In the Editor, an async call waits for the prompt and the sync, then loads. A sync call never waits: it opens the
prompt and fails at once with "AI Model Hub asks to add (or download) `<repo>`. Load again when it is done, or use
the async API." So no sync call blocks the Editor on the network or on a download.

What changes against today:

- Row 2, Editor: today the Editor catalog (`RuntimeRegistryBuilder.Build(forEditor: true)`) leaves out models that
  are not `Ready`, so the load fails with "has no model ... Add it to a manifest", which is wrong for a listed model.
  The prompt replaces that error. The Editor never downloads inside a load without a click: a developer who chose
  **Later** in the startup prompt must not get gigabytes from a load.
- Row 2, batch mode: no download inside a load. CI runs `model_hub_sync` first, as today.
- Row 3, player: this can still happen when the id comes from data or user input, or when a code path never ran in
  the Editor. The error is the same as in batch mode.
- Sync calls: today `OptionalModelPrompt` shows a modal window inside the sync call. With the rule above the window
  is never modal.

## The prompt

There is one load prompt. It is today's `OptionalModelPrompt` made general, not a second mechanism:

- The Editor hook `RuntimeModels.EditorOfferEnableModel(packageId, repoId)` becomes
  `EditorOfferFiles(requests)`. `RuntimeModels.Find`, `FindAsync`, `FindDataFile`, `FindDataFileAsync` and
  `Hub.EnsureAvailableAsync` (below) call it for rows 2 and 3, where they call the old hook for a not-enabled model
  today. The hook returns false in batch mode, as today.
- `AutoPromptWindow.ShowOptionalModel` becomes the card for any repository, in the window of the startup prompt,
  never the Console. Several repositories show as several cards with one primary button, as the startup prompt does.
- `EditorWaitForSync` stays: the async calls wait for the sync and find the files again.

One card per repository:

> **AtomicChat/FLUX-3-Image-Klein-GGUF is not used by this project yet.**
> 3 files, 10.6 GB to download: FLUX-3-Image-Klein-Q8_0.gguf, text_encoders/Qwen3-VL-4B-Instruct-Q8_0.gguf,
> vae/ae.safetensors
> **[Add to project and download]** **[Open in AI Model Hub]** **[Cancel]**

- **Add** writes the missing files to the project manifest
  (`ProjectSettingsModelManifestStore`, merging into an existing entry) and starts the sync. Files already in the
  cache add without a download, and the button says **Add to project**. For a listed model whose files are missing,
  the card says "not downloaded yet" and the button is today's **Download** / **Convert** label.
- The card pre-selects exactly the files the code asked for, never the whole repository. A request without files,
  for example `Hub.FromPretrained(repoId)` of an unlisted repository, shows the card with **Choose files…**
  (`FileSelectionPopup`), nothing checked, and **Add** disabled until a file is checked.
- When the load names a package that is a local, writable package, the card offers that package as the target, as
  `AddCachedModelPopup` already does. A read-only package (registry, git, tarball) is never a target: the entry
  goes to the project manifest.
- The revision: see [Revisions](#revisions).
- **Cancel** fails the load with the batch-mode error. The prompt does not ask again for that repository in this
  Editor session (`SessionState`), so a load in `Update` does not reopen it every frame.
- The size and file list come from the Hub API while the window is open. A repository that does not exist, a
  missing file, a gated model without a token, or no network shows the reason on the card with only **Cancel**.
- The card never writes a selection that the manifest rejects. Today a selection whose only file is a
  `.safetensors` file is `InvalidSelection` (`ModelFiles.SelectsModel` knows `.onnx`, `.sentis` and `.gguf`). Add
  `.safetensors` to `SelectsModel` now that packages read it through `GetFilePathAsync`.

### One request for a whole load

A loader that reads one file needs nothing new: the lookup of that file asks. A loader that reads several files, or
files of several repositories, must name them before the first one loads. Otherwise the developer gets one prompt per
file, and in an async call each prompt waits for the download before the next one opens.

So `Hub.EnsureAvailableAsync`, which today makes the files of one listed model available for loading screens, takes
the whole set: `Hub.EnsureAvailableAsync(params HubRequest[] requests)`, and `Hub.EnsureAvailable` for sync calls.
It shows one prompt for every repository and file that is not here, waits for the sync, and returns. In a player it
downloads the `Download` files, as today. The loader then loads its files as it does now.

A `HubRequest` names a repository and its files in one of two ways:

- `HubRequest.Files(repoId, params string[] repoPaths)`: the loader knows the files.
- `HubRequest.Select(repoId, select)`: the loader learns its files from the repository, for example from
  `model_index.json`. In the Editor, when the project does not list the repository, Model Hub calls
  `select(preview)` before it shows the card. `preview.Files` is the repository's file list (Hub API, or the cached
  snapshot offline), and `preview.ReadTextAsync(path)` reads a small text file into the cache without adding
  anything to the project. `select` returns the files. When the project lists the repository, and in players and
  batch mode, Model Hub does not call `select`: the files are what the manifests list, and a missing file asks
  through its own lookup.

This is the order that diffusers' Python `from_pretrained` uses: it downloads `model_index.json` alone, then builds
`allow_patterns` from it and downloads only those files with `snapshot_download`.

It replaces the first version's `Hub.FromPretrained(repoId, repoPaths)` overload: one call covers one repository,
several repositories, and a file set that a config decides.

## Diffusers, the hardest consumer

tools.doji.diffusers loads in three ways. `ModelRepository` wraps `Hub.FromPretrained(modelId)`, a
`PretrainedRepository`, and pipelines read through `Has`, `ReadTextAsync`, `LoadModelAsync`, `OpenModelAsync` and
`GetFilePathAsync`. Every call has a sync form (`SyncTask.Run` over the async code with sync repository calls).

**1. A whole pipeline repository: `StableDiffusionPipeline.FromPretrainedAsync("julienkay/sd-turbo")`.**
The pipeline reads `model_index.json`, which decides the class and its parts, then `scheduler/scheduler_config.json`
and the `tokenizer/` files (SDXL also `tokenizer_2/` and `text_encoder_2/`), then for each part
`{part}/model.sentis` if the project has it, else `{part}/model.onnx`. `vae_encoder` loads only for img2img, and
`safety_checker` is never read. The repository also holds PyTorch weights and both formats.

- Listed: no change. No `select` call, no prompt.
- Not listed, Editor: `ModelRepository.OpenAsync` calls
  `Hub.EnsureAvailableAsync(HubRequest.Select(modelId, preview => PipelineFiles.SelectAsync(preview, img2img, passedParts)))`.
  `PipelineFiles.SelectAsync` is a diffusers function, built from the rules that `LoadAsync` and
  `ModelRepository.GetModelPath` apply today: it reads `model_index.json`, takes the parts of that class, the
  `.sentis` file of a part when the repository has one, else the `.onnx` file (Model Hub adds its external weights),
  and the config and tokenizer files. One card shows the total, for example "12 files, 2.1 GB". Add writes those
  files, the sync runs, and the load continues.
- The same repository, later loaded for img2img: the project lists it, so there is no `select` call. The
  `vae_encoder/model.onnx` lookup misses and asks for that one file.

**2. Parts from other repositories:**

```csharp
Flux2KleinPipeline.FromPretrained("julienkay/FLUX.2-klein-4B-sentis-uint8",
    transformer: Flux2Transformer.FromSingleFile("unsloth/FLUX.2-klein-4B-GGUF", "flux-2-klein-4b-Q8_0.gguf"),
    textEncoder: TextEncoder.FromSingleFile("unsloth/Qwen3-4B-GGUF", "Qwen3-4B-Q8_0.gguf"));
```

C# loads the arguments first, so the two parts ask before the pipeline runs: one card for each GGUF repository,
then a card for the base repository. The base repository's `select` gets the passed parts and leaves out the
`transformer/` and `text_encoder/` files, so they never download. This works without a change, with three prompts.

Decided 2026-11-28: diffusers also accepts a part as a repository and file instead of a loaded model, for example
`transformer: PartFile.Of("unsloth/FLUX.2-klein-4B-GGUF", "flux-2-klein-4b-Q8_0.gguf")`. The pipeline then sends
all three requests in one `EnsureAvailableAsync` call: one prompt, one download wait. Loaded parts stay accepted,
with one prompt per repository. Model Hub needs nothing more for this; the work is in diffusers.

**3. Several single files of one repository: `Flux3KleinPipeline.FromSingleFile(...)`.** The pipeline knows its
files: `HubRequest.Files("AtomicChat/FLUX-3-Image-Klein-GGUF", transformer, textEncoder, vae)`. One card with the
three files. The other quantizations (BF16, AD-Q4_K, AD-Q5_K, other text encoders) are not in the request, so they
never download. The GGUF and `.safetensors` files are data files that diffusers reads through `GetFilePathAsync`.

**4. Sync calls.** `FromPretrained` and `FromSingleFile` open the same card and fail at once, as in
[States of a load](#states-of-a-load). The developer clicks Add and runs the code again after the download. `select`
needs the network, so the sync form calls it after it opens the window, not in the sync call itself.

**5. A local folder: `FromPretrained("D:/models/sd-turbo")`, as diffusers' `from_pretrained(local_dir)`.** Today
`ModelRepository` takes only hub ids. `Hub.FromPretrained(path)` returns a `PretrainedRepository` over that folder
when the path is a folder that exists, or any rooted path. Its `Files`, `HasFile`, `ReadTextAsync`, `LoadModelAsync`,
`OpenModelAsync` and `GetFilePathAsync` work on the folder, ONNX converts on load as `Hub.LoadModelFromFile` does, and
Model Hub is not involved otherwise: no manifest, no prompt, no bundling. So every package that reads a
`PretrainedRepository` gets local folders for free.

**6. Players and CI.** The project lists the files, because the prompt wrote them in the Editor. Players load or
download them by delivery. Batch mode fails with the manifest entry to add.

What diffusers changes: `ModelRepository.Open` and `OpenAsync` send a request (`Select` for `FromPretrained`, `Files`
for `FromSingleFile`), `PipelineFiles.SelectAsync`, and part files (`PartFile.Of`) for case 2. The rules of
`PipelineFiles.SelectAsync` and of `LoadAsync` must stay the same; a test that loads each tiny pipeline from the
files `SelectAsync` returns, and from no others, keeps them the same.

## Remove "enabled"

Today a package manifest marks a model (`optional: true`) or a file (`files[].optional`) as optional. The project
turns it on in Model Hub, and `ProjectSettings/Doji.AI.ModelHubSettings.asset` stores the choice per owner and model
(`_enabledOptionalModels`, `_optionalFileSelections`). So the project's model list lives in two places: the project
manifest and that asset.

Proposal: **"optional" stays, "enabled" goes.**

- In a package manifest, `optional` keeps its meaning for the package developer: the package supports this model or
  file, but does not need it. The developer still chooses, in the package manifest UI, which files of a repository
  the package requires and which it supports.
- A project uses an optional model or file when the **project manifest** lists it. That is the whole rule. The
  window, the Inspector picker, the startup prompt, the load prompt and the CLI all write the project manifest.
- Model Hub shows unused optional models and files as **available from `<package>`**, with their size and license,
  and **Add** / **Remove** (Remove keeps the cache).
- The startup prompt keeps its unchecked **Optional models** list below the required work. Checking one adds it.
- The Inspector picker (`HubModelReferenceDrawer`) keeps listing every file the package declares. An unused optional
  file keeps its **Download** action, which now adds the file to the project manifest.
- `optional` is valid only in package manifests. A project manifest lists what the project uses (see
  [Decisions](#decisions) for the diffusers companion project, which has optional entries in its
  project manifest today).

### Lookup by repository

Built differently from the first draft, which merged the runtime registry by repository. Discovery
(`EditorManifestDiscovery.ApplyProjectManifestUse`) attributes a project manifest entry to the packages that
declare its repository: each package's dependency gets the optional model and the optional files the entry lists.
So `RuntimeRegistry.TryFind(packageId, ...)` finds them as before, and the package id filter stays. Files the entry
lists that no package declares stay a dependency of the project.

### Revisions

Users do not choose revisions. Tools write them. The field stays in the schema only so that a model does not change
under a project.

- **Tools pin a commit.** The package manifest UI, the load prompt and **Add to Project…** write the commit a model
  resolves to when it is added (the cached ref offline, as `AddCachedModelPopup` does). Nobody types a revision.
- **A project entry for a repository that a package declares has no revision. It follows the package.** If it
  pinned its own commit, the next package update that moves the commit would make a revision conflict, and the
  conflict blocks the package's required files too. `RevisionConflictDetector` treats such an entry as agreeing
  with the packages.
- **A hand-written entry without a revision means `main`,** as today. Branch and tag names stay valid for package
  developers who test against their own repositories.
- **The UI shows no revisions.** The `revision` key stays in the JSON and in CLI output, for tools and for package
  developers who edit the file. The Editor drops:
  - the **Revision** field of `AddCachedModelPopup` and of the manifest editor (`ManifestEditorElement`); validation
    of a hand-written revision stays, as a manifest error
  - the **Revision** row of the Model Hub details (`ModelHubWindow.Details`)
  - the **Revisions** rows of the Model Cache and Disk Usage cards, which say "2 versions in the cache" instead
- **A conflict says "versions".** Two packages that pin different commits of one repository stay a conflict, with
  the actions of today. The text says "tools.doji.a and tools.doji.b need different versions of `<model>`". Commit
  ids appear only in the copied conflict details.
- **Update is a button, not an edit.** When `main` has moved past the pinned commit, Model Hub and the manifest
  editor show "A newer version of this model is on Hugging Face" and **Update**, which writes the new commit to the
  manifest that pins it (never a read-only package) and starts the sync. No commit ids show. The check resolves `main`
  once per model and session when its details open, like the file list request. Not built today.
- The four best-practice pages do not mention revisions.

Dropping revisions altogether (always `main`) is not chosen: a model author's push to `main` would change or break
every package that uses the model, and two machines that download a month apart would build different players.

### The word "optional"

The manifest key stays `optional`, and the UI keeps saying **available**. Cargo uses `optional = true` for the same
meaning (off until the consumer turns it on), the key ships today, and "advertised" does not say that nothing
downloads until the project adds it.

### What was deleted and what was added

Deleted:

- the `ProjectSettings` accessors of `_enabledOptionalModels` and `_optionalFileSelections`. The fields stay,
  read once by `OptionalSelectionMigration`
- `EditorManifestDiscovery.ApplyProjectOptionalSelections`
- `model_hub_set_model`, `model_hub_set_file --enabled`, `ModelHubBatch.SetModel` and its `-modelHubOwner`
- the optional-file selections isolation in the test scope

Kept, against the first draft:

- `DiscoveredModelDependency.IsEnabled`, `DependencyState.NotEnabled`, `SyncSkipReason.NotEnabled`
  (`not_enabled`) and `RuntimeRegistry.notEnabledModels`: discovery sets them from the project manifest, and the
  load error still needs them
- `DependencyState.SelectionRequired` and **Choose Files**: a package entry whose files are all optional still
  asks the project to pick one
- `IProjectOptionalFileSelectionSource` and its extensions, now writing the project manifest
  (`ProjectOptionalFileSelectionSource.WriteModel`, `WriteOptionalFiles`)

Added:

- `EditorManifestDiscovery.ApplyProjectManifestUse`, `DiscoveredModelDependency.DeclaredRevision`, the revision
  rule, and the issue for `optional` in a project manifest
- `model_hub_add --repo <id> [--path <path>]`, `model_hub_remove`, `ModelHubBatch.Add` and `Remove`
- `OptionalSelectionMigration`
- the load prompt for row 2 and row 3 (`RuntimeModels.EditorOfferFiles`, `LoadPrompt`, `LoadPromptWindow`),
  `HubRequest`, `Hub.EnsureAvailableAsync(params HubRequest[])` and `Hub.EnsureAvailable`,
  `ProjectSettingsModelManifestStore.TryAddFiles`, `BackgroundSyncManager.StartForRepositories`
- `Hub.FromPretrained(path)`, **Check for Updates…**, revision fields leaving the UI
- a local package as the target of a card (`HubRequest.PackageId`, `Card.Package`,
  `LocalPackageManifestStore.TryAddFiles`), offered only when the package's own code loads files its manifest does
  not declare
- a lookup with a package id falls back to the project manifests' entries (`RuntimeRegistry.IsProjectOwner`), so the
  files a card writes to the project manifest load for package code too
- the cached snapshot as the preview when Hugging Face does not answer (`LoadPrompt.TryLoadFromCacheAsync`)
- deleted: `RuntimeModels.EditorOfferEnableModel`, `OptionalModelPrompt` and the modal
  `AutoPromptWindow.ShowOptionalModel`; an optional model the project does not use asks through the load prompt
- built differently: the load prompt has its own utility window with the styles of the startup prompt, not a card in
  the startup prompt window

**What is lost:** the per-owner choice, where two packages that declare one repository can turn on different files.
This is acceptable. The cache and the build bundle each file once already, a load without a package id already
ignores the owner, and no case needs a file to be loadable by one package but not by another. The only visible
effect: package B's picker shows a file B declares as optional as used once the project added it for package A.

`ModelHubSettings.asset` keeps what is a project setting, not a model list: delivery per model and conversion
overrides.

### Requirements that stay

Optional models exist so that a consumer does not download gigabytes for variants it does not use, for example the
ONNX variants of `julienkay/sentis-MiDaS` (one required file, eleven optional ones) or the large models of the
diffusers companion project. The change moves where the consumer's choice is stored. These behaviors must not
change. Write the missing tests against today's code first, so they pass before and after the refactor.

| Rule | Tests today | Missing |
|---|---|---|
| 1. An unused optional model or file is never downloaded, converted, or bundled, and needs no action. Opening the project, the startup prompt, **Sync all**, and `model_hub_sync` skip it | `SyncAsync_SkipsOptionalModelThatIsNotEnabled`, `SyncPlan_SkipsNotEnabledModelWithoutError`, `Status_NotEnabled_IsNeutral`, `BuildStatusReport_ReturnsSelectionRequiredWhenAllOnnxFilesAreOptionalAndNoneAreEnabled`, `ShouldPrompt_ReturnsFalseWhenOnlyOptionalSelectionIsRequired`, `ImportAsync_FollowsTheSelection` | a MiDaS-shaped manifest (one required, several optional files): the sync downloads and converts only the required file |
| 2. The startup prompt opens only for required work, and lists optional models unchecked | `BuildViewModel_ListsOptionalModelsAndCountsCheckedOnes`, `BuildViewModel_ListsNoOptionalModelsWithoutRequiredWork`, `BuildViewModel_IgnoresSelectionRequiredStatusesForStartupPrompt` | the size on the primary button leaves out unused optional files of a model with required files |
| 3. Model Hub and the Inspector picker list unused optional models and files with their size before anything downloads | `GetStatus_NamesTheNextStep` (`NotTurnedOn`), `Build_ListsModelFilesWithTheirState`, `PendingDownloadSize_SkipsCompleteBlobsWithoutSnapshotLinks` | the Model Hub item of a not-used optional model or file has a size and no download |
| 4. **Add** downloads only what it adds. **Remove** stops using it and keeps the cache and conversions | `SyncPlan_IncludesModelOnceEnabled`, `OptionalFileSelection_SetEnabled_KeepsOtherFiles` | Remove keeps the cache and the converted store |
| 5. A build includes only the files the project uses | none | `RuntimeRegistryBuilder` with an unused optional file and an unused optional model: neither is bundled or listed |
| 6. Required files of a package need no action from the consumer | the startup prompt and sync tests | none |
| 7. A file the project uses loads for every package that declares the repository | none (new rule) | lookup with and without a package id finds a file that only the project manifest lists |

### Migration

Built: `OptionalSelectionMigration` runs once per project (`_optionalSelectionsMigrated`). It writes each enabled
optional model and file to the Project Settings manifest, without a revision, and clears the old fields. It logs one
line per model. A project manifest entry with `optional: true` that was enabled loses the flag. One that was not
enabled is removed, with a log line that names it. Test: `Migration_MovesTheOldChoicesToTheProjectManifest`.

## Model strings

The first version of this proposal replaced `owner/name:path` with `owner/name/path` for every loader. Keep today's
`HubModelLoader` rule instead (a file path, empty for the default, `owner/name:path` for another repository,
anything else a path in the default repository):

- The snippet that motivates this proposal passes the repository and the files as separate arguments. It needs no
  string format.
- `owner/name/path` is ambiguous with the main form of `PretrainedModel`, a bare path in the default repository:
  `onnx/dpt_swin2_tiny_256.onnx` would read as the repository `onnx/dpt_swin2_tiny_256.onnx`, and
  `onnx/sub/model.onnx` as the file `model.onnx` of `onnx/sub`. For an unlisted repository no lookup can tell them
  apart.
- With the prompt, a mistyped relative path such as `Assets/Models/depth.onnx` would become a Hub request for
  `Assets/Models`. "A path that exists" depends on the working directory, which differs between the Editor and a
  player.

Rules that do hold for every loader: a file or folder that exists, or any rooted path, is the user's own and Model
Hub is not involved (no manifest, no prompt, no bundling). `Hub.FromPretrained` accepts such a folder, so pipeline
loaders get `from_pretrained(local_dir)` (see [Diffusers](#diffusers-the-hardest-consumer), case 5). A repository is
`owner/name`. Files of a repository are separate arguments. The transformers sample's own `owner/name/file.gguf` strings are a sample convention; change them to a
repository and a file field when that sample changes.

## Not chosen

- **Load unlisted models that are in the cache.** It would work in the Editor and fail in the build.
- **Find model ids in the compiled code.** Ids come from variables, constants, and user input, so a scan misses some
  and finds false ones, and becomes a second source of truth. The first load is exact.
- **Clickable links in the Console.** Messages scroll away and the Console is not where Unity users act. The prompt
  window is.
- **Download on first load without asking.** A pasted id can mean gigabytes. This also holds for a listed model
  whose files are missing in the Editor.
- **A request that grows as the loader reads.** Each missing file asks on its own: up to a dozen prompts for one
  pipeline, each waiting for the previous download.
- **Two visible prompts for a pipeline** (first `model_index.json`, then the parts). The first prompt asks about 1 KB
  and says nothing about the gigabytes that follow. `select` reads the config without a prompt instead.
- **A default file set per pipeline type in the package manifest.** A manifest cannot list files for repositories
  it does not know, and the set depends on the repository's formats and on the passed parts.
- **Pre-select the whole repository.** Pipeline repositories hold PyTorch weights and both formats.

## Documentation (best practices, one page per user)

Explain the recommended way, not the states above.

1. **Use a model in your project:** paste the loading code, press Play, choose **Add to project**, commit the
   project manifest. Use the async API in players. Choose per model whether builds bundle or download it.
2. **Use a package that brings models:** required models come with the startup prompt. The package's optional models
   appear in Model Hub as available, and the prompt asks when your code first uses one. Commit the project manifest.
3. **Ship models with your package:** declare required and optional files in the package manifest UI and pin the
   revision. A loader that reads one file needs nothing more. A loader that reads several files or repositories
   calls `Hub.EnsureAvailableAsync` once with all of them; when a config file decides the files, it gives a
   `HubRequest.Select` that reads the config. Give every async loader a sync form that fails fast, and let CI fail on
   unlisted models.
4. **Load your own files:** pass a file or folder path. Model Hub is not involved.

## Review

Review of the first version against the code, 2026-11-28. The sections above include these changes.

- **Remove "enabled": keep.** It is simpler end to end, but the first version missed three things: the runtime
  lookup filters by package, so a project-listed optional file would not load from package code (now
  [Lookup by repository](#lookup-by-repository)); a project entry with its own revision turns every package revision
  update into a conflict that blocks the package's required files (now [Revisions](#revisions), decided, not open);
  and project manifests have `optional` entries today (diffusers companion).
- **"Requirements that stay" 2 and the picker** were narrower than today: the startup prompt lists optional models
  unchecked, and the Inspector picker lists unused optional files with **Download**. Both stay. Today an optional
  file of an enabled model never prompts on load; with this proposal it does, through row 3.
- **States table:** the Editor does not download a listed, missing model in a load today (the Editor catalog leaves
  it out and the error says to add it to a manifest). The table now asks instead of downloading, in the Editor and
  in batch mode.
- **The prompt: keep, as one mechanism.** It generalizes the existing hook and window. "All files in one call" did
  not fit pipelines, whose files a config decides, or loads across repositories. `Hub.EnsureAvailableAsync` with
  `HubRequest.Files` / `Select` covers both (see [Diffusers](#diffusers-the-hardest-consumer)). Sync calls never
  wait and never show a modal window.
- **One string per model: drop.** See [Model strings](#model-strings). A local folder for `FromPretrained` is added.

## Decisions

1. **Optional entries in project manifests:** decided 2026-11-28. The six optional models of the diffusers companion
   project's manifest move to the diffusers package manifest as optional, with the refactor. Every consumer of
   diffusers then sees them as available, like the MiDaS variants. Making them required was rejected: the startup
   prompt's one button would download all of them, every player build would fail until they are downloaded
   ("AI Model Hub cannot build these models", `ModelHubBuildProcessor`), and `model_hub_sync` in CI would download
   them.
2. **Revisions:** decided 2026-11-28: tools write them, the UI hides them, a project entry for a package's
   repository follows the package, and an **Update** button without commit ids is in scope (see
   [Revisions](#revisions)).
3. **Model strings:** decided 2026-11-28: keep `owner/name:path`.
4. **Parts from other repositories in diffusers:** decided 2026-11-28: diffusers adds part files (`PartFile.Of`),
   so one load sends one request (see [Diffusers](#diffusers-the-hardest-consumer), case 2).
