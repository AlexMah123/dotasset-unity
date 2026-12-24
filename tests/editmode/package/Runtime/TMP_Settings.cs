#if !DOTASSET_REAL_TMP
using UnityEngine;

namespace TMPro
{
    public sealed class TMP_Settings : ScriptableObject
    {
        [SerializeField] TMP_FontAsset m_defaultFontAsset;

        public TMP_FontAsset Font
        {
            get { return m_defaultFontAsset; }
            set { m_defaultFontAsset = value; }
        }
    }
}
#endif
