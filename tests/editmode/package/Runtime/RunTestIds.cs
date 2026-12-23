using System;
using System.Collections.Generic;
using UnityEngine;

namespace DotAsset.Tests
{
    // Gives every entry without an id one, as many games' data assets do.
    public class RunTestIds : ScriptableObject
    {
        [Serializable]
        public class Entry
        {
            public string id;
            public string name;
            public Stats stats;
        }

        [Serializable]
        public class Stats
        {
            public int cost;
            public int rank;
        }

        public List<Entry> entries = new List<Entry>();

        void OnValidate()
        {
            for (int i = 0; i < entries.Count; i++)
            {
                if (string.IsNullOrEmpty(entries[i].id))
                {
                    entries[i].id = "id-" + entries[i].name;
                }
                entries[i].stats.rank = i + 1;
                entries[i].stats.cost = Mathf.Min(entries[i].stats.cost, 100);
            }
        }
    }
}
