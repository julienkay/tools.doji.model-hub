using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Doji.AI.ModelHub.Editor
{
    /// <summary>
    /// A Hugging Face login in the home folder that applies without <c>HF_HOME</c> while <c>HF_HOME</c> is set: programs that read
    /// <c>HF_HOME</c>, such as Python's <c>huggingface_hub</c>, look for the token in the new home and are not logged in.
    /// </summary>
    internal sealed class StrayHuggingFaceLogin
    {
        public StrayHuggingFaceLogin(string from, string to, IReadOnlyList<string> fileNames)
        {
            From = from;
            To = to;
            FileNames = fileNames;
        }

        /// <summary>
        /// The folder that holds the login: the home without <c>HF_HOME</c>.
        /// </summary>
        public string From { get; }

        /// <summary>
        /// The home in use, where <c>huggingface_hub</c> looks for the login.
        /// </summary>
        public string To { get; }

        /// <summary>
        /// The login files in <see cref="From"/>: <c>token</c> and <c>stored_tokens</c>.
        /// </summary>
        public IReadOnlyList<string> FileNames { get; }
    }

    /// <summary>
    /// Finds and moves the Hugging Face login files, which <c>huggingface_hub</c> keeps in the Hugging Face home folder.
    /// AI Model Hub reads no token itself.
    /// </summary>
    internal static class HuggingFaceLogin
    {
        /// <summary>
        /// The files <c>hf auth login</c> writes into the home folder.
        /// </summary>
        internal static readonly string[] FileNames = { "token", "stored_tokens" };

        private const string TokenPathEnvironmentVariable = "HF_TOKEN_PATH";
        private const string TokenEnvironmentVariable = "HF_TOKEN";

        /// <summary>
        /// The login in the home folder that applies without <c>HF_HOME</c>, or null when there is none to move: the home is the fallback home, the new
        /// home has a login of its own, or <c>HF_TOKEN</c> or <c>HF_TOKEN_PATH</c> decides the login instead.
        /// </summary>
        public static StrayHuggingFaceLogin FindStray(IEnvironmentVariables environment = null)
        {
            var env = environment ?? CacheFolders.Environment;
            if (!string.IsNullOrWhiteSpace(env.GetInProcess(TokenEnvironmentVariable)) ||
                !string.IsNullOrWhiteSpace(env.GetInProcess(TokenPathEnvironmentVariable)))
            {
                return null;
            }

            return FindStray(CachePaths.GetFallbackHuggingFaceHome(), CachePaths.GetHuggingFaceHome());
        }

        /// <summary>
        /// The login in <paramref name="from"/> when <paramref name="to"/> has none, else null.
        /// </summary>
        public static StrayHuggingFaceLogin FindStray(string from, string to)
        {
            if (SamePath(from, to) || FileNames.Any(name => File.Exists(Path.Combine(to, name))))
            {
                return null;
            }

            var present = FileNames.Where(name => File.Exists(Path.Combine(from, name))).ToArray();
            return present.Length == 0 ? null : new StrayHuggingFaceLogin(from, to, present);
        }

        /// <summary>
        /// Moves the login files into the home in use. Never replaces a file there.
        /// </summary>
        public static void Move(StrayHuggingFaceLogin login)
        {
            Directory.CreateDirectory(login.To);
            foreach (var name in login.FileNames)
            {
                var target = Path.Combine(login.To, name);
                if (!File.Exists(target))
                {
                    File.Move(Path.Combine(login.From, name), target);
                }
            }
        }

        private static bool SamePath(string left, string right)
        {
            var comparison = Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return string.Equals(
                Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                comparison);
        }
    }
}
