using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // EditImporter's "Audio" block and ImporterExport's Summary of an audio file.
    public sealed class AudioImportTests : RunFixture
    {
        const string Beep = Folder + "/Beep.wav";

        static AudioImporter Importer
        {
            get { return (AudioImporter)AssetImporter.GetAtPath(Beep); }
        }

        // A tenth of a second of a mono 16 bit tone at 22050 Hz.
        internal static void WriteWav(string asset)
        {
            const int rate = 22050;
            const int samples = rate / 10;
            using (var stream = new FileStream(DotAssetPaths.Absolute(asset), FileMode.Create))
            using (var w = new BinaryWriter(stream))
            {
                w.Write(Encoding.ASCII.GetBytes("RIFF"));
                w.Write(36 + samples * 2);
                w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                w.Write(16);
                w.Write((short)1);
                w.Write((short)1);
                w.Write(rate);
                w.Write(rate * 2);
                w.Write((short)2);
                w.Write((short)16);
                w.Write(Encoding.ASCII.GetBytes("data"));
                w.Write(samples * 2);
                for (int i = 0; i < samples; i++)
                {
                    w.Write((short)(Mathf.Sin(i * 0.125f) * 8000));
                }
            }
            AssetDatabase.ImportAsset(asset);
        }

        [SetUp]
        public void NewBeep()
        {
            WriteWav(Beep);
        }

        string Audio(string block)
        {
            return Spec("{'Targets': [{'AssetPath': '" + Beep + "', 'Audio': " + block + "}]}");
        }

        JObject AudioSummary()
        {
            return (JObject)Export("ImporterExport", Beep)["Summary"];
        }

        static string[] Planned(RunResult r)
        {
            return r.Plan.Where(p => p["Property"] != null).Select(p => (string)p["Property"]).OrderBy(p => p, System.StringComparer.Ordinal).ToArray();
        }

        [Test]
        public void SetByNameAndReadBack()
        {
            Ok("EditImporter", Audio("{'LoadType': 'streaming', 'Compression': 'Vorbis', 'Quality': 0.5, 'ForceToMono': true, 'Normalize': false,"
                + " 'LoadInBackground': true, 'Ambisonic': true, 'Preload': true, 'SampleRateSetting': 'OverrideSampleRate', 'SampleRate': 11025}") + " -apply");
            JObject s = AudioSummary();
            Assert.AreEqual("Streaming", (string)s["LoadType"]);
            Assert.AreEqual("Vorbis", (string)s["Compression"]);
            Assert.AreEqual(0.5, (double)s["Quality"]);
            Assert.AreEqual(true, (bool)s["ForceToMono"]);
            Assert.AreEqual(false, (bool)s["Normalize"]);
            Assert.AreEqual(true, (bool)s["LoadInBackground"]);
            Assert.AreEqual(true, (bool)s["Ambisonic"]);
            Assert.AreEqual(true, (bool)s["Preload"]);
            Assert.AreEqual("OverrideSampleRate", (string)s["SampleRateSetting"]);
            Assert.AreEqual(11025, (int)s["SampleRate"]);
            Assert.AreEqual(AudioClipLoadType.Streaming, Importer.defaultSampleSettings.loadType);
            Assert.IsTrue(Importer.forceToMono);
        }

        [TestCase("{'LoadType': 'Stream'}", "CompressedInMemory")]
        [TestCase("{'Compression': 'Mp4'}", "Vorbis")]
        [TestCase("{'SampleRateSetting': '2'}", "OptimizeSampleRate")]
        [TestCase("{'Quality': 50}", "0 to 1")]
        [TestCase("{'ForceToMono': 'yes'}", "ForceToMono")]
        [TestCase("{'Loop': true}", "LoadType")]
        [TestCase("{'SampleRateSetting': 'PreserveSampleRate', 'SampleRate': 8000}", "OverrideSampleRate")]
        [TestCase("{'SampleRate': 8000}", "OverrideSampleRate")]
        [TestCase("{'Platforms': {'Andriod': {'Quality': 0.1}}}", "Android")]
        [TestCase("{'Platforms': {'Server': {'Quality': 0.1}}}", "Standalone")]
        [TestCase("{'Platforms': {'Android': {'ForceToMono': true}}}", "LoadType")]
        [TestCase("{'Platforms': {'Android': {'LoadType': 'Stream'}}}", "Streaming")]
        public void AWrongValueIsNamedWithTheValidOnes(string block, string named)
        {
            string meta = Text(Beep + ".meta");
            RunResult r = Run("EditImporter", Audio(block) + " -apply");
            Assert.AreNotEqual(0, r.ExitCode);
            StringAssert.Contains(named, string.Join("\n", r.Lines.ToArray()));
            Assert.AreEqual(meta, Text(Beep + ".meta"));
        }

        [Test]
        public void APlatformOverrideIsSetAndRemoved()
        {
            Ok("EditImporter", Audio("{'Platforms': {'Android': {'LoadType': 'CompressedInMemory', 'Compression': 'ADPCM'}}}") + " -apply");
            Assert.IsTrue(Importer.ContainsSampleSettingsOverride("Android"));
            Assert.AreEqual(AudioCompressionFormat.ADPCM, Importer.GetOverrideSampleSettings("Android").compressionFormat);
            var android = (JObject)AudioSummary()["Platforms"]["Android"];
            Assert.AreEqual("ADPCM", (string)android["Compression"]);
            string spec = Audio("{'Platforms': {'Android': {'Override': false}}}");
            Assert.AreEqual(new[] { "Audio.Platforms.Android" }, Planned(Ok("EditImporter", spec)));
            Ok("EditImporter", spec + " -apply");
            Assert.IsFalse(Importer.ContainsSampleSettingsOverride("Android"));
            Assert.IsNull(AudioSummary()["Platforms"]);
        }

        [Test]
        public void ASummaryFedBackChangesNothing()
        {
            Ok("EditImporter", Audio("{'Quality': 0.7, 'SampleRateSetting': 'OverrideSampleRate', 'SampleRate': 8000,"
                + " 'Platforms': {'Android': {'Quality': 0.3}, 'iPhone': {'LoadType': 'Streaming'}}}") + " -apply");
            JObject summary = AudioSummary();
            Assert.AreEqual(2, ((JObject)summary["Platforms"]).Count, summary.ToString());
            string meta = Text(Beep + ".meta");
            RunResult r = Ok("EditImporter", Audio(summary.ToString(Formatting.None)));
            Assert.IsEmpty(r.Plan, new JArray(r.Plan.ToArray()).ToString());
            Ok("EditImporter", Audio(summary.ToString(Formatting.None)) + " -apply");
            Assert.AreEqual(meta, Text(Beep + ".meta"));
        }

        [Test]
        public void ADryRunPlansAndARerunLeavesTheFile()
        {
            string meta = Text(Beep + ".meta");
            string spec = Audio("{'LoadType': 'Streaming', 'Normalize': false}");
            RunResult dry = Ok("EditImporter", spec);
            Assert.AreEqual(new[] { "Audio.LoadType", "Audio.Normalize" }, Planned(dry));
            JObject load = dry.Plan.First(p => (string)p["Property"] == "Audio.LoadType");
            Assert.AreEqual("DecompressOnLoad", (string)load["Before"]);
            Assert.AreEqual("Streaming", (string)load["After"]);
            Assert.AreEqual(meta, Text(Beep + ".meta"));
            Assert.AreEqual(AudioClipLoadType.DecompressOnLoad, Importer.defaultSampleSettings.loadType);
            Ok("EditImporter", spec + " -apply");
            meta = Text(Beep + ".meta");
            Assert.IsEmpty(Ok("EditImporter", spec + " -apply").Outputs);
            Assert.AreEqual(meta, Text(Beep + ".meta"));
        }

        [Test]
        public void AFolderGivesItsAudioFilesOnly()
        {
            WritePng(Folder + "/Fence.png");
            RunResult r = Ok("EditImporter", Spec("{'Targets': [{'AssetPaths': ['" + Folder + "'], 'Audio': {'ForceToMono': true}}]}"));
            Assert.AreEqual(new[] { Beep }, r.Plan.Where(p => p["Property"] != null).Select(p => (string)p["Target"]).ToArray());
        }

        [Test]
        public void BothBlocksInOneTargetAreRefused()
        {
            RunResult r = Run("EditImporter", Spec("{'Targets': [{'AssetPath': '" + Beep + "', 'Audio': {}, 'Texture': {}}]}"));
            Assert.AreEqual(2, r.ExitCode);
            StringAssert.Contains("a target of its own", string.Join("\n", r.Lines.ToArray()));
        }
    }
}
