using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Doji.AI.ModelHub
{
    /// <summary>
    /// One repository and the files a loader needs from it, for <see cref="Hub.EnsureAvailableAsync(HubRequest[])"/>.
    /// A loader that reads several files, or files of several repositories, names them all in one call, so the Editor
    /// asks once for everything that is missing.
    /// </summary>
    public sealed class HubRequest
    {
        private HubRequest(string repoId, IReadOnlyList<string> repoPaths, Func<HubRepositoryPreview, Task<IReadOnlyList<string>>> select)
        {
            if (string.IsNullOrWhiteSpace(repoId))
            {
                throw new ArgumentException("A request needs a repository id.", nameof(repoId));
            }

            RepoId = repoId.Trim();
            RepoPaths = repoPaths ?? Array.Empty<string>();
            Selector = select;
        }

        /// <summary>
        /// The Hugging Face repository id.
        /// </summary>
        public string RepoId { get; }

        /// <summary>
        /// The files the loader named. Empty for a request made with <see cref="Select"/>, and for a request of a
        /// whole repository.
        /// </summary>
        public IReadOnlyList<string> RepoPaths { get; }

        /// <summary>
        /// Chooses the files from the repository. Null for a request made with <see cref="Files"/>.
        /// </summary>
        internal Func<HubRepositoryPreview, Task<IReadOnlyList<string>>> Selector { get; }

        /// <summary>
        /// The package whose code loads the files, when the load names one. The Editor can then add the files to that
        /// package's manifest, when it is a local package.
        /// </summary>
        internal string PackageId { get; private set; }

        /// <summary>
        /// The same request, made by the code of <paramref name="packageId"/>.
        /// </summary>
        internal HubRequest ForPackage(string packageId)
        {
            return new HubRequest(RepoId, RepoPaths, Selector) { PackageId = string.IsNullOrWhiteSpace(packageId) ? null : packageId };
        }

        /// <summary>
        /// The loader knows its files. Without files, the request asks for the files the manifests list, and in the
        /// Editor lets the user choose them when no manifest lists the repository.
        /// </summary>
        public static HubRequest Files(string repoId, params string[] repoPaths)
        {
            return new HubRequest(
                repoId,
                (repoPaths ?? Array.Empty<string>())
                    .Where(path => !string.IsNullOrWhiteSpace(path))
                    .Select(path => path.Trim().Replace('\\', '/'))
                    .Distinct(StringComparer.Ordinal)
                    .ToArray(),
                null);
        }

        /// <summary>
        /// The loader learns its files from the repository, for example from <c>model_index.json</c>. Only the Editor
        /// calls <paramref name="select"/>, and only when no manifest lists the repository. Elsewhere the files are
        /// what the manifests list.
        /// </summary>
        public static HubRequest Select(string repoId, Func<HubRepositoryPreview, Task<IReadOnlyList<string>>> select)
        {
            return new HubRequest(repoId, null, select ?? throw new ArgumentNullException(nameof(select)));
        }

        public override string ToString()
        {
            return RepoPaths.Count == 0 ? RepoId : $"{RepoId}: {string.Join(", ", RepoPaths)}";
        }
    }

    /// <summary>
    /// A look at a repository on Hugging Face before the project uses it. <see cref="HubRequest.Select"/> receives it.
    /// </summary>
    public abstract class HubRepositoryPreview
    {
        /// <summary>
        /// The repository id.
        /// </summary>
        public abstract string RepoId { get; }

        /// <summary>
        /// Every file of the repository, as paths relative to its root.
        /// </summary>
        public abstract IReadOnlyList<string> Files { get; }

        /// <summary>
        /// Reads a small text file of the repository, such as a config, without adding anything to the project.
        /// </summary>
        public abstract Task<string> ReadTextAsync(string repoPath, CancellationToken cancellationToken = default);
    }
}
