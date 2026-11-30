using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;

namespace Doji.AI.ModelHub.Editor.Tests
{
    /// <summary>
    /// Covers a Hugging Face login in the home folder used without HF_HOME while HF_HOME is set, and moving it.
    /// </summary>
    internal sealed class HuggingFaceLoginTests
    {
        private static readonly string[] Variables = { "HF_HOME", "XDG_CACHE_HOME", "HF_TOKEN", "HF_TOKEN_PATH" };
        private readonly Dictionary<string, string> _saved = new(StringComparer.Ordinal);
        private string _root;
        private string _oldHome;
        private string _newHome;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "Doji.ModelHub.HuggingFaceLoginTests", Guid.NewGuid().ToString("N"));
            foreach (var name in Variables)
            {
                _saved[name] = Environment.GetEnvironmentVariable(name);
                Environment.SetEnvironmentVariable(name, null);
            }

            var cacheHome = Path.Combine(_root, "cache");
            _oldHome = Path.Combine(cacheHome, "huggingface");
            _newHome = Path.Combine(_root, "hf");
            Environment.SetEnvironmentVariable("XDG_CACHE_HOME", cacheHome);
            Environment.SetEnvironmentVariable("HF_HOME", _newHome);
            Directory.CreateDirectory(_oldHome);
            File.WriteAllText(Path.Combine(_oldHome, "token"), "t");
            File.WriteAllText(Path.Combine(_oldHome, "stored_tokens"), "s");
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var pair in _saved)
            {
                Environment.SetEnvironmentVariable(pair.Key, pair.Value);
            }

            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, true);
            }
        }

        /// <summary>
        /// HF_HOME points to a new home and the login files are only in the old one: the login is stray, and moving it
        /// puts both files into HF_HOME, where huggingface_hub reads them.
        /// </summary>
        [Test]
        public void LoginInOldHome_IsFoundAndMoved()
        {
            var login = HuggingFaceLogin.FindStray();

            Assert.That(login, Is.Not.Null);
            Assert.That(login.From, Is.EqualTo(_oldHome));
            Assert.That(login.To, Is.EqualTo(_newHome));
            Assert.That(login.FileNames, Is.EqualTo(new[] { "token", "stored_tokens" }));

            HuggingFaceLogin.Move(login);

            Assert.That(File.ReadAllText(Path.Combine(_newHome, "token")), Is.EqualTo("t"));
            Assert.That(File.ReadAllText(Path.Combine(_newHome, "stored_tokens")), Is.EqualTo("s"));
            Assert.That(File.Exists(Path.Combine(_oldHome, "token")), Is.False);
            Assert.That(HuggingFaceLogin.FindStray(), Is.Null);
        }

        /// <summary>
        /// A login in HF_HOME is the one huggingface_hub uses, so an older one in the old home is left alone.
        /// </summary>
        [Test]
        public void LoginInNewHome_IsNotStray()
        {
            Directory.CreateDirectory(_newHome);
            File.WriteAllText(Path.Combine(_newHome, "token"), "new");

            Assert.That(HuggingFaceLogin.FindStray(), Is.Null);
        }

        /// <summary>
        /// Without HF_HOME the old home is the home in use, so nothing is stray.
        /// </summary>
        [Test]
        public void NoHfHome_IsNotStray()
        {
            Environment.SetEnvironmentVariable("HF_HOME", null);

            Assert.That(HuggingFaceLogin.FindStray(), Is.Null);
        }

        /// <summary>
        /// HF_TOKEN and HF_TOKEN_PATH decide the login themselves, so the home folder does not matter.
        /// </summary>
        [TestCase("HF_TOKEN")]
        [TestCase("HF_TOKEN_PATH")]
        public void TokenVariable_DecidesTheLogin(string variable)
        {
            Environment.SetEnvironmentVariable(variable, "x");

            Assert.That(HuggingFaceLogin.FindStray(), Is.Null);
        }
    }
}
