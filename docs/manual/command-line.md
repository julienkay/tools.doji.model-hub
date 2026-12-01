# Command Line and CI

AI Model Hub adds commands to the [Unity CLI](https://docs.unity3d.com/Packages/com.unity.pipeline@0.8/manual/index.html) when the project has the `com.unity.pipeline` package. Scripts, CI jobs, and coding agents use them to see which models a project needs, to download and set them up, and to add optional models and files, without the Model Hub window.

The commands do what the Model Hub buttons do. They never open a dialog: each command answers in under a second, a download runs in the background, and a step that needs a person's decision is refused with a message that names the argument to pass. Without `com.unity.pipeline`, the commands are not compiled and the rest of AI Model Hub works as before.

## Commands

| Command | Does |
|---|---|
| `model_hub_status [--repo <id>]` | Lists every model the project's manifests declare: the owner package, the model id, the requested revision, the commit it resolved to, the state and its reason, and each file with whether it is optional, used by the project, downloaded, and set up. Reads local state only. |
| `model_hub_sync [--repo <id>] [--mode full\|download] [--wait true]` | Starts a background download and setup of the models that need it, and returns at once. `full` (the default) downloads and converts; `download` downloads and converts nothing. A model with no ONNX file to convert, or whose conversions exist, is then ready to load. |
| `model_hub_sync_status` | Says whether a sync runs, shows its progress (the model, the current file, bytes downloaded), and the result of the last sync for each model. |
| `model_hub_add --repo <id> [--path <path>]` | Adds an optional model of a package to the project manifest, like **Add** in the Model Hub window. With `--path`, adds one optional file, like the **Files** tab. It does not start a download: run `model_hub_sync` afterwards. |
| `model_hub_remove --repo <id> [--path <path>]` | Removes an optional model or file from the project manifest. Downloaded files stay in the cache. |
| `model_hub_set_file --repo <id> --path <path> --quantization none\|float16\|uint8` | Sets the quantization of an ONNX file, like the **Files** tab. It does not start a download: run `model_hub_sync` afterwards. |
| `model_hub_cache_info` | Shows the download cache and the folder of converted models in use, what set each (`editor_setting`, `HF_HUB_CACHE`, `HF_HOME`, `DOJI_MODEL_HUB_DATA_ROOT`, or `default`), the free space on their drives, and environment variables that changed after Unity started. |
| `model_hub_cancel` | Cancels the running sync. Files that finished downloading stay in the cache. |
| `model_hub_remove_cache --repo <id> --confirm true [--converted true]` | Deletes one model from the cache on this machine, with all its versions, like **Remove from Cache** in the Disk Usage window. The model does not need to be declared by the project. Converted models stay usable. With `--converted true`, the model's converted Sentis files are deleted too, so the next sync downloads and converts from scratch. |

`--repo` takes the Hugging Face model id exactly as the manifest writes it, for example `owner/model`. Ids are case-sensitive here; a wrong case gets a hint with the declared id.

## Download a project's models

With the project open in the Editor:

```bash
unity command model_hub_status
unity command model_hub_sync
unity command model_hub_sync_status
```

Run `model_hub_sync_status` again until `finished` is `true`. `run.state` is then `succeeded`, `failed`, or `canceled`, and `run.results` has one entry per model with `ok` and, for a failure, the error message.

When `model_hub_sync` starts nothing, `started` is `false` and each model in `dependencies` says why:

| `reason` | Meaning | Fix |
|---|---|---|
| `ready` | Every selected file is downloaded and set up. | None. |
| `invalid_repository` | The model was not found on Hugging Face. | Correct the model id in the manifest. |
| `selection_required` | All model files of the dependency are optional, and the project uses none. | Add one with `model_hub_add --repo <id> --path <file>`. |
| `not_enabled` | The model is optional and the project does not use it. It is not an error. | Add it with `model_hub_add --repo <id>` if the project needs it. |
| `revision_conflict` | Manifests request different revisions of the same model. | Change the manifests so they use one revision. |
| `already_running` | Another sync runs. Only one sync runs at a time. | Wait for it, or run `model_hub_cancel`. |

**Set Up All Models** in `Tools > Doji > AI Model Hub` writes the same explanation to the Console when it has nothing to do.

## Add an optional model

```bash
unity command model_hub_add --repo owner/model
unity command model_hub_sync --repo owner/model
```

`model_hub_status` lists the model with `optional: true`, `enabled`, and `downloadSizeBytes` when the file list is known. Remove it again with `model_hub_remove --repo owner/model`; downloaded files stay in the cache.

## Add an optional file

```bash
unity command model_hub_add --repo owner/model --path onnx/model_large.onnx
unity command model_hub_sync --repo owner/model
```

Both commands write the project manifest, `ProjectSettings/Packages/tools.doji.model-hub/model-hub-manifest.json`, like the Model Hub window. Adding a file of an optional model adds the model too. Quantization applies to ONNX files that the project uses; set it with `model_hub_set_file` after the file list is known, for example after a `--mode download` sync.

## One-shot runs in CI

`unity run` starts the Editor in batch mode, runs one command, and exits. In batch mode `model_hub_sync` waits until the sync ends, so the job ends with the models ready:

```bash
unity run path/to/Project --command model_hub_sync -- --mode full
```

The command fails when an argument is invalid, for example an unknown model id. Read `run.state` and `run.results` in the output to see whether every model succeeded. In an open Editor, `--wait true` makes `model_hub_sync` wait the same way; the default is to return at once and let you poll.

### Without the Unity CLI

Without `com.unity.pipeline`, use `-executeMethod`. Leave out `-quit` for `Sync`: it exits the Editor itself when the work is done. With `-quit`, `Sync` stops at once with exit code `2`, because Unity would wait without updating the Editor and the sync would never end.

```bash
Unity -batchmode -projectPath path/to/Project -executeMethod Doji.AI.ModelHub.Editor.ModelHubBatch.Sync -modelHubOutput sync.json
Unity -batchmode -projectPath path/to/Project -executeMethod Doji.AI.ModelHub.Editor.ModelHubBatch.Status
Unity -batchmode -quit -projectPath path/to/Project -executeMethod Doji.AI.ModelHub.Editor.ModelHubBatch.Add -modelHubRepo owner/model
```

| Method | Does |
|---|---|
| `Doji.AI.ModelHub.Editor.ModelHubBatch.Sync` | Like `model_hub_sync` in batch mode: downloads and sets up the models that need it and waits until the sync ends. |
| `Doji.AI.ModelHub.Editor.ModelHubBatch.Status` | Like `model_hub_status`. |
| `Doji.AI.ModelHub.Editor.ModelHubBatch.Add` | Like `model_hub_add`: adds an optional model, or with `-modelHubPath <file>` one optional file, to the project manifest. It does not download: run `Sync` afterwards. It ends at once, so `-quit` is fine. |
| `Doji.AI.ModelHub.Editor.ModelHubBatch.Remove` | Like `model_hub_remove`. Takes the arguments of `Add`. |
| `Doji.AI.ModelHub.Editor.ModelHubBatch.RemoveCache` | Like `model_hub_remove_cache`: `-modelHubRepo <id> -modelHubConfirm true`, and `-modelHubConverted true` to delete the converted Sentis files too. It ends at once, so `-quit` is fine. |

Arguments: `-modelHubRepo <id>` for one model, `-modelHubMode full|download` (`Sync` only), and `-modelHubOutput <path>` to write the JSON result to a file. The result is also in the Editor log. The exit code is `0` when the sync succeeded or every model the project uses is ready, `1` when a model failed or is not ready, and `2` for an invalid argument or an error.

## Requests that need a person

Some steps should not happen without a person's decision. The commands refuse them and say how to proceed:

- `model_hub_remove_cache` and `ModelHubBatch.RemoveCache` delete files that other projects on this machine may use. Without `--confirm true` (`-modelHubConfirm true` in batch mode) they change nothing.
- Optional models and files are often large. Add them only when the project needs them.

Model licenses are shown, never accepted: `model_hub_status` lists the license each model card declares, when the cache has the model card. AI Model Hub downloads public models only and sends no Hugging Face token, so there is no license prompt to answer.
