---
name: model-hub-models
description: List the models AI Model Hub (`tools.doji.model-hub`) has downloaded to the Hugging Face cache and converted to `.sentis` files on a project's machine, with sizes, refs, file names and converter info. Use when the user asks which models are downloaded, converted or on disk, how much space the Hub uses, or whether a model is already available before downloading it again. Needs the Unity Editor running with `com.unity.pipeline` in the project.
---

# List downloaded and converted AI Model Hub models

Run the Unity CLI command. It reads the cache and data folders and does not download or change anything.

```bash
unity command model_hub_list
unity command model_hub_list --files true
```

If `model_hub_list` is missing, the project lacks `com.unity.pipeline` or the Editor is not running. Check with `unity list | grep model_hub`.

## What it reports

- `cacheRoot` and `dataRoot`: the folders in use. `unity command model_hub_cache_info` says what chose each one.
- `downloaded[]`: one entry per cached repository with `bytes` (blob files on disk, each blob counted once), `refs`, `commits`, `fileCount`. With `--files true`, `files[]` lists `commit`, `path` and `bytes` per file.
- `converted[]`: each `.sentis` with `repository`, `repoPath`, `bytes`, `converterId`, `createdAtUtc`, `hasRecord`.

## Limits

- Needs the Editor running (or a batch run, which exits after the command).
- Precision (float16, uint8, GGUF quant) is not reported. Check the file name or the manifest before relying on it.
- Does not say which cached files a manifest needs, so it cannot say which files are unused.
