using UnityEngine;

namespace DotAsset.Tests
{
    // The manual's loot list.
    public class LootTable : ScriptableObject
    {
        public System.Collections.Generic.List<Entry> entries = new System.Collections.Generic.List<Entry>();

        [System.Serializable]
        public class Entry
        {
            public ItemDefinition item;
            public int weight;
        }
    }
}
