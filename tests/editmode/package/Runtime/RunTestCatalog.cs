using System;
using UnityEngine;

namespace DotAsset.Tests
{
    [Serializable]
    public struct RunTestInner
    {
        public int a;
    }

    [Serializable]
    public struct RunTestStruct
    {
        public RunTestInner inner;
        public string b;
    }

    // One field of each kind TypeCatalogExport lists differently.
    public class RunTestCatalog : ScriptableObject
    {
        [Tooltip("How many")] public int count;
        public TextAnchor anchor;
        public int[] list;
        public RunTestStruct data;
    }
}
