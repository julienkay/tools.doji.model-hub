# AI Model Hub

Downloads AI models from the Hugging Face Hub and loads them as Unity Inference Engine models, in the Editor and in players. Packages declare the models they need, and projects get them with one click.

[OpenUPM](https://openupm.com/packages/tools.doji.model-hub/) · [Documentation](https://docs.doji-tech.com/tools.doji.model-hub/) · [Changelog](tools.doji.model-hub/CHANGELOG.md) · [More packages](https://www.doji-tech.com/)

![The AI Model Hub window, with the models of a project, their status and size, and the details of one model](docs/images/manual/model-hub-overview.webp)

<sub>`Window > AI Model Hub` shows every model of a project, the packages that need it, and how builds get it.</sub>

## Installation

<details>
<summary>Install from OpenUPM</summary>

1. In **Edit > Project Settings > Package Manager**, add a scoped registry:
   - Name: `OpenUPM`
   - URL: `https://package.openupm.com`
   - Scope: `tools.doji`
2. In **Window > Package Manager**, open **My Registries** and install **AI Model Hub**.

Or, with the [OpenUPM CLI](https://openupm.com/docs/getting-started-cli.html): `openupm add tools.doji.model-hub`

</details>

## Usage

```csharp
using Doji.AI.ModelHub;
using Unity.InferenceEngine;

Model model = await Hub.LoadModelAsync("onnx-community/depth-anything-v2-small", "onnx/model.onnx");
```

The first time this runs in the Editor, AI Model Hub asks once, then downloads the file and converts it:

![Load prompt titled "Add AI models to this project?" with one model, its file, and the button Add to Project and Download · 94.5 MB](docs/images/manual/load-prompt-add.webp)

The model is now in the project's manifest. Commit it, and teammates and builds get the same files.

A package lists its models in `model-hub-manifest.json`. A project that installs the package gets one prompt to download them all. See [For Package Maintainers](docs/manual/getting-started-package-maintainers.md).

[Diffusers](https://github.com/julienkay/tools.doji.diffusers), [Transformers](https://github.com/julienkay/tools.doji.transformers), [MiDaS](https://github.com/julienkay/tools.doji.midas) and [MobileSAM](https://github.com/julienkay/tools.doji.mobilesam) get their models through AI Model Hub.

## Where models go

- Downloads go to the Hugging Face cache, shared by all projects on the machine and by Python tools.
- ONNX files are converted once, into a shared folder outside the project. Nothing is written into `Assets`.
- Builds bundle each model, or download it at runtime at the version you tested.
- A command line covers CI and coding agents. See [Command Line and CI](docs/manual/command-line.md).

## Development

Open `projects/AI Model Hub` in Unity to work on the package and run its EditMode tests. `Skills~` holds agent skills for packages that declare models and for projects that set them up from the command line.

## Acknowledgements

- [Hugging Face Hub](https://huggingface.co/) and [huggingface_hub](https://github.com/huggingface/huggingface_hub), whose cache layout AI Model Hub shares. AI Model Hub is not affiliated with Hugging Face.

---

<sub>Made by [Doji Technologies](https://www.doji-tech.com/)</sub>
