using System;
using System.Collections.Generic;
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
            /// The card has what it needs for the primary button.
            /// </summary>
            public bool IsReady => !Loading && Error == null && (Listed || Files.Count > 0);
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

            var cards = BuildCards(open, EditorManifestDiscovery.DiscoverInstalledManifests().Dependencies);
            return LoadPromptWindow.Show(cards);
        }

        /// <summary>
        /// Builds one card per repository. A request is listed when the dependencies that the project uses select every
        /// file it names (or, without files, when any dependency uses the repository).
        /// </summary>
        internal static IReadOnlyList<Card> BuildCards(IEnumerable<HubRequest> requests, IEnumerable<DiscoveredModelDependency> dependencies)
        {
            var all = (dependencies ?? Array.Empty<DiscoveredModelDependency>()).Where(dependency => dependency != null).ToArray();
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
                    var declaredByPackage = forRepository.Any(dependency => !ProjectManifestDiscovery.IsProjectManifestOwnerId(dependency.PackageId));
                    return new Card(request, listed, declaredByPackage, listed && paths.Length == 0 ? selected.ToArray() : paths);
                })
                .ToArray();
        }

        /// <summary>
        /// The primary button: what it does, and the size of what it downloads when known.
        /// </summary>
        internal static string BuildPrimaryLabel(IReadOnlyList<Card> cards)
        {
            var adds = cards.Any(card => !card.Listed);
            var bytes = cards.All(card => card.DownloadBytes.HasValue) ? cards.Sum(card => card.DownloadBytes.Value) : (long?)null;
            var label = adds
                ? bytes == 0 ? "Add to Project" : "Add to Project and Download"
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
                // A repository a package declares follows the package's revision. Another one is pinned to the commit
                // the prompt showed, so every machine gets the same files.
                var revision = card.DeclaredByPackage ? null : card.Commit;
                if (!ProjectSettingsModelManifestStore.TryAddFiles(card.RepoId, revision, card.Files.ToArray(), out _, out errorMessage, projectRoot))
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
                card.Error = $"Could not read {card.RepoId} from Hugging Face. {exception.Message}";
            }
            finally
            {
                card.Loading = false;
            }
        }

        /// <summary>
        /// The bytes still to download for the card's files and their ONNX external weights.
        /// </summary>
        internal static void UpdateSize(Card card)
        {
            if (card.Inventory == null)
            {
                card.DownloadBytes = null;
                return;
            }

            var known = card.Inventory.Select(file => file.RepoPath).ToArray();
            var selected = new HashSet<string>(card.Files, StringComparer.Ordinal);
            selected.UnionWith(card.Files.SelectMany(path => ModelFiles.GetCompanionFiles(path, known)));
            card.DownloadBytes = ModelHubService.CalculatePendingDownloadSize(card.RepoId, card.Commit, card.Inventory, selected);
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
