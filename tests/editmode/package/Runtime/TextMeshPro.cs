#if !DOTASSET_REAL_TMP
using UnityEngine;

namespace TMPro
{
    // Stands in for TextMeshPro in a project without it, with its names and the fields that matter here.
    [ExecuteAlways]
    public abstract class TMP_Text : MonoBehaviour
    {
        [SerializeField] protected string m_text;
        [SerializeField] protected TMP_FontAsset m_fontAsset;

        void Awake()
        {
            var settings = Resources.Load<TMP_Settings>("TMP Settings");
            if (m_fontAsset == null && settings != null)
            {
                m_fontAsset = settings.Font;
            }
        }
    }

    public sealed class TextMeshPro : TMP_Text
    {
    }
}
#endif
