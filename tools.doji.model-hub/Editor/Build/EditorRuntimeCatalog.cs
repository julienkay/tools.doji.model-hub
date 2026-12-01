using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Doji.AI.ModelHub.Editor
{
    /// <summary>
    /// Lets <see cref="Hub"/> find models in the Editor from this project's import records: no StreamingAssets files are
    /// needed for Play mode. The catalog is rebuilt after a sync or a project change.
    /// </summary>
    [InitializeOnLoad]
    internal static class EditorRuntimeCatalog
    {
        private static RuntimeRegistry _catalog;

        static EditorRuntimeCatalog()
        {
            RuntimeModels.EditorCatalog = Get;
            RuntimeModels.EditorWaitForSync = LoadPrompt.WaitForSyncAsync;
            RuntimeModels.EditorOfferFiles = LoadPrompt.OfferFiles;
            RuntimeModels.EditorDescribeDeclared = request => DescribeDeclared(EditorOperations.CreateStatusReport(), request);
            BackgroundSyncManager.SyncStateChanged += Invalidate;
            EditorApplication.projectChanged += Invalidate;
        }

        public static void Invalidate()
        {
            _catalog = null;
        }

        /// <summary>
        /// For a request that a manifest declares with its files, what keeps it from loading and how to sync it.
        /// Null when no manifest declares it, or when it is ready, so the caller says which manifest entry to add.
        /// </summary>
        internal static string DescribeDeclared(StatusReport report, HubRequest request)
        {
            var status = (report?.DependencyStatuses ?? Array.Empty<DependencyStatus>())
                .Where(item => !item.IsNotEnabled &&
                               string.Equals(item.Dependency.Repository, request.RepoId, StringComparison.OrdinalIgnoreCase) &&
                               (request.PackageId == null || string.Equals(item.Dependency.PackageId, request.PackageId, StringComparison.Ordinal)) &&
                               (item.Dependency.FileEntries.Count == 0 || request.RepoPaths.All(path => item.Dependency.SelectedFiles.Contains(path))))
                .FirstOrDefault(item => item.NeedsAttention);
            if (status == null)
            {
                return null;
            }

            var problem = status.NeedsConversion
                ? $"it is downloaded, and {string.Join(", ", status.PendingConversions)} {(status.PendingConversions.Count == 1 ? "is" : "are")} not converted yet"
                : status.IsImportPending
                    ? "it is downloaded and not set up in this project yet"
                    : status.State == DependencyState.Failed
                        ? $"its setup failed: {status.MaintainerMessage}"
                        : status.HasDamagedCache
                            ? "its files in the download cache are damaged"
                            : "it is not downloaded yet";
            var owner = status.Dependency.PackageDisplayName ?? status.Dependency.PackageId;
            return $"A manifest declares '{request.RepoId}' ({owner}), but {problem}. Sync it in Window > AI Model Hub, " +
                   $"with `unity command model_hub_sync --repo {request.RepoId}`, or in batch mode with " +
                   $"`-executeMethod Doji.AI.ModelHub.Editor.ModelHubBatch.Sync -modelHubRepo {request.RepoId}`.";
        }

        private static RuntimeRegistry Get()
        {
            if (_catalog != null)
            {
                return _catalog;
            }

            var recipes = new ProjectModelRecipeSource();
            _catalog = RuntimeRegistryBuilder.Build(
                EditorOperations.CreateStatusReport(),
                ProjectSettings.instance.GetEffectiveDelivery,
                (repository, repoPath) => recipes.GetEffectiveRecipe(repository, repoPath).Recipe,
                forEditor: true,
                ProjectImportService.GetConverterId(),
                Path.GetFullPath(Path.Combine(Application.dataPath, ".."))).Registry;
            return _catalog;
        }
    }
}
