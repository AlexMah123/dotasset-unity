using UnityEngine;

namespace DotAsset.Tests
{
    // What a button calls in UnityEventTests.
    public class RunTestButton : MonoBehaviour
    {
        public int fired;

        public void Fire()
        {
            fired++;
        }
    }
}
