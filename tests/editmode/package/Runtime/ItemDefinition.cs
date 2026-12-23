using UnityEngine;

namespace DotAsset.Tests
{
    // The manual's item.
    public class ItemDefinition : ScriptableObject
    {
        public string displayName;
        public int damage;
        public Sprite icon;
        public string[] tags;
    }
}
