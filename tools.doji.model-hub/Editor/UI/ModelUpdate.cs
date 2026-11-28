using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;

namespace Doji.AI.ModelHub.Editor
{
    /// <summary>
    /// Updates a model that manifests pin to a commit to the newest commit of its main branch on Hugging Face. The
    /// Model Hub window shows no commit ids: it says that a newer version exists, and writes the new commit to every
    /// manifest this project can edit. A read-only installed package keeps its commit until the package is updated.
    /// </summary>
    internal static class ModelUpdate
    {
        private static readonly Regex CommitPattern = new Regex("^[0-9a-f]{40}$", RegexOptions.Compiled);

        /// <summary>
        /// Replaces where the update writes a manifest, so tests do not change this project. Null opens the
        /// manifest's own document store.
        /// </summary>
        internal static Func<DiscoveredModelDependency, IManifestDocumentStore> StoreOverride { get; set; }

        /// <summary>
        /// Replaces how the newest commit is read from Hugging Face, for tests.
        /// </summary>
        internal static Func<string, CancellationToken, Task<string>> LatestCommitOverride { get; set; }

        /// <summary>
        /// Whether <paramref name="revision"/> is a full commit hash, which only an update moves.
        /// </summary>
        internal static bool IsCommit(string revision)
        {
            return revision != null && CommitPattern.IsMatch(revision.Trim());
        }

        /// <summary>
        /// The owners whose manifest pins the model to a commit. Branches and tags follow Hugging Face already, and an
        /// entry without a revision follows the packages.
        /// </summary>
        internal static IReadOnlyList<DiscoveredModelDependency> GetPinningOwners(IEnumerable<DiscoveredModelDependency> dependencies)
        {
            return (dependencies ?? Array.Empty<DiscoveredModelDependency>())
                .Where(dependency => dependency != null && IsCommit(dependency.DeclaredRevision))
                .ToArray();
        }

        /// <summary>
        /// The newest commit of the model's main branch on Hugging Face.
        /// </summary>
        internal static Task<string> GetLatestCommitAsync(string repository, CancellationToken cancellationToken = default)
        {
            return LatestCommitOverride != null
                ? LatestCommitOverride(repository, cancellationToken)
                : new HttpClient().ResolveCommitAsync(repository, ManifestRevision.Default, cancellationToken);
        }

        /// <summary>
        /// Writes <paramref name="commit"/> to every editable manifest of <paramref name="owners"/>. Returns one line per
        /// manifest it changed, and the owners it could not change because their manifest is read-only.
        /// </summary>
        internal static (IReadOnlyList<string> Changes, IReadOnlyList<DiscoveredModelDependency> ReadOnly) Apply(
            string repository,
            string commit,
            IEnumerable<DiscoveredModelDependency> owners)
        {
            var changes = new List<string>();
            var readOnly = new List<DiscoveredModelDependency>();
            foreach (var owner in owners ?? Array.Empty<DiscoveredModelDependency>())
            {
                var store = StoreOverride != null ? StoreOverride(owner) : OpenStore(owner);
                if (store == null || !store.IsEditable)
                {
                    readOnly.Add(owner);
                    continue;
                }

                if (!store.TryLoad(out var version, out var models, out var errorMessage))
                {
                    throw new InvalidOperationException(errorMessage);
                }

                var changed = false;
                foreach (var model in models.Where(model => string.Equals(model.ModelId, repository, StringComparison.OrdinalIgnoreCase)))
                {
                    if (!string.Equals(model.Revision, commit, StringComparison.Ordinal))
                    {
                        model.Revision = commit;
                        changed = true;
                    }
                }

                if (!changed)
                {
                    continue;
                }

                if (!store.TrySave(version, models, out errorMessage))
                {
                    throw new InvalidOperationException(errorMessage);
                }

                changes.Add($"Updated {repository} in {store.DisplayName}.");
            }

            if (changes.Count > 0 && StoreOverride == null)
            {
                DiscoveredDependencyCache.Invalidate();
                EditorRuntimeCatalog.Invalidate();
                ModelHubWindow.RefreshOpenWindows();
                ProjectSettingsProvider.Refresh();
            }

            return (changes, readOnly);
        }

        /// <summary>
        /// Checks Hugging Face, asks, and updates the model. Runs from the Model Hub window.
        /// </summary>
        internal static async void CheckAndOffer(ModelHubItem item)
        {
            var owners = GetPinningOwners(item.Dependents.Select(dependent => dependent.Dependency));
            string latest;
            try
            {
                EditorUtility.DisplayProgressBar("AI Model Hub", $"Checking {item.Repository} on Hugging Face…", 0.5f);
                latest = await GetLatestCommitAsync(item.Repository);
            }
            catch (Exception exception)
            {
                EditorUtility.DisplayDialog("Check for Updates", $"Could not check {item.Repository} on Hugging Face.\n\n{exception.Message}", "OK");
                return;
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            if (owners.All(owner => string.Equals(owner.DeclaredRevision, latest, StringComparison.Ordinal)))
            {
                EditorUtility.DisplayDialog("Check for Updates", $"{item.Repository} is up to date.", "OK");
                return;
            }

            if (!EditorUtility.DisplayDialog(
                    "Update Model",
                    $"A newer version of {item.Repository} is on Hugging Face.\n\n" +
                    "AI Model Hub writes it to the manifests of this project, then downloads and sets it up. " +
                    "Installed packages keep their version until you update them in Package Manager.",
                    "Update",
                    "Cancel"))
            {
                return;
            }

            var (changes, readOnly) = Apply(item.Repository, latest, owners);
            foreach (var change in changes)
            {
                UnityEngine.Debug.Log($"AI Model Hub: {change}");
            }

            if (readOnly.Count > 0)
            {
                UnityEngine.Debug.Log(
                    $"AI Model Hub: {string.Join(", ", readOnly.Select(owner => owner.PackageId))} keep their version of {item.Repository}. Update them in Package Manager.");
            }

            if (changes.Count > 0)
            {
                BackgroundSyncManager.StartForRepository(item.Repository, latest, SyncOperationMode.Full);
            }
        }

        private static IManifestDocumentStore OpenStore(DiscoveredModelDependency owner)
        {
            if (ProjectManifestDiscovery.IsProjectSettingsManifestOwnerId(owner.PackageId))
            {
                return new ProjectSettingsManifestDocumentStore();
            }

            var info = ProjectSettingsLinks.GetManifestOwnerResolutionInfo(owner);
            if (info.Kind == ProjectSettingsLinks.ManifestOwnerResolutionKind.InstalledPackage)
            {
                return null;
            }

            var assetPath = ProjectSettingsLinks.TryGetProjectAssetPath(owner.ManifestPath);
            if (assetPath == null && !string.IsNullOrWhiteSpace(owner.PackageResolvedPath))
            {
                // A local package outside the project folder: Unity maps it under Packages/<name>.
                var relative = Path.GetRelativePath(owner.PackageResolvedPath, owner.ManifestPath).Replace('\\', '/');
                assetPath = $"Packages/{owner.PackageId}/{relative}";
            }

            if (assetPath == null)
            {
                return null;
            }

            var asset = AssetDatabase.LoadAssetAtPath<ProjectManifestAsset>(assetPath);
            return asset != null
                ? new ProjectManifestAssetDocumentStore(asset)
                : new AssetManifestDocumentStore(assetPath);
        }
    }
}
