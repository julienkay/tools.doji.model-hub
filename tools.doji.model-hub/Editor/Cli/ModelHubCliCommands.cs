using System.Threading.Tasks;
using Unity.Pipeline.Commands;
using UnityEngine;

namespace Doji.AI.ModelHub.Editor.Cli
{
    /// <summary>
    /// Unity CLI commands for AI Model Hub, through the <c>com.unity.pipeline</c> server: <c>unity command
    /// model_hub_status</c> in a connected Editor, or <c>unity run &lt;project&gt; --command model_hub_sync</c> in
    /// one batch run. Each command calls <see cref="ModelHubAutomation"/>, returns in well under a second, and never
    /// opens a dialog. Long work runs in the background; poll <c>model_hub_sync_status</c>.
    /// </summary>
    internal static class ModelHubCliCommands
    {
        private const string Tag = "model_hub";

        [CliCommand("model_hub_status",
            "AI Model Hub: every model dependency of the project (owner, repository, revision, optional, enabled, download size, resolved commit, state, reason) and its files (optional, enabled, cached, imported, size). An optional model that the project manifest does not list has state NotEnabled; model_hub_add adds it. Reads local state only.",
            Tags = new[] { Tag })]
        public static object Status(
            [CliArg("repo", "Only this model's repository id, for example org/model. Omit for every model.")] string repo = null)
        {
            return ModelHubAutomation.GetStatus(repo);
        }

        [CliCommand("model_hub_cache_info",
            "AI Model Hub: the Hugging Face cache folder and the data folder (index, converted models) in use, what decides each (editor_setting, HF_HUB_CACHE, HF_HOME, DOJI_MODEL_HUB_DATA_ROOT, or default), the free space on their drives, and environment variables that changed after Unity started.",
            Tags = new[] { Tag })]
        public static object CacheInfo()
        {
            return ModelHubAutomation.GetCacheInfo();
        }

        [CliCommand("model_hub_list",
            "AI Model Hub: the repositories in the Hugging Face cache (size, refs, commits, file count) and the converted .sentis models in the data folder (repository, repo file, size, converter, creation time), with the folders in use. Add files true for each cached file. Reads local folders only.",
            Tags = new[] { Tag })]
        public static object List(
            [CliArg("files", "true to list each cached file with its commit and size. Omit for repository totals only.")] bool files = false)
        {
            return ModelHubAutomation.ListModels(files);
        }

        [CliCommand("model_hub_sync",
            "AI Model Hub: start a background download and import of the models that need it, and return at once. When nothing starts, the result says why for each model. Poll model_hub_sync_status. In batch mode it waits until the sync ends.",
            Tags = new[] { Tag })]
        public static object Sync(
            [CliArg("repo", "Only this model's repository id. Omit for every model.")] string repo = null,
            [CliArg("mode", "full (download and import, the default) or download (download only).")] string mode = "full",
            [CliArg("wait", "Wait until the sync ends before returning. Always on in batch mode, where the Editor exits after the command.")] bool wait = false)
        {
            if (wait || Application.isBatchMode)
            {
                return WaitAsync(repo, mode);
            }

            return ModelHubAutomation.StartSync(repo, mode);
        }

        [CliCommand("model_hub_sync_status",
            "AI Model Hub: whether a sync runs, its progress (phase, current file, bytes), and the last run's report with each model's result.",
            Tags = new[] { Tag })]
        public static object SyncStatus()
        {
            return ModelHubAutomation.GetSyncStatus();
        }

        [CliCommand("model_hub_set_file",
            "AI Model Hub: set an ONNX file's quantization, like the Files tab. Does not start a sync: run model_hub_sync afterwards.",
            Tags = new[] { Tag })]
        public static object SetFile(
            [CliArg("repo", "The model's repository id.", Required = true)] string repo,
            [CliArg("path", "The file's path in the repository, as model_hub_status lists it.", Required = true)] string path,
            [CliArg("quantization", "none, float16, or uint8.", Required = true)] string quantization)
        {
            return ModelHubAutomation.SetFile(repo, path, quantization);
        }

        [CliCommand("model_hub_add",
            "AI Model Hub: add an optional model of a package to the project manifest, or with --path one optional file, like the Add button and the Files tab. The project manifest is in ProjectSettings, so it applies on every machine. Does not start a sync: run model_hub_sync afterwards. Add models and files only with the user's consent: they can be large.",
            Tags = new[] { Tag })]
        public static object Add(
            [CliArg("repo", "The model's repository id.", Required = true)] string repo,
            [CliArg("path", "One optional file, as model_hub_status lists it. Omit to add the optional model.")] string path = null)
        {
            return ModelHubAutomation.Add(repo, path);
        }

        [CliCommand("model_hub_remove",
            "AI Model Hub: remove an optional model from the project manifest, or with --path one optional file. The cache keeps the files, so adding them again is fast.",
            Tags = new[] { Tag })]
        public static object Remove(
            [CliArg("repo", "The model's repository id.", Required = true)] string repo,
            [CliArg("path", "One optional file, as model_hub_status lists it. Omit to remove the optional model.")] string path = null)
        {
            return ModelHubAutomation.Remove(repo, path);
        }

        [CliCommand("model_hub_cancel",
            "AI Model Hub: cancel the running sync. Finished files stay in the cache.",
            Tags = new[] { Tag })]
        public static object Cancel()
        {
            return ModelHubAutomation.Cancel();
        }

        [CliCommand("model_hub_remove_cache",
            "AI Model Hub: delete one model from the shared cache on this machine, with all its revisions, whether or not this project declares it. --converted true also deletes its converted Sentis files, for a fresh download and conversion. Other projects that use the model must download it again. Needs --confirm true, given only with the user's consent.",
            Tags = new[] { Tag })]
        public static object RemoveCache(
            [CliArg("repo", "The model's repository id.", Required = true)] string repo,
            [CliArg("confirm", "true to delete. Without it the command refuses and changes nothing.")] bool confirm = false,
            [CliArg("converted", "true to also delete the model's converted Sentis files.")] bool converted = false)
        {
            return ModelHubAutomation.RemoveCache(repo, confirm, converted);
        }

        private static async Task<object> WaitAsync(string repo, string mode)
        {
            return await ModelHubAutomation.StartSyncAndWaitAsync(repo, mode);
        }

        private static bool? ParseOptionalBool(string value, string name)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            return value.Trim().ToLowerInvariant() switch
            {
                "true" or "1" or "yes" or "on" => true,
                "false" or "0" or "no" or "off" => false,
                _ => throw new ModelHubAutomationException($"--{name} takes true or false, not '{value}'.")
            };
        }
    }
}
