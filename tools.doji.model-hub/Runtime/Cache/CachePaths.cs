using System;
using System.IO;
using System.Text;

namespace Doji.AI.ModelHub
{
    /// <summary>
    /// Computes paths in the shared Hugging Face cache and in AI Model Hub's own folder.
    /// The cache uses the same location and layout as the <c>huggingface_hub</c> Python library,
    /// so Unity and Python tools reuse each other's downloads. The Editor and desktop players share it; mobile and
    /// Web players keep their own copy under <see cref="UnityEngine.Application.persistentDataPath"/>.
    /// </summary>
    internal static class CachePaths
    {
        /// <summary>
        /// Environment variable that sets the Hugging Face cache folder, as in <c>huggingface_hub</c>.
        /// </summary>
        internal const string HubCacheEnvironmentVariable = "HF_HUB_CACHE";

        /// <summary>
        /// Older name of <see cref="HubCacheEnvironmentVariable"/> that <c>huggingface_hub</c> still reads.
        /// </summary>
        internal const string LegacyHubCacheEnvironmentVariable = "HUGGINGFACE_HUB_CACHE";

        /// <summary>
        /// Environment variable for the Hugging Face home folder. The cache is its <c>hub</c> subfolder.
        /// </summary>
        internal const string HomeEnvironmentVariable = "HF_HOME";

        /// <summary>
        /// Environment variable that sets <see cref="GetDataRoot"/>, AI Model Hub's own folder for the index and the
        /// converted models. Tests use it so they never touch the real index.
        /// </summary>
        internal const string DataRootEnvironmentVariable = "DOJI_MODEL_HUB_DATA_ROOT";

        /// <summary>
        /// Source name for a folder that the Editor's per-user folder setting chose.
        /// </summary>
        internal const string EditorSettingSource = "editor_setting";

        /// <summary>
        /// Source name for a folder that no setting or environment variable chose.
        /// </summary>
        internal const string DefaultSource = "default";

        /// <summary>
        /// The environment variables that decide the folders, in the order <see cref="GetDefaultCacheRoot"/> and
        /// <see cref="GetDataRoot"/> read them.
        /// </summary>
        internal static readonly string[] FolderEnvironmentVariables =
        {
            HubCacheEnvironmentVariable,
            LegacyHubCacheEnvironmentVariable,
            HomeEnvironmentVariable,
            DataRootEnvironmentVariable
        };

        private const string RepositoryTypePrefix = "models";
        private const string RepositoryIdSeparator = "--";
        private const string CompanyFolderName = "Doji";
        private const string ProductFolderName = "ModelHub";

        private static string _persistentDataPath;

        /// <summary>
        /// Editor hook for the per-user custom cache folder. Returns null to use the default. Players never set it.
        /// </summary>
        internal static Func<string> CacheRootOverride { get; set; }

        /// <summary>
        /// Editor hook for the per-user custom data folder. Returns null to use the default. Players never set it.
        /// </summary>
        internal static Func<string> DataRootOverride { get; set; }

        /// <summary>
        /// Gets the cache folder in use: the Editor's custom folder, the Hugging Face default in the Editor and on
        /// desktop players, or a folder under <c>persistentDataPath</c> on other players.
        /// </summary>
        public static string GetCacheRoot()
        {
            var overrideRoot = CacheRootOverride?.Invoke();
            if (!string.IsNullOrWhiteSpace(overrideRoot))
            {
                return overrideRoot;
            }

            return UsesSharedHuggingFaceCache
                ? GetDefaultCacheRoot()
                : Path.Combine(GetPersistentDataPath(), "huggingface", "hub");
        }

        /// <summary>
        /// Whether this platform uses the user's Hugging Face cache, shared with Python tools: the Editor and desktop
        /// players. Mobile and Web players have no shared user folder.
        /// </summary>
        internal static bool UsesSharedHuggingFaceCache => IsEditorOrDesktop(UnityEngine.Application.platform);

        internal static bool IsEditorOrDesktop(UnityEngine.RuntimePlatform platform)
        {
            return platform is UnityEngine.RuntimePlatform.WindowsEditor
                or UnityEngine.RuntimePlatform.OSXEditor
                or UnityEngine.RuntimePlatform.LinuxEditor
                or UnityEngine.RuntimePlatform.WindowsPlayer
                or UnityEngine.RuntimePlatform.OSXPlayer
                or UnityEngine.RuntimePlatform.LinuxPlayer;
        }

        /// <summary>
        /// Gets the default Hugging Face cache folder, resolved like <c>huggingface_hub</c>:
        /// <c>HF_HUB_CACHE</c>, then <c>HUGGINGFACE_HUB_CACHE</c>, then <c>HF_HOME/hub</c>,
        /// then <c>$XDG_CACHE_HOME/huggingface/hub</c>, then <c>~/.cache/huggingface/hub</c>.
        /// </summary>
        public static string GetDefaultCacheRoot()
        {
            var hubCache = ReadPathVariable(HubCacheEnvironmentVariable) ?? ReadPathVariable(LegacyHubCacheEnvironmentVariable);
            if (hubCache != null)
            {
                return hubCache;
            }

            var home = ReadPathVariable(HomeEnvironmentVariable);
            if (home == null)
            {
                var cacheHome = ReadPathVariable("XDG_CACHE_HOME") ?? Path.Combine(GetUserHome(), ".cache");
                home = Path.Combine(cacheHome, "huggingface");
            }

            return Path.Combine(home, "hub");
        }

        /// <summary>
        /// Gets the environment variable that decides the default cache folder, or null when none is set.
        /// </summary>
        internal static string GetDefaultCacheRootSource()
        {
            foreach (var name in new[] { HubCacheEnvironmentVariable, LegacyHubCacheEnvironmentVariable, HomeEnvironmentVariable })
            {
                if (ReadPathVariable(name) != null)
                {
                    return name;
                }
            }

            return null;
        }

        /// <summary>
        /// Gets what decides <see cref="GetCacheRoot"/>: <see cref="EditorSettingSource"/>, the name of an environment
        /// variable, or <see cref="DefaultSource"/>.
        /// </summary>
        internal static string GetCacheRootSource()
        {
            if (!string.IsNullOrWhiteSpace(CacheRootOverride?.Invoke()))
            {
                return EditorSettingSource;
            }

            return UsesSharedHuggingFaceCache ? GetDefaultCacheRootSource() ?? DefaultSource : DefaultSource;
        }

        /// <summary>
        /// Gets what decides <see cref="GetDataRoot"/>: <see cref="EditorSettingSource"/>,
        /// <see cref="DataRootEnvironmentVariable"/>, or <see cref="DefaultSource"/>.
        /// </summary>
        internal static string GetDataRootSource()
        {
            if (!string.IsNullOrWhiteSpace(DataRootOverride?.Invoke()))
            {
                return EditorSettingSource;
            }

            return ReadPathVariable(DataRootEnvironmentVariable) != null ? DataRootEnvironmentVariable : DefaultSource;
        }

        /// <summary>
        /// Gets AI Model Hub's per-user folder. It holds AI Model Hub's own index and the converted models, and never
        /// Hugging Face cache content. The Editor's custom folder wins, then <c>DOJI_MODEL_HUB_DATA_ROOT</c>, then the
        /// platform default.
        /// </summary>
        public static string GetDataRoot()
        {
            var editorSetting = DataRootOverride?.Invoke();
            if (!string.IsNullOrWhiteSpace(editorSetting))
            {
                return editorSetting;
            }

            return GetDefaultDataRoot();
        }

        /// <summary>
        /// Gets the data folder without the Editor setting: <c>DOJI_MODEL_HUB_DATA_ROOT</c>, then the platform default.
        /// </summary>
        internal static string GetDefaultDataRoot()
        {
            var dataRootOverride = ReadPathVariable(DataRootEnvironmentVariable);
            if (dataRootOverride != null)
            {
                return dataRootOverride;
            }

            var platform = UnityEngine.Application.platform;
            if (!IsEditorOrDesktop(platform))
            {
                return Path.Combine(GetPersistentDataPath(), "model-hub");
            }

            if (platform is UnityEngine.RuntimePlatform.WindowsEditor or UnityEngine.RuntimePlatform.WindowsPlayer)
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    CompanyFolderName,
                    ProductFolderName);
            }

            if (platform is UnityEngine.RuntimePlatform.OSXEditor or UnityEngine.RuntimePlatform.OSXPlayer)
            {
                return Path.Combine(GetUserHome(), "Library", "Application Support", CompanyFolderName, ProductFolderName);
            }

            var cacheHome = ReadPathVariable("XDG_CACHE_HOME") ?? Path.Combine(GetUserHome(), ".cache");
            return Path.Combine(cacheHome, "doji", "model-hub");
        }

        /// <summary>
        /// Folder of converted Sentis models, shared by every project on this machine and keyed by what produced them.
        /// </summary>
        public static string GetConvertedRoot()
        {
            return Path.Combine(GetDataRoot(), "converted");
        }

        /// <summary>
        /// <c>Application.persistentDataPath</c>, read once: Unity allows reading it only on the main thread.
        /// </summary>
        private static string GetPersistentDataPath()
        {
            return _persistentDataPath ??= UnityEngine.Application.persistentDataPath;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void CaptureMainThreadPaths()
        {
            _persistentDataPath = UnityEngine.Application.persistentDataPath;
        }

        /// <summary>
        /// Serializes a repository id into its cache folder name, for example
        /// <c>julienkay/sentis-MiDaS</c> to <c>models--julienkay--sentis-MiDaS</c>.
        /// </summary>
        public static string GetRepositoryFolderName(string repository)
        {
            if (string.IsNullOrWhiteSpace(repository))
            {
                throw new ArgumentException("Repository cannot be null or whitespace.", nameof(repository));
            }

            return RepositoryTypePrefix + RepositoryIdSeparator + repository.Trim().Replace("/", RepositoryIdSeparator, StringComparison.Ordinal);
        }

        /// <summary>
        /// Gets the cache folder of one repository. It contains <c>refs</c>, <c>blobs</c>, and <c>snapshots</c>.
        /// </summary>
        public static string GetRepositoryRoot(string repository)
        {
            return Path.Combine(GetCacheRoot(), ResolveRepositoryFolderName(repository));
        }

        /// <summary>
        /// Gets the cache folder name of a repository as it is on disk, reusing an existing folder whose name differs
        /// only in letter case. Hub ids are not case-sensitive, so a manifest that writes
        /// <c>julienkay/sentis-midas</c> finds the <c>models--julienkay--sentis-MiDaS</c> folder that a download or
        /// Python created. Names are compared, not probed with <see cref="Directory.Exists"/>, so the result is the
        /// same on case-sensitive and case-insensitive file systems.
        /// </summary>
        internal static string ResolveRepositoryFolderName(string repository)
        {
            var folderName = GetRepositoryFolderName(repository);
            var cacheRoot = GetCacheRoot();
            if (!Directory.Exists(cacheRoot))
            {
                return folderName;
            }

            string caseInsensitiveMatch = null;
            try
            {
                foreach (var folder in Directory.EnumerateDirectories(cacheRoot, RepositoryTypePrefix + RepositoryIdSeparator + "*"))
                {
                    var name = Path.GetFileName(folder);
                    if (string.Equals(name, folderName, StringComparison.Ordinal))
                    {
                        return name;
                    }

                    if (caseInsensitiveMatch == null && string.Equals(name, folderName, StringComparison.OrdinalIgnoreCase))
                    {
                        caseInsensitiveMatch = name;
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Fall back to the requested spelling.
            }

            return caseInsensitiveMatch ?? folderName;
        }

        /// <summary>
        /// Gets the ref file that maps a branch or tag to a commit. Revisions with <c>/</c>, such as
        /// <c>refs/pr/1</c>, become nested folders, as in <c>huggingface_hub</c>.
        /// </summary>
        public static string GetRevisionRefPath(string repository, string revision)
        {
            return Path.Combine(GetRepositoryRoot(repository), "refs", ToSafeRelativePath(revision));
        }

        /// <summary>
        /// Gets the commit that a cached revision points at, or null when the cache has none. A ref file names the
        /// commit. Without one, a full commit hash names its snapshot folder directly, as in
        /// <c>try_to_load_from_cache</c> of <c>huggingface_hub</c>, which writes no ref for a commit hash. So a snapshot
        /// that Python downloaded at a pinned commit counts. Throws when the ref file exists but cannot be read.
        /// </summary>
        public static string GetCachedCommit(string repository, string revision)
        {
            var refPath = GetRevisionRefPath(repository, revision);
            if (File.Exists(refPath))
            {
                return File.ReadAllText(refPath).Trim();
            }

            return IsCommitHash(revision) && Directory.Exists(GetSnapshotRoot(repository, revision)) ? revision : null;
        }

        /// <summary>
        /// Whether a revision is a full commit hash: 40 lowercase hexadecimal characters, as the Hub writes them.
        /// </summary>
        public static bool IsCommitHash(string revision)
        {
            if (revision == null || revision.Length != 40)
            {
                return false;
            }

            foreach (var character in revision)
            {
                if (character is not (>= '0' and <= '9' or >= 'a' and <= 'f'))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Gets the snapshot folder of one commit.
        /// </summary>
        public static string GetSnapshotRoot(string repository, string commitHash)
        {
            return Path.Combine(GetRepositoryRoot(repository), "snapshots", SanitizePathSegment(commitHash));
        }

        /// <summary>
        /// Gets the snapshot path of one repository file at one commit.
        /// </summary>
        public static string GetSnapshotFilePath(string repository, string commitHash, string sourceFile)
        {
            return Path.Combine(GetSnapshotRoot(repository, commitHash), ToSafeRelativePath(sourceFile));
        }

        /// <summary>
        /// Gets the blob folder of one repository. Blob files are named by their etag.
        /// </summary>
        public static string GetBlobsRoot(string repository)
        {
            return Path.Combine(GetRepositoryRoot(repository), "blobs");
        }

        /// <summary>
        /// Gets the blob path for one file content, named by its etag.
        /// </summary>
        public static string GetBlobPath(string repository, string etag)
        {
            return Path.Combine(GetBlobsRoot(repository), SanitizePathSegment(NormalizeEtag(etag)));
        }

        /// <summary>
        /// Gets the lock file for one blob, under the cache's shared <c>.locks</c> folder.
        /// </summary>
        public static string GetBlobLockPath(string repository, string etag)
        {
            return Path.Combine(
                GetCacheRoot(),
                ".locks",
                ResolveRepositoryFolderName(repository),
                SanitizePathSegment(NormalizeEtag(etag)) + ".lock");
        }

        /// <summary>
        /// Gets AI Model Hub's index entry for one cached snapshot. It lives in <see cref="GetDataRoot"/>,
        /// outside the Hugging Face cache, so other tools never see it.
        /// </summary>
        public static string GetSnapshotMetadataPath(string repository, string commitHash)
        {
            return Path.Combine(
                GetDataRoot(),
                "index",
                ResolveRepositoryFolderName(repository),
                SanitizePathSegment(commitHash) + ".json");
        }

        /// <summary>
        /// Gets the lock file that guards one index entry and its snapshot writes.
        /// </summary>
        public static string GetSnapshotLockPath(string repository, string commitHash)
        {
            return GetSnapshotMetadataPath(repository, commitHash) + ".lock";
        }

        /// <summary>
        /// Removes the quotes and weak marker that HTTP etag headers carry.
        /// </summary>
        internal static string NormalizeEtag(string etag)
        {
            var value = etag?.Trim() ?? string.Empty;
            if (value.StartsWith("W/", StringComparison.Ordinal))
            {
                value = value.Substring(2);
            }

            return value.Trim('"');
        }

        private static string ReadPathVariable(string name)
        {
            return ExpandPathValue(Environment.GetEnvironmentVariable(name));
        }

        /// <summary>
        /// Turns an environment variable value into a path as <c>huggingface_hub</c> does: expands variables and a
        /// leading <c>~</c>. Returns null for an empty value.
        /// </summary>
        internal static string ExpandPathValue(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            value = Environment.ExpandEnvironmentVariables(value.Trim());
            if (value == "~" || value.StartsWith("~/", StringComparison.Ordinal) || value.StartsWith("~\\", StringComparison.Ordinal))
            {
                value = GetUserHome() + value.Substring(1);
            }

            return value;
        }

        private static string GetUserHome()
        {
            return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        private static string ToSafeRelativePath(string relativePath)
        {
            var segments = (relativePath ?? string.Empty).Trim().Split('/', '\\');
            var builder = new StringBuilder(relativePath?.Length ?? 0);
            foreach (var segment in segments)
            {
                if (segment.Length == 0 || segment == "." || segment == "..")
                {
                    continue;
                }

                if (builder.Length > 0)
                {
                    builder.Append(Path.DirectorySeparatorChar);
                }

                builder.Append(SanitizePathSegment(segment));
            }

            return builder.ToString();
        }

        private static string SanitizePathSegment(string value)
        {
            var sanitized = (value ?? string.Empty).Trim().Replace("/", "_", StringComparison.Ordinal);
            foreach (var invalidCharacter in Path.GetInvalidFileNameChars())
            {
                sanitized = sanitized.Replace(invalidCharacter, '_');
            }

            return sanitized;
        }
    }
}
