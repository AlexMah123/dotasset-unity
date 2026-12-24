using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace DotAsset
{
    // Applies a material block, shared by EditMaterial and CreateAsset:
    //   "Shader": "Universal Render Pipeline/Lit" or a shader asset path
    //   "Parent": "Assets/Materials/Base.mat" makes it a variant, null detaches it
    //   "Properties": {"_BaseColor": [1, 0, 0, 1], "_Smoothness": 0.4, "_BaseMap": "Assets/T.png",
    //                  "_DetailMap": {"Texture": "Assets/D.png", "Scale": [4, 4], "Offset": [0, 0]}}
    //   "RevertProperties": ["_BaseColor"]       variant overrides to drop
    //   "EnableKeywords": [...], "DisableKeywords": [...]
    //   "RenderQueue": 2450 (-1 is the shader's queue), "EnableInstancing", "DoubleSidedGI", "GlobalIlluminationFlags"
    //   "RemoveStaleProperties": true            drops saved values the shader does not declare
    public static class MaterialWriter
    {
        public static readonly string[] Keys =
        {
            "Shader", "Parent", "Properties", "RevertProperties", "EnableKeywords", "DisableKeywords", "RenderQueue",
            "EnableInstancing", "DoubleSidedGI", "GlobalIlluminationFlags", "RemoveStaleProperties",
        };

        static readonly string[] KeywordLists = { "m_InvalidKeywords", "m_ValidKeywords" };
        static readonly string[] SavedGroups = { "m_SavedProperties.m_TexEnvs", "m_SavedProperties.m_Floats", "m_SavedProperties.m_Colors", "m_SavedProperties.m_Ints" };

        // path names the material in a warning, a new one has no asset path yet.
        public static bool Apply(Material mat, JToken block, List<string> errors, RunLog log, string path = null)
        {
            try
            {
                return ApplyBlock(mat, block, errors, log, path ?? mat.name);
            }
            catch (SpecValueException e)
            {
                // "RenderQueue": "high" and the like. The caller's snapshot undoes what was set before it.
                errors.Add(e.Message);
                return false;
            }
        }

        // Lets the shader's editor bring the material in order: URP Lit copies _BaseColor into _Color, Standard sets
        // the render queue from the surface type. Unity does it on its own at the first property read after an import
        // or a save, too late: the dry run does not know it, or what it changes is left unsaved. So nothing may read a
        // property of the asset after its save, a reader takes a copy as MaterialExport does.
        static void Validate(Material mat, string path, RunLog log)
        {
            Editor editor = null;
            try
            {
                editor = Editor.CreateEditor(mat);
                var materialEditor = editor as MaterialEditor;
                if (materialEditor != null && materialEditor.customShaderGUI != null)
                {
                    materialEditor.customShaderGUI.ValidateMaterial(mat);
                }
            }
            catch (Exception e)
            {
                log.Warn(path + ": the editor of shader " + mat.shader.name + " failed to validate the material: " + e.Message);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(editor);
            }
        }

        static object Held(Material mat, string name)
        {
            int index = mat.shader.FindPropertyIndex(name);
            switch (mat.shader.GetPropertyType(index))
            {
                case ShaderPropertyType.Color:
                    return mat.GetColor(name);
                case ShaderPropertyType.Vector:
                    return mat.GetVector(name);
                case ShaderPropertyType.Float:
                case ShaderPropertyType.Range:
                    return mat.GetFloat(name);
                case ShaderPropertyType.Texture:
                    return mat.GetTexture(name);
                default:
                    return mat.GetInteger(name);
            }
        }

        static bool ApplyBlock(Material mat, JToken block, List<string> errors, RunLog log, string path)
        {
            int before = errors.Count;

            // Shapes first, so a malformed value fails this material instead of throwing out of the run.
            foreach (string key in new[] { "EnableKeywords", "DisableKeywords", "RevertProperties" })
            {
                JToken list = Json.Get(block, key);
                if (list != null && list.Type != JTokenType.Null && (!(list is JArray) || ((JArray)list).Any(t => t.Type != JTokenType.String)))
                {
                    errors.Add(key + " is an array of strings");
                    return false;
                }
            }
            JToken parentValue = Json.Get(block, "Parent");
            if (parentValue != null && parentValue.Type != JTokenType.Null && parentValue.Type != JTokenType.String)
            {
                errors.Add("Parent is a material path or null");
                return false;
            }
            JToken shaderValue = Json.Get(block, "Shader");
            if (shaderValue != null && shaderValue.Type != JTokenType.Null && shaderValue.Type != JTokenType.String)
            {
                errors.Add("Shader is a shader name or path");
                return false;
            }

            if (Json.Has(block, "Shader"))
            {
                string shaderName = Json.Str(block, "Shader");
                Shader shader = shaderName.StartsWith("Assets/", StringComparison.Ordinal) || shaderName.StartsWith("Packages/", StringComparison.Ordinal)
                    ? AssetDatabase.LoadAssetAtPath<Shader>(shaderName)
                    : Shader.Find(shaderName);
                if (shader == null)
                {
                    errors.Add("Shader: no shader '" + shaderName + "'" + AssetScan.Waiting(shaderName));
                    return false;
                }
                if (mat.shader != shader)
                {
                    mat.shader = shader;
                    log.Info("shader set to " + shader.name);
                }
            }

            if (Json.Get(block, "Parent") != null)
            {
                JToken parentToken = Json.Get(block, "Parent");
                if (parentToken.Type == JTokenType.Null)
                {
                    mat.parent = null;
                }
                else
                {
                    var parent = AssetDatabase.LoadAssetAtPath<Material>((string)parentToken);
                    if (parent == null)
                    {
                        errors.Add("Parent: no material at " + parentToken + AssetScan.Waiting((string)parentToken));
                        return false;
                    }
                    if (parent == mat)
                    {
                        errors.Add("Parent: a material cannot be its own parent");
                        return false;
                    }
                    mat.parent = parent;
                }
            }

            Shader s = mat.shader;
            var asked = new Dictionary<string, object>();
            var properties = Json.Obj(block, "Properties");
            if (properties != null)
            {
                if (s == null)
                {
                    errors.Add("Properties: the material has no shader");
                    return false;
                }
                // A validation still waiting from the import runs here, not in the middle of the values below.
                mat.HasProperty("_Color");
                foreach (var kv in properties)
                {
                    int index = s.FindPropertyIndex(kv.Key);
                    if (index < 0)
                    {
                        errors.Add("Properties: shader " + s.name + " has no property '" + kv.Key + "'. Properties: " + string.Join(", ", PropertyNames(s).ToArray()));
                        return false;
                    }
                    string error = SetProperty(mat, kv.Key, s.GetPropertyType(index), kv.Value);
                    if (error != null)
                    {
                        errors.Add("Properties." + kv.Key + ": " + error);
                        return false;
                    }
                    asked[kv.Key] = null;
                }
            }

            var revert = Json.Get(block, "RevertProperties") as JArray;
            if (revert != null)
            {
                if (mat.parent == null)
                {
                    errors.Add("RevertProperties: the material is not a variant");
                    return false;
                }
                // An override of a property the shader no longer has can be dropped too.
                var known = PropertyNames(s).Union(SavedNames(mat)).ToList();
                foreach (JToken name in revert)
                {
                    if (!known.Contains((string)name))
                    {
                        errors.Add("RevertProperties: " + (s != null ? "shader " + s.name : "the material") + " has no property '" + name + "'. Properties: " + string.Join(", ", known.ToArray()));
                        return false;
                    }
                    mat.RevertPropertyOverride((string)name);
                }
            }

            if (properties != null || revert != null)
            {
                foreach (string name in asked.Keys.ToList())
                {
                    asked[name] = Held(mat, name);
                }
                Validate(mat, path, log);
                foreach (var kv in asked)
                {
                    object now = Held(mat, kv.Key);
                    if (!Equals(kv.Value, now))
                    {
                        log.Warn(path + ": Unity replaced " + kv.Key + " while saving, asked for " + kv.Value + ", now " + now
                            + ". The shader's validation sets it, under URP write the property it copies from, e.g. _BaseColor for _Color");
                    }
                }
            }

            // Keywords and render queue come after the validation, which would put them back.

            // One the shader does not declare is still set: the material may get another shader, or the pass comes from a
            // fallback. But a misspelled one must not pass for a change.
            var declared = new HashSet<string>(s != null ? s.keywordSpace.keywordNames : new string[0]);
            foreach (string kw in Strings(block, "EnableKeywords"))
            {
                if (!declared.Contains(kw))
                {
                    log.Warn(path + ": shader " + (s != null ? s.name : "(none)") + " does not declare the keyword '" + kw + "', enabled all the same. ShaderExport lists the keywords");
                }
                mat.EnableKeyword(kw);
            }
            var disable = Strings(block, "DisableKeywords").ToList();
            var held = KeywordStrings(mat);
            foreach (string kw in disable)
            {
                if (!declared.Contains(kw) && !held.Contains(kw) && !mat.IsKeywordEnabled(kw))
                {
                    log.Warn(path + ": neither the material nor shader " + (s != null ? s.name : "(none)") + " knows the keyword '" + kw + "', nothing to disable");
                }
                mat.DisableKeyword(kw);
            }
            if (disable.Count > 0)
            {
                // Keywords the shader does not declare live in their own list and survive DisableKeyword.
                DropKeywordStrings(mat, disable);
            }

            if (Json.Has(block, "RenderQueue"))
            {
                int queue = Json.Int(block, "RenderQueue", -1);
                if (queue < -1 || queue > 5000)
                {
                    errors.Add("RenderQueue: " + queue + " is outside -1..5000");
                    return false;
                }
                mat.renderQueue = queue;
            }
            if (Json.Has(block, "EnableInstancing"))
            {
                mat.enableInstancing = Json.Bool(block, "EnableInstancing", false);
            }
            if (Json.Has(block, "DoubleSidedGI"))
            {
                mat.doubleSidedGI = Json.Bool(block, "DoubleSidedGI", false);
            }
            if (Json.Has(block, "GlobalIlluminationFlags"))
            {
                MaterialGlobalIlluminationFlags gi;
                string text = Json.Str(block, "GlobalIlluminationFlags");
                if (!EnumNames.TryParse(text, out gi))
                {
                    errors.Add("GlobalIlluminationFlags: '" + text + "' is not one of " + string.Join(", ", Enum.GetNames(typeof(MaterialGlobalIlluminationFlags))));
                    return false;
                }
                mat.globalIlluminationFlags = gi;
            }

            if (Json.Bool(block, "RemoveStaleProperties", false) && s != null)
            {
                int removed = RemoveStale(mat, s);
                log.Info("removed " + removed + " stale saved propert" + (removed == 1 ? "y" : "ies"));
            }
            return errors.Count == before;
        }

        static IEnumerable<string> Strings(JToken block, string key)
        {
            var array = Json.Get(block, key) as JArray;
            if (array == null)
            {
                return Enumerable.Empty<string>();
            }
            return array.Select(t => (string)t).Where(t => !string.IsNullOrEmpty(t));
        }

        static string SetProperty(Material mat, string name, ShaderPropertyType type, JToken value)
        {
            switch (type)
            {
                case ShaderPropertyType.Color:
                {
                    Color c;
                    if (!ValueCodec.TryColor(value, out c))
                    {
                        return "expects [r, g, b, a] or \"#RRGGBB(AA)\", got " + ValueCodec.Show(value);
                    }
                    mat.SetColor(name, c);
                    return null;
                }
                case ShaderPropertyType.Vector:
                {
                    float[] f;
                    if (!ValueCodec.Floats(value, 4, out f))
                    {
                        return "expects [x, y, z, w], got " + ValueCodec.Show(value);
                    }
                    mat.SetVector(name, new Vector4(f[0], f[1], f[2], f[3]));
                    return null;
                }
                case ShaderPropertyType.Float:
                case ShaderPropertyType.Range:
                {
                    double d;
                    if (!Json.TryDouble(value, out d))
                    {
                        return "expects a number, got " + ValueCodec.Show(value);
                    }
                    mat.SetFloat(name, (float)d);
                    return null;
                }
                case ShaderPropertyType.Texture:
                {
                    JToken texToken = value;
                    if (value is JObject && (Json.Get(value, "Texture") != null || Json.Has(value, "Scale") || Json.Has(value, "Offset")))
                    {
                        string strays = Json.UnknownKeys(value, "Texture", "Scale", "Offset");
                        if (strays != null)
                        {
                            return strays;
                        }
                        texToken = Json.Get(value, "Texture");
                        float[] f;
                        if (Json.Has(value, "Scale"))
                        {
                            if (!ValueCodec.Floats(Json.Get(value, "Scale"), 2, out f))
                            {
                                return "Scale expects [x, y]";
                            }
                            mat.SetTextureScale(name, new Vector2(f[0], f[1]));
                        }
                        if (Json.Has(value, "Offset"))
                        {
                            if (!ValueCodec.Floats(Json.Get(value, "Offset"), 2, out f))
                            {
                                return "Offset expects [x, y]";
                            }
                            mat.SetTextureOffset(name, new Vector2(f[0], f[1]));
                        }
                        if (!Json.Has(value, "Texture") && Json.Get(value, "Texture") == null)
                        {
                            return null;
                        }
                    }
                    string error;
                    var texture = ObjectRefs.Resolve(texToken, typeof(Texture), RefScope.None, out error) as Texture;
                    if (error != null)
                    {
                        return error;
                    }
                    mat.SetTexture(name, texture);
                    return null;
                }
                default:
                {
                    double d;
                    if (!Json.TryDouble(value, out d) || Math.Floor(d) != d)
                    {
                        return "expects an integer, got " + ValueCodec.Show(value);
                    }
                    mat.SetInteger(name, (int)d);
                    return null;
                }
            }
        }

        static IEnumerable<string> PropertyNames(Shader shader)
        {
            return shader == null ? Enumerable.Empty<string>() : Enumerable.Range(0, shader.GetPropertyCount()).Select(shader.GetPropertyName);
        }

        // The properties the material's file holds a value for, a variant's are its overrides.
        static IEnumerable<string> SavedNames(Material mat)
        {
            var so = new SerializedObject(mat);
            foreach (string group in SavedGroups)
            {
                SerializedProperty array = so.FindProperty(group);
                for (int i = 0; array != null && i < array.arraySize; i++)
                {
                    SerializedProperty first = array.GetArrayElementAtIndex(i).FindPropertyRelative("first");
                    if (first != null)
                    {
                        yield return first.stringValue;
                    }
                }
            }
        }

        // The keywords in the material's saved lists, the ones its shader does not declare included.
        static HashSet<string> KeywordStrings(Material mat)
        {
            var names = new HashSet<string>();
            var so = new SerializedObject(mat);
            foreach (string field in KeywordLists)
            {
                SerializedProperty array = so.FindProperty(field);
                for (int i = 0; array != null && i < array.arraySize; i++)
                {
                    names.Add(array.GetArrayElementAtIndex(i).stringValue);
                }
            }
            return names;
        }

        static void DropKeywordStrings(Material mat, List<string> names)
        {
            var so = new SerializedObject(mat);
            bool changed = false;
            foreach (string field in KeywordLists)
            {
                SerializedProperty array = so.FindProperty(field);
                if (array == null || !array.isArray)
                {
                    continue;
                }
                for (int i = array.arraySize - 1; i >= 0; i--)
                {
                    if (names.Contains(array.GetArrayElementAtIndex(i).stringValue))
                    {
                        array.DeleteArrayElementAtIndex(i);
                        changed = true;
                    }
                }
            }
            // Before 2021.2 keywords were one space-separated string.
            SerializedProperty legacy = so.FindProperty("m_ShaderKeywords");
            if (legacy != null && legacy.propertyType == SerializedPropertyType.String)
            {
                var kept = legacy.stringValue.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Where(k => !names.Contains(k)).ToArray();
                legacy.stringValue = string.Join(" ", kept);
                changed = true;
            }
            if (changed)
            {
                so.ApplyModifiedPropertiesWithoutUndo();
            }
        }

        static int RemoveStale(Material mat, Shader shader)
        {
            var declared = new HashSet<string>(Enumerable.Range(0, shader.GetPropertyCount()).Select(shader.GetPropertyName));
            var so = new SerializedObject(mat);
            int removed = 0;
            foreach (string group in SavedGroups)
            {
                SerializedProperty array = so.FindProperty(group);
                if (array == null || !array.isArray)
                {
                    continue;
                }
                for (int i = array.arraySize - 1; i >= 0; i--)
                {
                    SerializedProperty first = array.GetArrayElementAtIndex(i).FindPropertyRelative("first");
                    if (first != null && !declared.Contains(first.stringValue))
                    {
                        array.DeleteArrayElementAtIndex(i);
                        removed++;
                    }
                }
            }
            so.ApplyModifiedPropertiesWithoutUndo();
            return removed;
        }
    }
}
