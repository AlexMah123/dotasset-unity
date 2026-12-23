using UnityEngine;

namespace DotAsset.Tests
{
    // The values of RunTestHidden in an asset.
    public class RunTestHiddenAsset : ScriptableObject
    {
        public RunTestHiddenData data = new RunTestHiddenData();

        void OnValidate()
        {
            data.Limit();
        }
    }
}
