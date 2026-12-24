using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DotAsset.Tests
{
    // A Unity without a window plays no sound. EditorUtility.audioMasterMute is a preference of the user, shared by every
    // project and editor on the computer, so muting must leave the saved value alone.
    public sealed class SilentRunTests
    {
        const string Preference = "AudioMasterMute";

        [Test]
        public void AUnityWithoutAWindowIsMuted()
        {
            if (!Application.isBatchMode || !string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable("DOTASSET_SILENT")))
            {
                Assert.Ignore("needs a Unity started with -batchmode and without DOTASSET_SILENT");
            }
            Assert.IsTrue(EditorUtility.audioMasterMute);
        }

        [TestCase("1", true, true)]
        [TestCase("1", false, true)]
        [TestCase("0", true, false)]
        [TestCase("0", false, false)]
        [TestCase(null, true, true)]
        [TestCase(null, false, false)]
        [TestCase("", true, true)]
        [TestCase("", false, false)]
        [TestCase("yes", true, false)]
        [TestCase("yes", false, false)]
        public void WhoIsMuted(string variable, bool batchMode, bool muted)
        {
            Assert.AreEqual(muted, SilentRuns.Wanted(variable, batchMode));
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void TheSavedPreferenceStays(bool saved, bool value)
        {
            bool muted = EditorUtility.audioMasterMute;
            bool had = EditorPrefs.HasKey(Preference);
            bool before = EditorPrefs.GetBool(Preference, false);
            try
            {
                EditorUtility.audioMasterMute = false;
                Put(saved, value);
                SilentRuns.Mute();
                Assert.IsTrue(EditorUtility.audioMasterMute);
                Assert.AreEqual(saved, EditorPrefs.HasKey(Preference));
                Assert.AreEqual(value, EditorPrefs.GetBool(Preference, false));
            }
            finally
            {
                EditorUtility.audioMasterMute = muted;
                Put(had, before);
            }
        }

        static void Put(bool saved, bool value)
        {
            if (saved)
            {
                EditorPrefs.SetBool(Preference, value);
            }
            else
            {
                EditorPrefs.DeleteKey(Preference);
            }
        }
    }
}
