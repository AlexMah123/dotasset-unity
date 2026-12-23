using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Search;

namespace DotAsset.Tests
{
    // A script reload can hang Unity 6.3 while its search index is updated, so a --serve host starts none.
    public sealed class HostSearchIndexTests
    {
        static readonly Type Init = typeof(SearchService).Assembly.GetType("UnityEditor.Search.SearchInit");
        EditorApplication.CallbackFunction calls;
        bool started;

        [SetUp]
        public void Keep()
        {
            calls = EditorApplication.delayCall;
            started = SessionState.GetBool(HostSearchIndex.StartedKey, false);
        }

        [TearDown]
        public void Restore()
        {
            EditorApplication.delayCall = calls;
            SessionState.SetBool(HostSearchIndex.StartedKey, started);
        }

        // What Unity does after it started and after every domain reload.
        static bool UnityPlansTheIndex()
        {
            Init.GetMethod("ScheduleIndexationOnStartup", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).Invoke(null, null);
            return Planned();
        }

        static bool Planned()
        {
            return EditorApplication.delayCall != null && EditorApplication.delayCall.GetInvocationList().Any(d => d.Method.Name == "IndexationOnStartup");
        }

        [Test]
        public void AHostDoesNotStartTheIndex()
        {
#if UNITY_6000_3_OR_NEWER
            Assert.IsNotNull(Init, "Unity starts its search index in another way now, see HostSearchIndex");
#else
            if (Init == null)
            {
                HostSearchIndex.DoNotStart();
                Assert.Ignore("this Unity version starts no search index by itself");
            }
#endif
            SessionState.SetBool(HostSearchIndex.StartedKey, false);
            Assert.IsTrue(UnityPlansTheIndex(), "Unity starts its search index in another way now, see HostSearchIndex");
            HostSearchIndex.DoNotStart();
            Assert.IsFalse(Planned(), "the first update would start the index");
            Assert.IsFalse(UnityPlansTheIndex(), "a domain reload would start the index");
        }
    }
}
