using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using UnityEngine.Networking;

namespace Doji.AI.ModelHub.Editor
{
    /// <summary>
    /// The load prompt: when code loads files that the project does not list, or that are listed and not downloaded
    /// yet, it asks once for all of them in <see cref="LoadPromptWindow"/>. The window never blocks the caller. Batch
    /// mode never asks: the load fails with an error that names the manifest entry to add.
    /// </summary>
    internal static class LoadPrompt
    {
        private const string DeclinedKey = "Doji.ModelHub.LoadPrompt.Declined";

        /// <summary>
        /// One repository in the prompt.
        /// </summary>
        internal sealed class Card
        {
            public Card(HubRequest request, bool listed, bool declaredByPackage, IReadOnlyList<string> files)
            {
                Request = request;
                RepoId = request.RepoId;
                Listed = listed;
                DeclaredByPackage = declaredByPackage;
                Files = files ?? Array.Empty<string>();
            }

            public HubRequest Request { get; }
            public string RepoId { get; }

            /// <summary>
            /// A manifest lists the files, and they are not downloaded or set up yet. The prompt downloads them.
            /// </summary>
            public bool Listed { get; }

            /// <summary>
            /// A package declares the repository, so a project entry follows its revision and needs none.
            /// </summary>
            public bool DeclaredByPackage { get; }

            /// <summary>
            /// The files the card adds or downloads. Empty until the user chooses them, for a request without files.
            /// </summary>
            public IReadOnlyList<string> Files { get; set; }

            public string Commit { get; set; }
            public IReadOnlyList<RepositoryFileMetadata> Inventory { get; set; }
            public long? DownloadBytes { get; set; }
            public string Error { get; set; }
            public bool Loading { get; set; }

            /// <summary>
            /// Hugging Face did not answer, and the card shows the cached snapshot instead.
            /// </summary>
            public bool Offline { get; set; }

            /// <summary>
            /// Files that every package declaring the repository requires. A project entry does not list them: using
            /// the model is enough.
            /// </summary>
            public IReadOnlyCollection<string> RequiredByPackage { get; set; } = Array.Empty<string>();

            /// <summary>
            /// The card has what it needs for the primary button. A repository a package declares can be added
            /// without files: the project then uses the package's files.
            /// </summary>
            public bool IsReady => !Loading && Error == null && (Listed || DeclaredByPackage || Files.Count > 0);

            /// <summary>
            /// The files the project manifest entry lists.
            /// </summary>
            public IReadOnlyList<string> ManifestFiles => Files.Where(path => !RequiredByPackage.Contains(path)).ToArray();

            /// <summary>
            /// The local package whose code loads the files, when its manifest can take them: it is in this project's
            /// <c>Packages</c> folder and does not declare the files yet. Null otherwise.
            /// </summary>
            public LocalPackageManifestStore.LocalPackageOption? Package { get; set; }

            /// <summary>
            /// Write the files to <see cref="Package"/> instead of the project manifest. On by default when there is
            /// a package.
            /// </summary>
            public bool UsePackage { get; set; }
        }

        /// <summary>
        /// The <see cref="RuntimeModels.EditorOfferFiles"/> hook.
        /// </summary>
        public static Task<bool> OfferFiles(IReadOnlyList<HubRequest> requests)
        {
            // The registry of a test is not this project's, so there is nothing to add to this project.
            if (Application.isBatchMode || RuntimeModels.RegistryOverride != null || requests == null)
            {
                return Task.FromResult(false);
            }

            var open = requests.Where(request => request != null && !IsDeclined(request.RepoId)).ToArray();
            if (open.Length == 0)
            {
                return Task.FromResult(false);
            }

            var cards = BuildCards(open, EditorManifestDiscovery.DiscoverInstalledManifests().Dependencies, LocalPackageManifestStore.GetProjectLocalPackages());
            return LoadPromptWindow.Show(cards);
        }

        /// <summary>
        /// Builds one card per repository. A request is listed when the dependencies that the project uses select every
        /// file it names (or, without files, when any dependency uses the repository).
        /// </summary>
        internal static IReadOnlyList<Card> BuildCards(
            IEnumerable<HubRequest> requests,
            IEnumerable<DiscoveredModelDependency> dependencies,
            IReadOnlyList<LocalPackageManifestStore.LocalPackageOption> localPackages = null)
        {
            var all = (dependencies ?? Array.Empty<DiscoveredModelDependency>()).Where(dependency => dependency != null).ToArray();
            var local = localPackages ?? Array.Empty<LocalPackageManifestStore.LocalPackageOption>();
            return requests
                .GroupBy(request => request.RepoId, StringComparer.OrdinalIgnoreCase)
                .Select(group =>
                {
                    var repoId = group.Key;
                    var paths = group.SelectMany(request => request.RepoPaths).Distinct(StringComparer.Ordinal).ToArray();
                    var request = paths.Length > 0
                        ? HubRequest.Files(repoId, paths)
                        : group.FirstOrDefault(candidate => candidate.Selector != null) ?? group.First();
                    var forRepository = all.Where(dependency => string.Equals(dependency.Repository, repoId, StringComparison.OrdinalIgnoreCase)).ToArray();
                    var used = forRepository.Where(dependency => dependency.IsEnabled).ToArray();
                    var selected = new HashSet<string>(used.SelectMany(dependency => dependency.SelectedFiles), StringComparer.Ordinal);
                    var wholeRepository = used.Any(dependency => dependency.FileEntries.Count == 0);
                    var listed = used.Length > 0 && (paths.Length == 0 || wholeRepository || paths.All(selected.Contains));
                    var packages = forRepository.Where(dependency => !ProjectManifestDiscovery.IsProjectManifestOwnerId(dependency.PackageId)).ToArray();
                    var declaredByPackage = packages.Length > 0;
                    var required = new HashSet<string>(StringComparer.Ordinal);
                    if (declaredByPackage)
                    {
                        // A path is required only when every declaring package requires it; a whole-repository
                        // declaration requires every file.
                        var perPackage = packages.Select(dependency => dependency.FileEntries.Count == 0
                            ? null
                            : new HashSet<string>(dependency.FileEntries.Where(file => !file.Optional).Select(file => file.Path), StringComparer.Ordinal)).ToArray();
                        var candidates = paths.Length > 0 ? paths : perPackage.Where(set => set != null).SelectMany(set => set).Distinct().ToArray();
                        required.UnionWith(candidates.Where(path => perPackage.All(set => set == null || set.Contains(path))));
                    }

                    var files = listed && paths.Length == 0
                        ? selected.ToArray()
                        : paths.Length == 0 && declaredByPackage ? required.ToArray() : paths;
                    var card = new Card(request, listed, declaredByPackage, files) { RequiredByPackage = required };
                    var packageId = group.Select(candidate => candidate.PackageId).FirstOrDefault(id => id != null);
                    var package = local.FirstOrDefault(option => string.Equals(option.PackageId, packageId, StringComparison.Ordinal));
                    var own = packages.Where(dependency => string.Equals(dependency.PackageId, packageId, StringComparison.Ordinal)).ToArray();
                    // A package that declares the repository as optional, or declares any requested file, keeps its
                    // manifest: the project chooses its optional parts.
                    var declaresFiles = own.Any(dependency => dependency.IsOptionalModel || dependency.FileEntries.Count == 0 ||
                        dependency.FileEntries.Any(file => files.Contains(file.Path)));
                    if (!listed && package.PackageId != null && !declaresFiles)
                    {
                        card.Package = package;
                        card.UsePackage = true;
                    }

                    return card;
                })
                .ToArray();
        }

        /// <summary>
        /// The primary button: what it does, and the size of what it downloads when known.
        /// </summary>
        internal static string BuildPrimaryLabel(IReadOnlyList<Card> cards)
        {
            var adding = cards.Where(card => !card.Listed).ToArray();
            var bytes = cards.All(card => card.DownloadBytes.HasValue) ? cards.Sum(card => card.DownloadBytes.Value) : (long?)null;
            var target = adding.Length > 0 && adding.All(card => card.UsePackage && card.Package.HasValue) ? "Package" : "Project";
            var label = adding.Length > 0
                ? bytes == 0 ? $"Add to {target}" : $"Add to {target} and Download"
                : "Download";
            var size = bytes > 0 ? UiKit.FormatBytes(bytes.Value) : null;
            return size == null ? label : $"{label}  ·  {size}";
        }

        /// <summary>
        /// Writes the files of every card that adds to the project manifest, and starts one sync for all cards.
        /// Returns false with an error when a manifest write fails.
        /// </summary>
        internal static bool Apply(IReadOnlyList<Card> cards, out string errorMessage, string projectRoot = null, bool startSync = true)
        {
            errorMessage = null;
            foreach (var card in cards.Where(card => !card.Listed))
            {
                if (card.UsePackage && card.Package.HasValue)
                {
                    // A new package entry is pinned to the commit the prompt showed, as Add to Package does.
                    if (!LocalPackageManifestStore.TryAddFiles(card.Package.Value, card.RepoId, card.Commit, card.Files, out errorMessage))
                    {
                        return false;
                    }

                    continue;
                }

                // A repository a package declares follows the package's revision. Another one is pinned to the commit
                // the prompt showed, so every machine gets the same files.
                var revision = card.DeclaredByPackage ? null : card.Commit;
                if (!ProjectSettingsModelManifestStore.TryAddFiles(card.RepoId, revision, card.ManifestFiles, out _, out errorMessage, projectRoot))
                {
                    return false;
                }
            }

            if (!startSync)
            {
                return true;
            }

            DiscoveredDependencyCache.Invalidate();
            EditorRuntimeCatalog.Invalidate();
            ModelHubWindow.RefreshOpenWindows();
            // Files that are cached and set up start no sync: the load finds them once the catalog is read again.
            BackgroundSyncManager.StartForRepositories(cards.Select(card => card.RepoId).ToArray(), SyncOperationMode.Full);
            return true;
        }

        /// <summary>
        /// The <see cref="RuntimeModels.EditorWaitForSync"/> hook: completes when the running sync ends, with true
        /// when it succeeded.
        /// </summary>
        public static async Task<bool> WaitForSyncAsync()
        {
            var run = await BackgroundSyncManager.WaitForRunToEndAsync();
            EditorRuntimeCatalog.Invalidate();
            return run == null || string.Equals(run.State, SyncRunStates.Succeeded, StringComparison.Ordinal);
        }

        /// <summary>
        /// Remembers for this Editor session that the user declined <paramref name="repoIds"/>, so a load in
        /// <c>Update</c> does not open the prompt every frame.
        /// </summary>
        internal static void Decline(IEnumerable<string> repoIds)
        {
            var declined = new HashSet<string>(GetDeclined(), StringComparer.OrdinalIgnoreCase);
            declined.UnionWith(repoIds ?? Array.Empty<string>());
            SessionState.SetString(DeclinedKey, string.Join("\n", declined));
        }

        internal static bool IsDeclined(string repoId)
        {
            return GetDeclined().Contains(repoId, StringComparer.OrdinalIgnoreCase);
        }

        internal static void ResetDeclinedForTests()
        {
            SessionState.EraseString(DeclinedKey);
        }

        private static IEnumerable<string> GetDeclined()
        {
            return SessionState.GetString(DeclinedKey, string.Empty).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>
        /// Reads the file list and size of a card from Hugging Face, and runs its selector for an unlisted repository.
        /// </summary>
        internal static async Task LoadAsync(Card card, CancellationToken cancellationToken)
        {
            card.Loading = true;
            try
            {
                var inventory = await new HttpClient().GetRepositoryInventoryAsync(card.RepoId, ManifestRevision.Default, cancellationToken);
                card.Commit = inventory.ResolvedCommitHash;
                card.Inventory = inventory.Files;
                var known = new HashSet<string>(inventory.Files.Select(file => file.RepoPath), StringComparer.Ordinal);
                if (!card.Listed && card.Files.Count == 0 && card.Request.Selector != null)
                {
                    var preview = new InventoryPreview(card.RepoId, inventory.ResolvedCommitHash, inventory.Files.Select(file => file.RepoPath).ToArray());
                    card.Files = (await card.Request.Selector(preview) ?? Array.Empty<string>()).ToArray();
                }

                var missing = card.Files.Where(path => !known.Contains(path)).ToArray();
                if (missing.Length > 0)
                {
                    card.Error = $"{card.RepoId} has no file {string.Join(", ", missing)} on Hugging Face.";
                }

                UpdateSize(card);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                // Offline, or Hugging Face does not answer: a snapshot in the cache still shows what can be added.
                if (!await TryLoadFromCacheAsync(card))
                {
                    card.Error = $"Could not read {card.RepoId} from Hugging Face. {exception.Message}";
                }
            }
            finally
            {
                card.Loading = false;
            }
        }

        /// <summary>
        /// Fills a card from the cached snapshot of <c>main</c>, else of the newest cached snapshot. Returns false when
        /// the cache has no snapshot of the repository.
        /// </summary>
        internal static async Task<bool> TryLoadFromCacheAsync(Card card)
        {
            if (!TryGetCachedSnapshot(card.RepoId, out var commit, out var files))
            {
                return false;
            }

            card.Offline = true;
            card.Commit = commit;
            card.Inventory = null;
            var known = new HashSet<string>(files, StringComparer.Ordinal);
            if (!card.Listed && card.Files.Count == 0 && card.Request.Selector != null)
            {
                card.Files = (await card.Request.Selector(new SnapshotPreview(card.RepoId, CachePaths.GetSnapshotRoot(card.RepoId, commit), files)) ?? Array.Empty<string>()).ToArray();
            }

            var missing = card.Files.Where(path => !known.Contains(path)).ToArray();
            card.Error = missing.Length == 0
                ? null
                : $"Hugging Face does not answer, and the cache has no file {string.Join(", ", missing)} of {card.RepoId}.";
            card.DownloadBytes = missing.Length == 0 ? 0 : (long?)null;
            return true;
        }

        /// <summary>
        /// The cached snapshot of <paramref name="repoId"/> at <c>main</c>, else the newest one, with its files as
        /// repository paths.
        /// </summary>
        internal static bool TryGetCachedSnapshot(string repoId, out string commit, out IReadOnlyList<string> files)
        {
            commit = null;
            files = Array.Empty<string>();
            try
            {
                var refPath = CachePaths.GetRevisionRefPath(repoId, ManifestRevision.Default);
                if (File.Exists(refPath))
                {
                    commit = File.ReadAllText(refPath).Trim();
                }

                var snapshots = Path.Combine(CachePaths.GetRepositoryRoot(repoId), "snapshots");
                if ((string.IsNullOrWhiteSpace(commit) || !Directory.Exists(CachePaths.GetSnapshotRoot(repoId, commit))) && Directory.Exists(snapshots))
                {
                    commit = new DirectoryInfo(snapshots).GetDirectories()
                        .OrderByDescending(directory => directory.LastWriteTimeUtc)
                        .Select(directory => directory.Name)
                        .FirstOrDefault();
                }

                if (string.IsNullOrWhiteSpace(commit))
                {
                    return false;
                }

                var root = CachePaths.GetSnapshotRoot(repoId, commit);
                if (!Directory.Exists(root))
                {
                    return false;
                }

                files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                    .Select(path => path.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Replace(Path.DirectorySeparatorChar, '/'))
                    .OrderBy(path => path, StringComparer.Ordinal)
                    .ToArray();
                return true;
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is ArgumentException)
            {
                return false;
            }
        }

        /// <summary>
        /// The bytes still to download for the card's files and their ONNX external weights.
        /// </summary>
        internal static void UpdateSize(Card card)
        {
            if (card.Inventory == null)
            {
                // Offline, the card offers only files in the cache.
                card.DownloadBytes = card.Offline && card.Error == null ? 0 : (long?)null;
                return;
            }

            var known = card.Inventory.Select(file => file.RepoPath).ToArray();
            // A package that declares the whole repository brings every file.
            var selected = new HashSet<string>(card.Files.Count == 0 && card.DeclaredByPackage ? known : card.Files, StringComparer.Ordinal);
            selected.UnionWith(card.Files.SelectMany(path => ModelFiles.GetCompanionFiles(path, known)));
            card.DownloadBytes = ModelHubService.CalculatePendingDownloadSize(card.RepoId, card.Commit, card.Inventory, selected);
        }

        /// <summary>
        /// A cached snapshot as the preview, when Hugging Face does not answer.
        /// </summary>
        private sealed class SnapshotPreview : HubRepositoryPreview
        {
            private readonly string _root;

            public SnapshotPreview(string repoId, string root, IReadOnlyList<string> files)
            {
                RepoId = repoId;
                _root = root;
                Files = files;
            }

            public override string RepoId { get; }
            public override IReadOnlyList<string> Files { get; }

            public override Task<string> ReadTextAsync(string repoPath, CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult(File.ReadAllText(Path.Combine(_root, (repoPath ?? string.Empty).Replace('/', Path.DirectorySeparatorChar))));
            }
        }

        /// <summary>
        /// A repository's file list on Hugging Face, and its small files read at the commit.
        /// </summary>
        private sealed class InventoryPreview : HubRepositoryPreview
        {
            private readonly string _commit;

            public InventoryPreview(string repoId, string commit, IReadOnlyList<string> files)
            {
                RepoId = repoId;
                _commit = commit;
                Files = files;
            }

            public override string RepoId { get; }
            public override IReadOnlyList<string> Files { get; }

            public override async Task<string> ReadTextAsync(string repoPath, CancellationToken cancellationToken = default)
            {
                var path = string.Join("/", (repoPath ?? string.Empty).Split('/').Select(Uri.EscapeDataString));
                using var request = UnityWebRequest.Get($"{HubEndpoint.Url}/{RepoId}/resolve/{_commit}/{path}");
                var operation = request.SendWebRequest();
                while (!operation.isDone)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await Task.Yield();
                }

                if (request.result != UnityWebRequest.Result.Success)
                {
                    throw new InvalidOperationException($"Could not read {RepoId}:{repoPath}: {request.error}");
                }

                return request.downloadHandler.text;
            }
        }
    }
}
