---
name: model-hub-dependency
description: Declare Hugging Face model dependencies for a Unity package or project with AI Model Hub (`tools.doji.model-hub`): write `model-hub-manifest.json` with model ids, revisions, file selection, optional variants, picker labels, and per-file conversion defaults (quantization, fixed input shapes), then download and load the models in code. Use when adding, changing, or reviewing a model dependency, when writing package code for a model for the first time (get the model through Model Hub, not huggingface_hub), when deciding whether a model is optional, or when a model should ship quantized.
---

# Declare an AI Model Hub dependency

Put `model-hub-manifest.json` at the package root (`Packages/<package-id>/`). For a project-owned dependency, use `ProjectSettings/Packages/tools.doji.model-hub/model-hub-manifest.json` instead. Never commit downloaded models or `.sentis` output.

```json
{
  "version": 1,
  "models": [
    {
      "id": "owner/name",
      "revision": "main",
      "files": [
        { "path": "config.json" },
        {
          "path": "onnx/model_small.onnx",
          "optional": true,
          "label": "Small (63 MB)",
          "conversion": { "quantization": "float16", "inputShapes": { "input": [1, 3, 256, 256] } }
        }
      ]
    }
  ]
}
```

| Key | Rule |
|---|---|
| `version` | Required, `1`. |
| `id` | Required. Public Hugging Face `repo_id`. Gated and private models fail. Unique per manifest. |
| `revision` | Branch, tag, or commit. Default `main`. Pin a commit for reproducible builds. |
| `optional` | Package manifests only. `true` makes the whole model opt-in. It is declared, but not downloaded, converted, or bundled until the project manifest lists it (Model Hub **Available** group and **Add**, or `model_hub_add --repo <id>`). Default `false`. Decide by the feature, not by the size: a model that only an extra feature of the package uses is optional; a model that the main feature of the package runs on is required, however large it is. In a project manifest it is an issue: a project uses every model it lists. |
| `files` | Omit to take every file of the repo. A repo with both `.onnx` and `.sentis` files then fails: list the files. |
| `files[].path` | Exact repo-relative path. `.onnx` is converted, `.sentis` is used as is, other files (configs, tokenizers, weight files such as `.gguf` or `.safetensors`) ship like the model. Read text files with `Hub.ReadTextAsync`; open large binary files from their cache path, `Hub.GetFilePathAsync`. ONNX external weights (`.onnx_data`, `.onnx.data`, a `weights.pb` beside the only `.onnx` of its folder) come along: do not list them. |
| `files[].optional` | `true` offers the file to projects. It is ignored until the project manifest lists it (Files tab, or `model_hub_add --repo <id> --path <p>`). If all model files are optional, Model Hub shows `Choose files`. |
| `files[].label` | Name in model pickers (`[HubModel]` dropdown, `HubModelFile.DisplayName`). |
| `files[].conversion` | `.onnx` only. Default conversion for every project. |
| `conversion.quantization` | `none` (default), `float16`, or `uint8`. Exact lowercase. `int8` is invalid. |
| `conversion.inputShapes` | Input name to the full dimension list. `-1` keeps a dimension dynamic. |

Optional model, for an extra feature of the package:

```json
{ "id": "owner/extra-feature-model", "optional": true, "files": [ { "path": "onnx/model.onnx" } ] }
```

## A new model while you write the package code

When package code for a model is written for the first time, the model does not exist on the machine yet. Get it through Model Hub, in this order:

1. Declare it in the package manifest first, with the files the code reads.
2. Download it with Model Hub: `unity command model_hub_sync --repo <id> --mode download` (sibling skill `model-hub-cli`), or batch mode `-executeMethod Doji.AI.ModelHub.Editor.ModelHubBatch.Sync -modelHubRepo <id> -modelHubMode download`. Ask the user first when it is large.
3. Read it in code through `Hub` (`LoadModelAsync`, `ReadTextAsync`, `GetFilePathAsync`).

Do not download it with `huggingface_hub`, the `hf` CLI, or a script into a folder of your own. Model Hub then finds nothing, and the code is tested against files that users never get. A required model needs no `model_hub_add` and no project manifest entry: `model_hub_add` is only for optional models and files.

- Status is `NotEnabled`, a neutral state: no warning, no setup prompt, skipped by sync, no part in revision conflicts.
- When the project enables it, its required files are selected. `files[].optional` keeps its meaning inside it.
- The enabled state is per project, in `ProjectSettings/Doji.AI.ModelHubSettings.asset`. Commit that file so builds match on every machine.
- Loading a file of a model that is not enabled: the Editor offers to enable and download it. Players and batch mode throw an error that names the model and how to enable it. Handle that error if the feature is optional in your package.

Rules:

- Unknown keys fail validation, at every level. A typo never gets ignored silently.
- `conversion` needs at least one key. To quantize, set it in the manifest, not in a project override: a project override is per project and does not ship with the package.
- Order of effect: project override (Model Hub **Files** tab), then the manifest `conversion`, then the built-in default. Manifests that set different `conversion` for the same file fall back to the built-in default until the project overrides it.
- Use the selected `.sentis` file instead of `conversion` when the repo already ships a converted model.
- Match quantization to the source. Inference Engine expands fp16 ONNX weights to float32: for an fp16 file, set `float16` to keep its size. Quantized ONNX files (`MatMulNBits`, `QLinear*`, `DequantizeLinear`; often `_q4`, `_int8`, `_bnb4`) cannot be converted: select the float file and set `quantization`. Import warns when quantization changes no weight; the Files tab shows weight sizes before and after.

Load a model in package code by id and the exact listed path:

```csharp
Model model = await Hub.LoadModelAsync("owner/name", "onnx/model_small.onnx");
```

Read a listed config or tokenizer file the same way:

```csharp
string config = await Hub.ReadTextAsync("owner/name", "config.json");
```

A loader that reads several files, or files of several repos, names them all before it loads the first one. In the Editor, the user then gets one load prompt for everything missing, not one per file:

```csharp
await Hub.EnsureAvailableAsync(
    HubRequest.Files("owner/name", "unet/model.onnx", "vae/model.onnx"),
    HubRequest.Select("owner/other", preview => PickFilesAsync(preview))); // reads model_index.json etc.
```

Pass your package id first when another package may use the same model. To check a manifest, open Model Hub (`Window > AI Model Hub`): validation errors appear on the owning package.

To download and set up the declared models from a terminal or CI, use the sibling skill `model-hub-cli` (`unity command model_hub_status`, `model_hub_sync`, `model_hub_sync_status`).

Full reference: `Documentation` link of the package, pages `manifest-reference` and `package-model-api`.
