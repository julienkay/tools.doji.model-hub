using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;

namespace Doji.AI.ModelHub.Editor
{
    /// <summary>
    /// Lists what is on this machine: the repositories in the Hugging Face cache and the converted <c>.sentis</c>
    /// models in the data folder. Reads folders only; it never downloads, converts or changes anything.
    /// </summary>
    internal static class ModelListing
    {
        private const string ModelFolderPrefix = "models--";
        private const string Separator = "--";
        private const string SentisExtension = ".sentis";

        /// <summary>
        /// Builds the listing. Files are included only when <paramref name="includeFiles"/> is true.
        /// </summary>
        public static AutomationModelListResult Build(bool includeFiles)
        {
            var cacheRoot = CachePaths.GetCacheRoot();
            var convertedRoot = CachePaths.GetConvertedRoot();
            var downloaded = ScanCache(cacheRoot, includeFiles).ToArray();
            var converted = ScanConverted(convertedRoot).ToArray();
            return new AutomationModelListResult
            {
                CacheRoot = cacheRoot,
                DataRoot = CachePaths.GetDataRoot(),
                Downloaded = downloaded,
                Converted = converted,
                DownloadedBytes = downloaded.Sum(repository => repository.Bytes),
                ConvertedBytes = converted.Sum(model => model.Bytes)
            };
        }

        /// <summary>
        /// One entry per cached repository. Each blob counts once, however many snapshot links point to it. Blobs
        /// that no snapshot links to, and partial downloads, count too, since they take disk space.
        /// </summary>
        private static IEnumerable<AutomationCachedRepository> ScanCache(string root, bool includeFiles)
        {
            if (!Directory.Exists(root))
            {
                yield break;
            }

            foreach (var repoDir in Directory.GetDirectories(root, ModelFolderPrefix + "*").OrderBy(path => path, StringComparer.Ordinal))
            {
                var folder = Path.GetFileName(repoDir);
                var blobs = new Dictionary<string, long>(StringComparer.Ordinal);
                var files = new List<AutomationCachedFile>();
                var commits = new List<string>();

                var snapshotsDir = Path.Combine(repoDir, "snapshots");
                if (Directory.Exists(snapshotsDir))
                {
                    foreach (var commitDir in Directory.GetDirectories(snapshotsDir).OrderBy(path => path, StringComparer.Ordinal))
                    {
                        var commit = Path.GetFileName(commitDir);
                        commits.Add(commit);
                        foreach (var file in EnumerateFiles(commitDir))
                        {
                            // A dangling link has no content; GetLength returns null for it.
                            var length = CacheFiles.GetLength(file);
                            if (length == null)
                            {
                                continue;
                            }

                            blobs[BlobKey(file)] = length.Value;
                            files.Add(new AutomationCachedFile
                            {
                                Commit = commit,
                                Path = RelativePath(commitDir, file),
                                Bytes = length.Value
                            });
                        }
                    }
                }

                var blobsDir = Path.Combine(repoDir, "blobs");
                foreach (var blob in EnumerateFiles(blobsDir))
                {
                    var key = BlobKey(blob);
                    if (blobs.ContainsKey(key))
                    {
                        continue;
                    }

                    var length = CacheFiles.GetLength(blob);
                    if (length != null)
                    {
                        blobs[key] = length.Value;
                    }
                }

                var refs = EnumerateFiles(Path.Combine(repoDir, "refs"))
                    .Select(file => RelativePath(Path.Combine(repoDir, "refs"), file))
                    .OrderBy(path => path, StringComparer.Ordinal)
                    .ToArray();

                yield return new AutomationCachedRepository
                {
                    Repository = RepositoryFromFolder(folder),
                    Folder = folder,
                    Refs = refs,
                    Commits = commits.ToArray(),
                    FileCount = files.Count,
                    Bytes = blobs.Values.Sum(),
                    Files = includeFiles ? files.ToArray() : null
                };
            }
        }

        private static IEnumerable<AutomationConvertedModel> ScanConverted(string root)
        {
            if (!Directory.Exists(root))
            {
                yield break;
            }

            foreach (var repoDir in Directory.GetDirectories(root).OrderBy(path => path, StringComparer.Ordinal))
            {
                foreach (var model in Directory.GetFiles(repoDir, "*" + SentisExtension).OrderBy(path => path, StringComparer.Ordinal))
                {
                    var key = Path.GetFileNameWithoutExtension(model);
                    var recordPath = Path.Combine(repoDir, key + ".json");
                    var record = ReadRecord(recordPath);
                    yield return new AutomationConvertedModel
                    {
                        Repository = record?.repository ?? RepositoryFromFolder(Path.GetFileName(repoDir)),
                        Key = key,
                        Path = model,
                        Bytes = new FileInfo(model).Length,
                        RepoPath = record?.repoPath,
                        ConverterId = record?.converterId,
                        CreatedAtUtc = record?.createdAtUtc,
                        ConvertedWeightBytes = record?.convertedWeightBytes,
                        HasRecord = File.Exists(recordPath)
                    };
                }
            }
        }

        private static ConvertedModelRecord ReadRecord(string recordPath)
        {
            if (!File.Exists(recordPath))
            {
                return null;
            }

            try
            {
                return JsonUtility.FromJson<ConvertedModelRecord>(File.ReadAllText(recordPath));
            }
            catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        private static IEnumerable<string> EnumerateFiles(string folder)
        {
            if (!Directory.Exists(folder))
            {
                return Enumerable.Empty<string>();
            }

            return Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
                .OrderBy(path => path, StringComparer.Ordinal);
        }

        /// <summary>
        /// The full path of the blob a file's content lives in: the link target, or the file itself.
        /// </summary>
        private static string BlobKey(string path)
        {
            var target = CacheFiles.TryGetLinkTarget(path) ?? path;
            return Path.GetFullPath(target);
        }

        private static string RelativePath(string folder, string file)
        {
            return Path.GetRelativePath(folder, file).Replace('\\', '/');
        }

        /// <summary>
        /// <c>models--owner--name</c> to <c>owner/name</c>. The name may contain single dashes, never a double dash.
        /// </summary>
        private static string RepositoryFromFolder(string folder)
        {
            var body = folder.Substring(ModelFolderPrefix.Length);
            var separatorAt = body.IndexOf(Separator, StringComparison.Ordinal);
            return separatorAt < 0 ? body : body.Substring(0, separatorAt) + "/" + body.Substring(separatorAt + Separator.Length);
        }
    }

    internal sealed class AutomationModelListResult
    {
        [JsonProperty("cacheRoot")] public string CacheRoot { get; set; }
        [JsonProperty("dataRoot")] public string DataRoot { get; set; }
        [JsonProperty("downloaded")] public AutomationCachedRepository[] Downloaded { get; set; }
        [JsonProperty("converted")] public AutomationConvertedModel[] Converted { get; set; }
        [JsonProperty("downloadedBytes")] public long DownloadedBytes { get; set; }
        [JsonProperty("convertedBytes")] public long ConvertedBytes { get; set; }
    }

    internal sealed class AutomationCachedRepository
    {
        [JsonProperty("repository")] public string Repository { get; set; }
        [JsonProperty("folder")] public string Folder { get; set; }
        [JsonProperty("refs")] public string[] Refs { get; set; }
        [JsonProperty("commits")] public string[] Commits { get; set; }
        [JsonProperty("fileCount")] public int FileCount { get; set; }
        [JsonProperty("bytes")] public long Bytes { get; set; }

        /// <summary>
        /// Each snapshot file. Null unless the command asked for files.
        /// </summary>
        [JsonProperty("files", NullValueHandling = NullValueHandling.Ignore)] public AutomationCachedFile[] Files { get; set; }
    }

    internal sealed class AutomationCachedFile
    {
        [JsonProperty("commit")] public string Commit { get; set; }
        [JsonProperty("path")] public string Path { get; set; }
        [JsonProperty("bytes")] public long Bytes { get; set; }
    }

    internal sealed class AutomationConvertedModel
    {
        [JsonProperty("repository")] public string Repository { get; set; }
        [JsonProperty("key")] public string Key { get; set; }
        [JsonProperty("path")] public string Path { get; set; }
        [JsonProperty("bytes")] public long Bytes { get; set; }
        [JsonProperty("repoPath")] public string RepoPath { get; set; }
        [JsonProperty("converterId")] public string ConverterId { get; set; }
        [JsonProperty("createdAtUtc")] public string CreatedAtUtc { get; set; }
        [JsonProperty("convertedWeightBytes")] public long? ConvertedWeightBytes { get; set; }
        [JsonProperty("hasRecord")] public bool HasRecord { get; set; }
    }
}
