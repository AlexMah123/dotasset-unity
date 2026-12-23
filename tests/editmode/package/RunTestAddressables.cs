using System;
using System.Collections.Generic;
using UnityEngine;

namespace DotAsset.Tests
{
    // The fields DotAsset reads from Addressables' settings and from a group of it. No test project has the package.
    public class RunTestAddressables : ScriptableObject
    {
        public List<ScriptableObject> m_GroupAssets = new List<ScriptableObject>();
        public List<Entry> m_SerializeEntries = new List<Entry>();

        [Serializable]
        public class Entry
        {
            public string m_GUID;
        }
    }
}
