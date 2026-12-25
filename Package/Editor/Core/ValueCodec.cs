using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DotAsset
{
    public sealed class ReadOptions
    {
        public RefScope Scope = RefScope.None;
        public int MaxArray = 100;
        public int MaxString = 4000;
        public int MaxDepth = 12;

        public static ReadOptions FromArgs(RunArgs args, RefScope scope)
        {
            return new ReadOptions
            {
                Scope = scope ?? RefScope.None,
                MaxArray = args.GetInt("maxarray", 100),
                MaxString = args.GetInt("maxstring", 4000),
            };
        }

        public static readonly ReadOptions Unbounded = new ReadOptions { MaxArray = int.MaxValue, MaxString = int.MaxValue };

        // Small enough that a dry run's plan stays short. For showing a value only: two values that differ past what
        // it reads look the same, ValueCodec.FirstDifference compares them.
        public static ReadOptions ForPlan(RefScope scope)
        {
            return ForPlan(scope, null);
        }

        // -maxarray and -maxstring of the run show more, or less.
        internal static ReadOptions ForPlan(RefScope scope, PlanLength shown)
        {
            return new ReadOptions
            {
                Scope = scope ?? RefScope.None,
                MaxArray = shown == null ? 20 : shown.Items,
                MaxString = shown == null ? 200 : shown.Chars,
                MaxDepth = 4,
            };
        }
    }

    // The items of a list and the characters of a string a dry run's plan shows.
    sealed class PlanLength
    {
        public int Items;
        public int Chars;
    }

    public sealed class WriteContext
    {
        public RefScope Scope = RefScope.None;
        // Record undo for scene edits so a failed or dry run can be reverted, and an applied one undone by hand.
        public bool UseUndo;
        // Set while a value goes into something just made: a new asset, list element or [SerializeReference] instance.
        // What it holds before the write is a class's own value or a copy of the neighbor, a key left out does not keep it.
        internal bool Fresh;
        public readonly List<string> Errors = new List<string>();
        // When set, a successful write adds {"Property", "Before", "After"} for each value it changed.
        public List<JObject> Changes;
        // How much of a value Changes shows, null for the usual.
        internal PlanLength Shown;

        public void Fail(SerializedProperty prop, string message)
        {
            Errors.Add((prop != null ? prop.propertyPath + ": " : string.Empty) + message);
        }
    }

    // SerializedProperty <-> JSON. One format for every export and every edit, so an export reads back as a spec.
    //   numbers, bools, strings      as JSON, a whole number past 2^53 as text
    //   enums                        the name, or the integer value when no single name matches (flags)
    //   Vector2/3/4, Rect, Color     [x, y, ...], colors also take "#RRGGBB" or "#RRGGBBAA"
    //   Quaternion                   [x, y, z, w] on export, a write takes 4 numbers, or 3 as Euler degrees
    //   Bounds                       {"Center": [..], "Extents": [..]}
    //   object references            see ObjectRefs
    //   arrays and lists             JSON arrays, longer than MaxArray end with {"$truncated": <total>}
    //   structs and plain classes    objects of their fields, a write patches only the fields given
    //   [SerializeReference]         {"$type": "<assembly> <type>", fields...}, null for none
    //   AnimationCurve               {"Keys": [{"Time","Value","InTangent","OutTangent"}], "PreWrap", "PostWrap"}, keys as in a clip
    //   Gradient                     {"Mode", "ColorSpace", "Colors": [[t, r, g, b]], "Alphas": [[t, a]]}
    public static class ValueCodec
    {
        // SerializedPropertyType.RenderingLayerMask, which 2022.3 does not have.
        const int RenderingLayerMaskType = 26;

        // 2^53. JavaScript and other readers hold a JSON number as a double, which rounds whole numbers past it.
        const long MaxExact = 9007199254740992;

        // A whole number as every export and plan prints it.
        internal static JValue Whole(long value)
        {
            return value > MaxExact || value < -MaxExact ? new JValue(value.ToString(CultureInfo.InvariantCulture)) : new JValue(value);
        }

        // ------------------------------------------------------------------ read

        public static JToken Read(SerializedProperty prop, ReadOptions opt, int depth = 0)
        {
            if (depth > opt.MaxDepth)
            {
                return new JObject { ["$truncated"] = "depth" };
            }
            switch (prop.propertyType)
            {
                case SerializedPropertyType.Integer:
                    if (prop.numericType == SerializedPropertyNumericType.UInt64)
                    {
                        return prop.ulongValue > MaxExact ? new JValue(prop.ulongValue.ToString(CultureInfo.InvariantCulture)) : new JValue(prop.ulongValue);
                    }
                    return Whole(prop.longValue);
                case SerializedPropertyType.Boolean:
                    return new JValue(prop.boolValue);
                case SerializedPropertyType.Float:
                    return prop.numericType == SerializedPropertyNumericType.Double ? new JValue(prop.doubleValue) : new JValue(Json.F(prop.floatValue));
                case SerializedPropertyType.String:
                    string s = prop.stringValue ?? string.Empty;
                    if (s.Length > opt.MaxString)
                    {
                        return s.Substring(0, opt.MaxString) + "...[truncated, " + s.Length + " chars]";
                    }
                    return s;
                case SerializedPropertyType.Color:
                    Color c = prop.colorValue;
                    return Json.Array(c.r, c.g, c.b, c.a);
                case SerializedPropertyType.ObjectReference:
                    if (ObjectRefs.IsMissing(prop))
                    {
                        return new JObject { ["Missing"] = true };
                    }
                    return ObjectRefs.Write(prop.objectReferenceValue, opt.Scope);
                case SerializedPropertyType.LayerMask:
                    return new JValue(prop.intValue);
                case SerializedPropertyType.Enum:
                    return ReadEnum(prop);
                case SerializedPropertyType.Vector2:
                    Vector2 v2 = prop.vector2Value;
                    return Json.Array(v2.x, v2.y);
                case SerializedPropertyType.Vector3:
                    Vector3 v3 = prop.vector3Value;
                    return Json.Array(v3.x, v3.y, v3.z);
                case SerializedPropertyType.Vector4:
                    Vector4 v4 = prop.vector4Value;
                    return Json.Array(v4.x, v4.y, v4.z, v4.w);
                case SerializedPropertyType.Rect:
                    Rect r = prop.rectValue;
                    return Json.Array(r.x, r.y, r.width, r.height);
                case SerializedPropertyType.ArraySize:
                    return new JValue(prop.intValue);
                case SerializedPropertyType.Character:
                    return ((char)prop.intValue).ToString();
                case SerializedPropertyType.AnimationCurve:
                    return ReadCurve(prop.animationCurveValue);
                case SerializedPropertyType.Bounds:
                    Bounds b = prop.boundsValue;
                    return new JObject { ["Center"] = Json.Array(b.center.x, b.center.y, b.center.z), ["Extents"] = Json.Array(b.extents.x, b.extents.y, b.extents.z) };
                case SerializedPropertyType.Gradient:
                    return ReadGradient(prop.gradientValue);
                case SerializedPropertyType.Quaternion:
                    Quaternion q = prop.quaternionValue;
                    return Json.Array(q.x, q.y, q.z, q.w);
                case SerializedPropertyType.ExposedReference:
                    return ObjectRefs.Write(prop.exposedReferenceValue, opt.Scope);
                case SerializedPropertyType.FixedBufferSize:
                    return new JValue(prop.intValue);
                case SerializedPropertyType.Vector2Int:
                    Vector2Int v2i = prop.vector2IntValue;
                    return new JArray(v2i.x, v2i.y);
                case SerializedPropertyType.Vector3Int:
                    Vector3Int v3i = prop.vector3IntValue;
                    return new JArray(v3i.x, v3i.y, v3i.z);
                case SerializedPropertyType.RectInt:
                    RectInt ri = prop.rectIntValue;
                    return new JArray(ri.x, ri.y, ri.width, ri.height);
                case SerializedPropertyType.BoundsInt:
                    BoundsInt bi = prop.boundsIntValue;
                    return new JObject { ["Position"] = new JArray(bi.position.x, bi.position.y, bi.position.z), ["Size"] = new JArray(bi.size.x, bi.size.y, bi.size.z) };
                case SerializedPropertyType.Hash128:
                    return prop.hash128Value.ToString();
                case SerializedPropertyType.ManagedReference:
                    return ReadManaged(prop, opt, depth);
                case SerializedPropertyType.Generic:
                    return ReadGeneric(prop, opt, depth);
                default:
                    // Newer property kinds, e.g. RenderingLayerMask in Unity 6, are unsigned bit masks.
                    if ((int)prop.propertyType == RenderingLayerMaskType)
                    {
                        return new JValue(prop.uintValue);
                    }
                    if (prop.hasChildren)
                    {
                        return ReadChildren(prop, opt, depth);
                    }
                    return new JObject { ["$unsupported"] = prop.propertyType.ToString() };
            }
        }

        static JToken ReadEnum(SerializedProperty prop)
        {
            int index = prop.enumValueIndex;
            string[] names = prop.enumNames;
            if (index >= 0 && index < names.Length)
            {
                return names[index];
            }
            return new JValue(prop.intValue);
        }

        static JToken ReadGeneric(SerializedProperty prop, ReadOptions opt, int depth)
        {
            if (prop.isArray)
            {
                int size = prop.arraySize;
                var array = new JArray();
                int n = Math.Min(size, opt.MaxArray);
                for (int i = 0; i < n; i++)
                {
                    array.Add(Read(prop.GetArrayElementAtIndex(i), opt, depth + 1));
                }
                if (size > n)
                {
                    array.Add(new JObject { ["$truncated"] = size });
                }
                return array;
            }
            if (prop.isFixedBuffer)
            {
                var array = new JArray();
                for (int i = 0; i < prop.fixedBufferSize; i++)
                {
                    array.Add(Read(prop.GetFixedBufferElementAtIndex(i), opt, depth + 1));
                }
                return array;
            }
            return ReadChildren(prop, opt, depth);
        }

        static JObject ReadChildren(SerializedProperty prop, ReadOptions opt, int depth)
        {
            var obj = new JObject();
            if (!prop.hasChildren)
            {
                return obj;
            }
            SerializedProperty child = prop.Copy();
            SerializedProperty end = prop.GetEndProperty();
            if (!child.Next(true))
            {
                return obj;
            }
            while (!SerializedProperty.EqualContents(child, end))
            {
                if (child.depth != prop.depth + 1)
                {
                    break;
                }
                obj[child.name] = Read(child, opt, depth + 1);
                if (!child.Next(false))
                {
                    break;
                }
            }
            return obj;
        }

        static JToken ReadManaged(SerializedProperty prop, ReadOptions opt, int depth)
        {
            string typename = prop.managedReferenceFullTypename;
            if (string.IsNullOrEmpty(typename))
            {
                return JValue.CreateNull();
            }
            JObject fields = ReadChildren(prop, opt, depth);
            fields.AddFirst(new JProperty("$type", typename));
            return fields;
        }

        static JObject ReadCurve(AnimationCurve curve)
        {
            var keys = new JArray();
            if (curve != null)
            {
                Keyframe[] frames = curve.keys;
                for (int i = 0; i < frames.Length; i++)
                {
                    keys.Add(ReadKey(curve, frames[i], i));
                }
            }
            return new JObject
            {
                ["Keys"] = keys,
                ["PreWrap"] = curve != null ? curve.preWrapMode.ToString() : "ClampForever",
                ["PostWrap"] = curve != null ? curve.postWrapMode.ToString() : "ClampForever",
            };
        }

        // A key of a curve value and of a clip's curve. Tangent modes only when a side is not Free or the tangents are
        // broken, weights only on a weighted key.
        internal static JObject ReadKey(AnimationCurve curve, Keyframe k, int index)
        {
            var obj = new JObject
            {
                ["Time"] = Json.F(k.time),
                ["Value"] = Json.F(k.value),
                ["InTangent"] = Json.F(k.inTangent),
                ["OutTangent"] = Json.F(k.outTangent),
            };
            AnimationUtility.TangentMode left = AnimationUtility.GetKeyLeftTangentMode(curve, index);
            AnimationUtility.TangentMode right = AnimationUtility.GetKeyRightTangentMode(curve, index);
            bool broken = AnimationUtility.GetKeyBroken(curve, index);
            if (left != AnimationUtility.TangentMode.Free || right != AnimationUtility.TangentMode.Free || broken)
            {
                obj["InMode"] = left.ToString();
                obj["OutMode"] = right.ToString();
                if (broken)
                {
                    obj["Broken"] = true;
                }
            }
            if (k.weightedMode != WeightedMode.None)
            {
                obj["WeightedMode"] = k.weightedMode.ToString();
                obj["InWeight"] = Json.F(k.inWeight);
                obj["OutWeight"] = Json.F(k.outWeight);
            }
            return obj;
        }

        static JObject ReadGradient(Gradient g)
        {
            var colors = new JArray();
            var alphas = new JArray();
            if (g != null)
            {
                foreach (GradientColorKey k in g.colorKeys)
                {
                    colors.Add(Json.Array(k.time, k.color.r, k.color.g, k.color.b));
                }
                foreach (GradientAlphaKey k in g.alphaKeys)
                {
                    alphas.Add(Json.Array(k.time, k.alpha));
                }
            }
            return new JObject
            {
                ["Mode"] = g != null ? g.mode.ToString() : "Blend",
                ["ColorSpace"] = (g != null ? g.colorSpace : ColorSpace.Uninitialized).ToString(),
                ["Colors"] = colors,
                ["Alphas"] = alphas,
            };
        }

        // ------------------------------------------------------------------ compare

        // The path of the first value that differs between two SerializedObjects of one target, at or below the given
        // property, null when none does. Compares everything: whole arrays and strings, every depth, references by
        // the object they point at. Only the branches that differ are walked.
        public static string FirstDifference(SerializedProperty a, SerializedProperty b)
        {
            return FirstDifference(a, b, new HashSet<long>());
        }

        static string FirstDifference(SerializedProperty a, SerializedProperty b, HashSet<long> seen)
        {
            // DataEquals leaves the class of a [SerializeReference] value out, here and in every struct and list around
            // one. So where such a value can be, equal data is only a first answer and the walk goes on.
            bool sameData = SerializedProperty.DataEquals(a, b);
            if (sameData && !CanHoldManagedReference(a))
            {
                return null;
            }
            if (a.propertyPath != b.propertyPath || a.propertyType != b.propertyType)
            {
                return a.propertyPath;
            }
            switch (a.propertyType)
            {
                case SerializedPropertyType.Generic:
                    break;
                case SerializedPropertyType.ManagedReference:
                    // With equal data another id alone is the same value, held by a new instance.
                    if (a.managedReferenceFullTypename != b.managedReferenceFullTypename || (!sameData && a.managedReferenceId != b.managedReferenceId))
                    {
                        return a.propertyPath;
                    }
                    if (!seen.Add(a.managedReferenceId))
                    {
                        // Instances may point at each other in a circle, this one is being compared already.
                        return null;
                    }
                    break;
                case SerializedPropertyType.Float:
                case SerializedPropertyType.Color:
                case SerializedPropertyType.Vector2:
                case SerializedPropertyType.Vector3:
                case SerializedPropertyType.Vector4:
                case SerializedPropertyType.Rect:
                case SerializedPropertyType.Bounds:
                case SerializedPropertyType.Quaternion:
                case SerializedPropertyType.AnimationCurve:
                case SerializedPropertyType.Gradient:
                    // Their data can differ where the value does not: 0 and -0, the weights of a curve key that uses none.
                    return SameNumbers(Read(a, ReadOptions.Unbounded), Read(b, ReadOptions.Unbounded)) ? null : a.propertyPath;
                default:
                    return a.propertyPath;
            }
            SerializedProperty childA = a.Copy();
            SerializedProperty childB = b.Copy();
            if (a.isArray)
            {
                // items, items.Array, items.Array.size, then the items. The depth of items.Array is that of items.
                childA.Next(true);
                childB.Next(true);
                childA.Next(true);
                childB.Next(true);
                int size = a.arraySize;
                if (size != b.arraySize)
                {
                    return childA.propertyPath;
                }
                for (int i = 0; i < size; i++)
                {
                    childA.Next(false);
                    childB.Next(false);
                    string path = FirstDifference(childA, childB, seen);
                    if (path != null)
                    {
                        return path;
                    }
                }
                return null;
            }
            bool any = false;
            bool inA = childA.Next(true) && childA.depth > a.depth;
            bool inB = childB.Next(true) && childB.depth > b.depth;
            while (inA && inB)
            {
                any = true;
                string path = FirstDifference(childA, childB, seen);
                if (path != null)
                {
                    return path;
                }
                inA = childA.Next(false) && childA.depth > a.depth;
                inB = childB.Next(false) && childB.depth > b.depth;
            }
            return sameData || (any && inA == inB) ? null : a.propertyPath;
        }

        // False for a plain value and a list of plain values, so a long list of numbers is not walked.
        static bool CanHoldManagedReference(SerializedProperty prop)
        {
            if (prop.isArray && prop.propertyType == SerializedPropertyType.Generic)
            {
                if (prop.arraySize == 0)
                {
                    return false;
                }
                prop = prop.GetArrayElementAtIndex(0);
            }
            return prop.propertyType == SerializedPropertyType.Generic || prop.propertyType == SerializedPropertyType.ManagedReference;
        }

        // JToken.DeepEquals takes numbers closer than about 2e-15 for equal, 0 and 1e-20 are two values here.
        static bool SameNumbers(JToken a, JToken b)
        {
            if (a.Type == JTokenType.Float && b.Type == JTokenType.Float)
            {
                return ((double)a).Equals((double)b);
            }
            var listA = a as JContainer;
            var listB = b as JContainer;
            if (listA == null || listB == null)
            {
                return JToken.DeepEquals(a, b);
            }
            return listA.Type == listB.Type && listA.Count == listB.Count && listA.Children().Zip(listB.Children(), SameNumbers).All(same => same);
        }

        // The part of a long string that starts shortly before the given character. It ends like a shortened
        // string, so a spec that feeds it back is refused.
        public static string Excerpt(string s, int at, int length)
        {
            int start = Math.Min(Math.Max(0, at - 20), s.Length);
            return "[from character " + start + "]..." + s.Substring(start, Math.Min(length, s.Length - start)) + "...[truncated, " + s.Length + " chars]";
        }

        // ------------------------------------------------------------------ write

        // Writes a JSON value into the property. Returns false and records why in wc.Errors when it cannot.
        public static bool Write(SerializedProperty prop, JToken value, WriteContext wc)
        {
            int before = wc.Errors.Count;
            bool fresh = wc.Fresh;
            try
            {
                WriteInner(prop, value, wc);
            }
            catch (Exception e)
            {
                wc.Fail(prop, e.Message);
            }
            finally
            {
                wc.Fresh = fresh;
            }
            return wc.Errors.Count == before;
        }

        static void WriteInner(SerializedProperty prop, JToken value, WriteContext wc)
        {
            if (value == null)
            {
                wc.Fail(prop, "no value");
                return;
            }
            switch (prop.propertyType)
            {
                case SerializedPropertyType.Integer:
                {
                    double d;
                    string digits;
                    if (!Json.TryDouble(value, out d) || Math.Floor(d) != d || !TryDigits(value, out digits))
                    {
                        wc.Fail(prop, "expects an integer, got " + Show(value));
                        return;
                    }
                    string range = digits != null && Is64(prop.numericType) ? OutOfRangeExact(prop.numericType, digits) : OutOfRange(prop.numericType, value, d);
                    if (range != null)
                    {
                        wc.Fail(prop, range);
                        return;
                    }
                    if (prop.numericType == SerializedPropertyNumericType.UInt64)
                    {
                        prop.ulongValue = digits != null ? ulong.Parse(digits, CultureInfo.InvariantCulture) : (ulong)d;
                    }
                    else
                    {
                        prop.longValue = digits != null ? long.Parse(digits, CultureInfo.InvariantCulture) : (long)d;
                    }
                    return;
                }
                case SerializedPropertyType.Boolean:
                    if (value.Type == JTokenType.Boolean)
                    {
                        prop.boolValue = (bool)value;
                        return;
                    }
                    if (value.Type == JTokenType.Integer)
                    {
                        prop.boolValue = (long)value != 0;
                        return;
                    }
                    if (value.Type == JTokenType.String)
                    {
                        // Prefab override values come as Unity's raw strings, "0" and "1".
                        string b = ((string)value).Trim();
                        if (b == "0" || b == "1" || string.Equals(b, "true", StringComparison.OrdinalIgnoreCase) || string.Equals(b, "false", StringComparison.OrdinalIgnoreCase))
                        {
                            prop.boolValue = b == "1" || string.Equals(b, "true", StringComparison.OrdinalIgnoreCase);
                            return;
                        }
                    }
                    wc.Fail(prop, "expects true or false, got " + Show(value));
                    return;
                case SerializedPropertyType.Float:
                {
                    double d;
                    if (!Json.TryDouble(value, out d))
                    {
                        wc.Fail(prop, "expects a number, got " + Show(value));
                        return;
                    }
                    if (prop.numericType == SerializedPropertyNumericType.Double)
                    {
                        prop.doubleValue = d;
                    }
                    else
                    {
                        // A finite number past float's range would turn into infinity
                        if (!double.IsInfinity(d) && Math.Abs(d) > float.MaxValue)
                        {
                            wc.Fail(prop, Show(value) + " is out of range for a float");
                            return;
                        }
                        prop.floatValue = (float)d;
                    }
                    return;
                }
                case SerializedPropertyType.String:
                    if (value.Type == JTokenType.Null)
                    {
                        prop.stringValue = string.Empty;
                        return;
                    }
                    if (value.Type == JTokenType.Object || value.Type == JTokenType.Array)
                    {
                        wc.Fail(prop, "expects a string, got " + value.Type);
                        return;
                    }
                    if (value.Type == JTokenType.String && TruncatedString.IsMatch((string)value))
                    {
                        // An export cut this string at -maxstring. Writing it back would cut the field for good.
                        wc.Fail(prop, "this string was truncated on export, re-export with a higher -maxstring or write the full text");
                        return;
                    }
                    prop.stringValue = value.Type == JTokenType.String ? (string)value : value.ToString(Newtonsoft.Json.Formatting.None);
                    return;
                case SerializedPropertyType.Color:
                {
                    Color c;
                    if (!TryColor(value, out c))
                    {
                        wc.Fail(prop, "expects [r, g, b, a] or \"#RRGGBB(AA)\", got " + Show(value));
                        return;
                    }
                    prop.colorValue = c;
                    return;
                }
                case SerializedPropertyType.ObjectReference:
                    WriteObjectReference(prop, value, wc);
                    return;
                case SerializedPropertyType.LayerMask:
                    WriteLayerMask(prop, value, wc);
                    return;
                case SerializedPropertyType.Enum:
                    WriteEnum(prop, value, wc);
                    return;
                case SerializedPropertyType.Vector2:
                {
                    float[] f;
                    if (!Floats(value, 2, out f))
                    {
                        wc.Fail(prop, "expects [x, y], got " + Show(value));
                        return;
                    }
                    prop.vector2Value = new Vector2(f[0], f[1]);
                    return;
                }
                case SerializedPropertyType.Vector3:
                {
                    float[] f;
                    if (!Floats(value, 3, out f))
                    {
                        wc.Fail(prop, "expects [x, y, z], got " + Show(value));
                        return;
                    }
                    prop.vector3Value = new Vector3(f[0], f[1], f[2]);
                    return;
                }
                case SerializedPropertyType.Vector4:
                {
                    float[] f;
                    if (!Floats(value, 4, out f))
                    {
                        wc.Fail(prop, "expects [x, y, z, w], got " + Show(value));
                        return;
                    }
                    prop.vector4Value = new Vector4(f[0], f[1], f[2], f[3]);
                    return;
                }
                case SerializedPropertyType.Rect:
                {
                    float[] f;
                    if (!Floats(value, 4, out f))
                    {
                        wc.Fail(prop, "expects [x, y, width, height], got " + Show(value));
                        return;
                    }
                    prop.rectValue = new Rect(f[0], f[1], f[2], f[3]);
                    return;
                }
                case SerializedPropertyType.ArraySize:
                case SerializedPropertyType.FixedBufferSize:
                {
                    double d;
                    if (!Json.TryDouble(value, out d) || d < 0 || Math.Floor(d) != d || d > int.MaxValue)
                    {
                        wc.Fail(prop, "expects a size, a whole number from 0 to " + int.MaxValue + ", got " + Show(value));
                        return;
                    }
                    prop.intValue = (int)d;
                    return;
                }
                case SerializedPropertyType.Character:
                {
                    string s = value.Type == JTokenType.String ? (string)value : null;
                    if (s != null && s.Length == 1)
                    {
                        prop.intValue = s[0];
                        return;
                    }
                    double d;
                    if (s == null && Json.TryDouble(value, out d) && Math.Floor(d) == d && d >= char.MinValue && d <= char.MaxValue)
                    {
                        prop.intValue = (int)d;
                        return;
                    }
                    wc.Fail(prop, "expects a one-character string or a character code from 0 to 65535, got " + Show(value));
                    return;
                }
                case SerializedPropertyType.AnimationCurve:
                {
                    AnimationCurve curve;
                    string error;
                    bool oldNames;
                    if (!TryCurve(value, wc.Fresh ? null : prop.animationCurveValue, out curve, out oldNames, out error))
                    {
                        wc.Fail(prop, error);
                        return;
                    }
                    if (oldNames && RunLog.Current != null)
                    {
                        RunLog.Current.Warn(prop.propertyPath + ": the curve keys In and Out are now named InTangent and OutTangent, the old names will be removed");
                    }
                    prop.animationCurveValue = curve;
                    return;
                }
                case SerializedPropertyType.Bounds:
                {
                    string strays = Json.UnknownKeys(value, "Center", "Extents");
                    if (strays != null)
                    {
                        wc.Fail(prop, strays);
                        return;
                    }
                    float[] center, extents;
                    if (!Floats(Json.Get(value, "Center"), 3, out center) || !Floats(Json.Get(value, "Extents"), 3, out extents))
                    {
                        wc.Fail(prop, "expects {\"Center\": [x, y, z], \"Extents\": [x, y, z]}, got " + Show(value));
                        return;
                    }
                    prop.boundsValue = new Bounds(new Vector3(center[0], center[1], center[2]), new Vector3(extents[0], extents[1], extents[2]) * 2f);
                    return;
                }
                case SerializedPropertyType.Gradient:
                {
                    Gradient g;
                    string error;
                    if (!TryGradient(value, wc.Fresh ? null : prop.gradientValue, out g, out error))
                    {
                        wc.Fail(prop, error);
                        return;
                    }
                    prop.gradientValue = g;
                    return;
                }
                case SerializedPropertyType.Quaternion:
                {
                    var arr = value as JArray;
                    float[] f;
                    if (arr != null && arr.Count == 3 && Floats(value, 3, out f))
                    {
                        prop.quaternionValue = Quaternion.Euler(f[0], f[1], f[2]);
                        return;
                    }
                    if (Floats(value, 4, out f))
                    {
                        prop.quaternionValue = new Quaternion(f[0], f[1], f[2], f[3]);
                        return;
                    }
                    wc.Fail(prop, "expects [x, y, z, w], or [x, y, z] Euler degrees, got " + Show(value));
                    return;
                }
                case SerializedPropertyType.ExposedReference:
                {
                    string error;
                    Object target = ObjectRefs.Resolve(value, typeof(Object), wc.Scope, out error);
                    if (error != null)
                    {
                        wc.Fail(prop, error);
                        return;
                    }
                    prop.exposedReferenceValue = target;
                    return;
                }
                case SerializedPropertyType.Vector2Int:
                {
                    int[] n;
                    if (!Ints(value, 2, out n))
                    {
                        wc.Fail(prop, "expects [x, y] integers, got " + Show(value));
                        return;
                    }
                    prop.vector2IntValue = new Vector2Int(n[0], n[1]);
                    return;
                }
                case SerializedPropertyType.Vector3Int:
                {
                    int[] n;
                    if (!Ints(value, 3, out n))
                    {
                        wc.Fail(prop, "expects [x, y, z] integers, got " + Show(value));
                        return;
                    }
                    prop.vector3IntValue = new Vector3Int(n[0], n[1], n[2]);
                    return;
                }
                case SerializedPropertyType.RectInt:
                {
                    int[] n;
                    if (!Ints(value, 4, out n))
                    {
                        wc.Fail(prop, "expects [x, y, width, height] integers, got " + Show(value));
                        return;
                    }
                    prop.rectIntValue = new RectInt(n[0], n[1], n[2], n[3]);
                    return;
                }
                case SerializedPropertyType.BoundsInt:
                {
                    string strays = Json.UnknownKeys(value, "Position", "Size");
                    if (strays != null)
                    {
                        wc.Fail(prop, strays);
                        return;
                    }
                    int[] p, s;
                    if (!Ints(Json.Get(value, "Position"), 3, out p) || !Ints(Json.Get(value, "Size"), 3, out s))
                    {
                        wc.Fail(prop, "expects {\"Position\": [x, y, z], \"Size\": [x, y, z]}, got " + Show(value));
                        return;
                    }
                    prop.boundsIntValue = new BoundsInt(new Vector3Int(p[0], p[1], p[2]), new Vector3Int(s[0], s[1], s[2]));
                    return;
                }
                case SerializedPropertyType.Hash128:
                    if (value.Type != JTokenType.String || !System.Text.RegularExpressions.Regex.IsMatch((string)value, "^[0-9a-fA-F]{32}$"))
                    {
                        wc.Fail(prop, "expects a 32-digit hex string, got " + Show(value));
                        return;
                    }
                    prop.hash128Value = Hash128.Parse((string)value);
                    return;
                case SerializedPropertyType.ManagedReference:
                    WriteManaged(prop, value, wc);
                    return;
                case SerializedPropertyType.Generic:
                    WriteGeneric(prop, value, wc);
                    return;
                default:
                    if ((int)prop.propertyType == RenderingLayerMaskType)
                    {
                        int bits;
                        double d;
                        if (!TryBits(value, out bits) || !Json.TryDouble(value, out d) || d < 0)
                        {
                            wc.Fail(prop, "expects an unsigned mask, a whole number from 0 to 4294967295, got " + Show(value));
                            return;
                        }
                        prop.uintValue = unchecked((uint)bits);
                        return;
                    }
                    if (prop.hasChildren && value.Type == JTokenType.Object)
                    {
                        WriteChildren(prop, (JObject)value, wc);
                        return;
                    }
                    wc.Fail(prop, "cannot write a " + prop.propertyType + " property");
                    return;
            }
        }

        static void WriteObjectReference(SerializedProperty prop, JToken value, WriteContext wc)
        {
            Type expected = FieldTypes.ObjectReferenceType(prop);
            string error;
            Object target = ObjectRefs.Resolve(value, expected, wc.Scope, out error);
            if (error != null)
            {
                wc.Fail(prop, error);
                return;
            }
            prop.objectReferenceValue = target;
            if (prop.objectReferenceValue != target)
            {
                wc.Fail(prop, "Unity refused " + (target != null ? target.GetType().Name + " '" + target.name + "'" : "null") + " for this " + prop.type + " field");
            }
        }

        static void WriteLayerMask(SerializedProperty prop, JToken value, WriteContext wc)
        {
            int bits;
            if (value.Type == JTokenType.Integer && TryBits(value, out bits))
            {
                prop.intValue = bits;
                return;
            }
            var names = value as JArray;
            if (value.Type == JTokenType.String)
            {
                names = new JArray(((string)value).Split(new[] { ',', '|' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()));
            }
            if (names == null)
            {
                wc.Fail(prop, "expects a 32-bit mask integer or a list of layer names, got " + Show(value));
                return;
            }
            int mask = 0;
            foreach (JToken n in names)
            {
                string layerName = (string)n;
                if (layerName == "Everything")
                {
                    mask = ~0;
                    continue;
                }
                if (layerName == "Nothing")
                {
                    continue;
                }
                int layer = LayerMask.NameToLayer(layerName);
                if (layer < 0)
                {
                    wc.Fail(prop, "no layer named '" + layerName + "'");
                    return;
                }
                mask |= 1 << layer;
            }
            prop.intValue = mask;
        }

        static void WriteEnum(SerializedProperty prop, JToken value, WriteContext wc)
        {
            string[] names = prop.enumNames;
            string[] display = prop.enumDisplayNames;
            int bits;
            if (value.Type == JTokenType.Integer && TryBits(value, out bits))
            {
                prop.intValue = bits;
                return;
            }
            if (value.Type != JTokenType.String)
            {
                wc.Fail(prop, "expects an enum name or integer value, got " + Show(value));
                return;
            }
            string text = ((string)value).Trim();
            int index = Array.FindIndex(names, n => string.Equals(n, text, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                index = Array.FindIndex(display, n => string.Equals(n, text, StringComparison.OrdinalIgnoreCase));
            }
            if (index >= 0)
            {
                prop.enumValueIndex = index;
                return;
            }

            // Flags: "A|B" or "A, B", resolved through the C# enum when the field has one.
            Type enumType = FieldTypes.Of(prop);
            if (enumType != null && enumType.IsEnum && (text.IndexOf('|') >= 0 || text.IndexOf(',') >= 0))
            {
                long combined = 0;
                foreach (string part in text.Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string p = part.Trim();
                    string match = Enum.GetNames(enumType).FirstOrDefault(n => string.Equals(n, p, StringComparison.OrdinalIgnoreCase));
                    if (match == null)
                    {
                        wc.Fail(prop, "'" + p + "' is not a " + enumType.Name + ". Options: " + string.Join(", ", names));
                        return;
                    }
                    combined |= Convert.ToInt64(Enum.Parse(enumType, match), CultureInfo.InvariantCulture);
                }
                prop.longValue = combined;
                return;
            }
            int asInt;
            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out asInt))
            {
                prop.intValue = asInt;
                return;
            }
            wc.Fail(prop, "'" + text + "' is not an option. Options: " + string.Join(", ", names));
        }

        static void WriteGeneric(SerializedProperty prop, JToken value, WriteContext wc)
        {
            if (prop.isArray)
            {
                var array = value as JArray;
                if (array == null)
                {
                    wc.Fail(prop, "expects an array, got " + Show(value));
                    return;
                }
                if (array.Any(e => e is JObject && Json.Has(e, "$truncated")))
                {
                    wc.Fail(prop, "this array was truncated on export, write the full array or use ArrayOps");
                    return;
                }
                int oldSize = prop.arraySize;
                bool fresh = wc.Fresh;
                prop.arraySize = array.Count;
                for (int i = 0; i < array.Count; i++)
                {
                    SerializedProperty element = prop.GetArrayElementAtIndex(i);
                    if (i >= oldSize && element.propertyType == SerializedPropertyType.ManagedReference)
                    {
                        // A grown [SerializeReference] array repeats the last reference. A new slot must not share it.
                        element.managedReferenceValue = null;
                    }
                    wc.Fresh = fresh || i >= oldSize;
                    if (!Write(element, array[i], wc))
                    {
                        return;
                    }
                }
                return;
            }
            if (prop.isFixedBuffer)
            {
                var array = value as JArray;
                if (array == null || array.Count != prop.fixedBufferSize)
                {
                    wc.Fail(prop, "expects an array of exactly " + prop.fixedBufferSize + " values");
                    return;
                }
                for (int i = 0; i < array.Count; i++)
                {
                    if (!Write(prop.GetFixedBufferElementAtIndex(i), array[i], wc))
                    {
                        return;
                    }
                }
                return;
            }
            var obj = value as JObject;
            if (obj == null)
            {
                wc.Fail(prop, "expects an object of fields (" + string.Join(", ", ChildNames(prop).Take(12)) + "), got " + Show(value));
                return;
            }
            WriteChildren(prop, obj, wc);
        }

        static void WriteChildren(SerializedProperty prop, JObject obj, WriteContext wc)
        {
            foreach (var kv in obj)
            {
                if (kv.Key.StartsWith("$", StringComparison.Ordinal))
                {
                    continue;
                }
                SerializedProperty child = prop.FindPropertyRelative(kv.Key);
                if (child == null)
                {
                    wc.Fail(prop, "has no field '" + kv.Key + "'. Fields: " + string.Join(", ", ChildNames(prop).Take(20)));
                    return;
                }
                if (!Write(child, kv.Value, wc))
                {
                    return;
                }
            }
        }

        static void WriteManaged(SerializedProperty prop, JToken value, WriteContext wc)
        {
            if (value.Type == JTokenType.Null)
            {
                prop.managedReferenceValue = null;
                return;
            }
            var obj = value as JObject;
            if (obj == null)
            {
                wc.Fail(prop, "a [SerializeReference] field takes null or {\"$type\": ..., fields}, got " + Show(value));
                return;
            }
            string typeName = Json.Str(obj, "$type");
            string current = prop.managedReferenceFullTypename;
            if (typeName != null && !SameManagedType(typeName, current))
            {
                string error;
                Type t = TypeResolver.Find(typeName, null, out error);
                if (t == null)
                {
                    wc.Fail(prop, error);
                    return;
                }
                if (typeof(Object).IsAssignableFrom(t) || t.IsAbstract || t.IsValueType || t.IsGenericTypeDefinition)
                {
                    wc.Fail(prop, t.FullName + " cannot be stored in a [SerializeReference] field");
                    return;
                }
                object instance = t.GetConstructor(Type.EmptyTypes) != null
                    ? Activator.CreateInstance(t)
                    : System.Runtime.Serialization.FormatterServices.GetUninitializedObject(t);
                prop.managedReferenceValue = instance;
                wc.Fresh = true;
                // The new instance's fields only show up as child properties after a round trip through the object.
                // This applies the instance early. Callers hold the target in a session, a snapshot or an undo group,
                // so a later failure still leaves nothing changed.
                string path = prop.propertyPath;
                SerializedObject so = prop.serializedObject;
                PropertyIO.Commit(so, wc.UseUndo);
                so.Update();
                prop = so.FindProperty(path);
                if (prop == null)
                {
                    wc.Fail(null, path + ": lost after assigning the new instance");
                    return;
                }
            }
            else if (typeName == null && string.IsNullOrEmpty(current))
            {
                wc.Fail(prop, "the field is null, give \"$type\" to create an instance");
                return;
            }
            WriteChildren(prop, obj, wc);
        }

        static bool SameManagedType(string given, string current)
        {
            if (string.IsNullOrEmpty(current))
            {
                return false;
            }
            if (given == current)
            {
                return true;
            }
            // "Assembly-CSharp MyGame.Weapon" against "MyGame.Weapon" or "Weapon"
            string currentType = current.IndexOf(' ') >= 0 ? current.Substring(current.IndexOf(' ') + 1) : current;
            string givenType = given.IndexOf(' ') >= 0 ? given.Substring(given.IndexOf(' ') + 1) : given;
            return currentType == givenType || currentType.EndsWith("." + givenType, StringComparison.Ordinal);
        }

        public static IEnumerable<string> ChildNames(SerializedProperty prop)
        {
            if (!prop.hasChildren)
            {
                yield break;
            }
            SerializedProperty child = prop.Copy();
            SerializedProperty end = prop.GetEndProperty();
            if (!child.Next(true))
            {
                yield break;
            }
            while (!SerializedProperty.EqualContents(child, end) && child.depth == prop.depth + 1)
            {
                yield return child.name;
                if (!child.Next(false))
                {
                    yield break;
                }
            }
        }

        // ------------------------------------------------------------------ helpers

        static readonly System.Text.RegularExpressions.Regex TruncatedString =
            new System.Text.RegularExpressions.Regex(@"\.\.\.\[truncated, \d+ chars\]$", System.Text.RegularExpressions.RegexOptions.Compiled);

        static bool Is64(SerializedPropertyNumericType type)
        {
            return type == SerializedPropertyNumericType.Int64 || type == SerializedPropertyNumericType.UInt64
                || type == SerializedPropertyNumericType.Unknown;
        }

        // The digits of a whole number given as a JSON integer or as text, null for another number, which only a double
        // holds. False for text with a fraction, which a double would round away past 2^53.
        static bool TryDigits(JToken value, out string digits)
        {
            digits = null;
            decimal number;
            if (value.Type == JTokenType.Integer)
            {
                digits = value.ToString(Newtonsoft.Json.Formatting.None);
            }
            else if (value.Type == JTokenType.String && decimal.TryParse((string)value, NumberStyles.Float, CultureInfo.InvariantCulture, out number))
            {
                if (decimal.Truncate(number) != number)
                {
                    return false;
                }
                digits = number == 0 ? "0" : number.ToString("0", CultureInfo.InvariantCulture);
            }
            return true;
        }

        // Whole numbers can exceed what a double holds exactly, so 64-bit fields compare the digits themselves.
        static string OutOfRangeExact(SerializedPropertyNumericType type, string digits)
        {
            if (type == SerializedPropertyNumericType.UInt64)
            {
                ulong u;
                return ulong.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out u) ? null : digits + " is outside the UInt64 range";
            }
            long l;
            return long.TryParse(digits, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out l) ? null : digits + " is outside the Int64 range";
        }

        // An int field must not silently wrap: 3000000000 into an int, or -1 into a uint, is refused.
        static string OutOfRange(SerializedPropertyNumericType type, JToken value, double d)
        {
            double min, max;
            switch (type)
            {
                case SerializedPropertyNumericType.Int8:
                    min = sbyte.MinValue;
                    max = sbyte.MaxValue;
                    break;
                case SerializedPropertyNumericType.UInt8:
                    min = byte.MinValue;
                    max = byte.MaxValue;
                    break;
                case SerializedPropertyNumericType.Int16:
                    min = short.MinValue;
                    max = short.MaxValue;
                    break;
                case SerializedPropertyNumericType.UInt16:
                    min = ushort.MinValue;
                    max = ushort.MaxValue;
                    break;
                case SerializedPropertyNumericType.Int32:
                    min = int.MinValue;
                    max = int.MaxValue;
                    break;
                case SerializedPropertyNumericType.UInt32:
                    min = uint.MinValue;
                    max = uint.MaxValue;
                    break;
                case SerializedPropertyNumericType.UInt64:
                    // 2^64 itself does not fit, and is the nearest double to ulong.MaxValue.
                    if (d < 0 || d >= 18446744073709551616.0)
                    {
                        return Show(value) + " is outside the UInt64 range";
                    }
                    return null;
                default:
                    // Int64, and integer fields Unity reports no size for.
                    if (d < -9223372036854775808.0 || d >= 9223372036854775808.0)
                    {
                        return Show(value) + " is outside the Int64 range";
                    }
                    return null;
            }
            if (d < min || d > max)
            {
                return Show(value) + " is outside the " + type + " range " + min.ToString(CultureInfo.InvariantCulture) + " to " + max.ToString(CultureInfo.InvariantCulture);
            }
            return null;
        }

        public static string Show(JToken value)
        {
            if (value == null)
            {
                return "nothing";
            }
            string s = value.ToString(Newtonsoft.Json.Formatting.None);
            return s.Length > 80 ? s.Substring(0, 77) + "..." : s;
        }

        public static bool Floats(JToken value, int count, out float[] result)
        {
            result = null;
            var array = value as JArray;
            if (array == null || array.Count != count)
            {
                return false;
            }
            result = new float[count];
            for (int i = 0; i < count; i++)
            {
                double d;
                if (!Json.TryDouble(array[i], out d))
                {
                    return false;
                }
                result[i] = (float)d;
            }
            return true;
        }

        // A spec key that takes count numbers: false when it is absent or null, SpecValueException for another shape.
        public static bool Floats(JToken token, string key, int count, out float[] result)
        {
            JToken value = Json.Get(token, key);
            if (value == null || value.Type == JTokenType.Null)
            {
                result = null;
                return false;
            }
            if (!Floats(value, count, out result))
            {
                throw new SpecValueException(key + ": " + Show(value) + " is not " + count + " numbers");
            }
            return true;
        }

        // A whole number that fits an int. A cast would cut 1.5 to 1 and turn 4294967296 into 0.
        internal static bool TryInt(JToken value, out int result)
        {
            double d;
            bool whole = Json.TryDouble(value, out d) && Math.Floor(d) == d && d >= int.MinValue && d <= int.MaxValue;
            result = whole ? (int)d : 0;
            return whole;
        }

        // The 32 bits of a mask or enum, given signed or unsigned.
        static bool TryBits(JToken value, out int bits)
        {
            double d;
            bool whole = Json.TryDouble(value, out d) && Math.Floor(d) == d && d >= int.MinValue && d <= uint.MaxValue;
            bits = whole ? unchecked((int)(long)d) : 0;
            return whole;
        }

        static bool Ints(JToken value, int count, out int[] result)
        {
            result = null;
            var array = value as JArray;
            if (array == null || array.Count != count)
            {
                return false;
            }
            result = new int[count];
            for (int i = 0; i < count; i++)
            {
                if (!TryInt(array[i], out result[i]))
                {
                    return false;
                }
            }
            return true;
        }

        public static bool TryColor(JToken value, out Color color)
        {
            color = Color.white;
            if (value == null)
            {
                return false;
            }
            if (value.Type == JTokenType.String)
            {
                string s = (string)value;
                return ColorUtility.TryParseHtmlString(s.StartsWith("#", StringComparison.Ordinal) ? s : "#" + s, out color);
            }
            var array = value as JArray;
            if (array == null || (array.Count != 3 && array.Count != 4))
            {
                return false;
            }
            float[] f;
            if (!Floats(value, array.Count, out f))
            {
                return false;
            }
            color = new Color(f[0], f[1], f[2], f.Length == 4 ? f[3] : 1f);
            return true;
        }

        // A curve key as given. A side without a mode is Free, and flat when it has no tangent either.
        sealed class CurveKey
        {
            public Keyframe Frame;
            public AnimationUtility.TangentMode In;
            public AnimationUtility.TangentMode Out;
            public bool HasIn;
            public bool HasOut;
            public bool Broken;
        }

        public static bool TryCurve(JToken value, out AnimationCurve curve, out string error)
        {
            bool oldNames;
            return TryCurve(value, null, out curve, out oldNames, out error);
        }

        // current is the curve the value replaces, null without one. Its wrap modes stay when left out. oldNames tells that a key used In or Out.
        static bool TryCurve(JToken value, AnimationCurve current, out AnimationCurve curve, out bool oldNames, out string error)
        {
            curve = null;
            oldNames = false;
            error = Json.UnknownKeys(value, "Keys", "PreWrap", "PostWrap");
            if (error != null)
            {
                return false;
            }
            const string form = "{\"Time\", \"Value\", \"InTangent\", \"OutTangent\"}";
            if (!(value is JObject))
            {
                error = "expects {\"Keys\": [" + form + "]}, got " + Show(value);
                return false;
            }
            WrapMode pre = current != null ? current.preWrapMode : WrapMode.ClampForever;
            WrapMode post = current != null ? current.postWrapMode : WrapMode.ClampForever;
            var keys = Json.Get(value, "Keys") as JArray;
            if (!OptionalEnum(value, "PreWrap", ref pre, out error) || !OptionalEnum(value, "PostWrap", ref post, out error)
                || !Required(value, out error, "Keys") || !IsList(keys, value, "Keys", form, out error))
            {
                return false;
            }
            var frames = new List<CurveKey>();
            foreach (JToken given in keys)
            {
                JToken k = given;
                if (!NewName(ref k, "In", "InTangent", ref oldNames, out error) || !NewName(ref k, "Out", "OutTangent", ref oldNames, out error))
                {
                    return false;
                }
                error = Json.UnknownKeys(k, "Time", "Value", "InTangent", "OutTangent", "InMode", "OutMode", "Broken", "WeightedMode", "InWeight", "OutWeight");
                if (error != null)
                {
                    error = "curve key: " + error;
                    return false;
                }
                double t, v;
                if (!Json.TryDouble(Json.Get(k, "Time"), out t) || !Json.TryDouble(Json.Get(k, "Value"), out v))
                {
                    error = "every curve key needs Time and Value, got " + Show(k);
                    return false;
                }
                double inT, outT;
                if (!OptionalNumber(k, "InTangent", out inT, out error) || !OptionalNumber(k, "OutTangent", out outT, out error))
                {
                    return false;
                }
                var key = new CurveKey { HasIn = Json.Get(k, "InTangent") != null, HasOut = Json.Get(k, "OutTangent") != null, Broken = Json.Bool(k, "Broken", false) };
                if (!OptionalEnum(k, "InMode", ref key.In, out error) || !OptionalEnum(k, "OutMode", ref key.Out, out error))
                {
                    return false;
                }
                var frame = new Keyframe((float)t, (float)v, (float)inT, (float)outT);
                string weighted = Json.Str(k, "WeightedMode");
                if (weighted != null)
                {
                    WeightedMode mode;
                    if (!EnumNames.TryParse(weighted, out mode))
                    {
                        error = "WeightedMode is None, In, Out or Both, got " + weighted;
                        return false;
                    }
                    frame.weightedMode = mode;
                    double iw, ow;
                    if (!OptionalNumber(k, "InWeight", out iw, out error) || !OptionalNumber(k, "OutWeight", out ow, out error))
                    {
                        return false;
                    }
                    if (Json.Get(k, "InWeight") != null)
                    {
                        frame.inWeight = (float)iw;
                    }
                    if (Json.Get(k, "OutWeight") != null)
                    {
                        frame.outWeight = (float)ow;
                    }
                }
                if (frame.weightedMode == WeightedMode.None && (Json.Get(k, "InWeight") != null || Json.Get(k, "OutWeight") != null))
                {
                    error = "curve key: InWeight and OutWeight need \"WeightedMode\"";
                    return false;
                }
                key.Frame = frame;
                frames.Add(key);
            }
            // In the order the curve holds them, the tangent modes go by index.
            frames = frames.OrderBy(k => k.Frame.time).ToList();
            for (int i = 1; i < frames.Count; i++)
            {
                // Unity drops one of the two, or throws when their modes are set, depending on its version.
                if (frames[i].Frame.time == frames[i - 1].Frame.time)
                {
                    error = "two keys at Time " + Json.F(frames[i].Frame.time).ToString(CultureInfo.InvariantCulture);
                    return false;
                }
            }
            var built = new AnimationCurve(frames.Select(k => k.Frame).ToArray());
            if (built.length != frames.Count)
            {
                error = "Unity kept " + built.length + " of " + frames.Count + " curve keys";
                return false;
            }
            SetModes(built, frames, current);
            built.preWrapMode = pre;
            built.postWrapMode = post;
            curve = built;
            return true;
        }

        // Setting a mode makes Unity compute that side's tangent, the neighbors' too, and mark the key broken. So the modes
        // come first, then what the value gives is put back: only a side with a mode and no tangent keeps the computed one.
        static void SetModes(AnimationCurve curve, List<CurveKey> keys, AnimationCurve current)
        {
            for (int i = 0; i < keys.Count; i++)
            {
                CurveKey key = keys[i];
                if (key.In != AnimationUtility.TangentMode.Free || key.Out != AnimationUtility.TangentMode.Free || key.Broken)
                {
                    AnimationUtility.SetKeyLeftTangentMode(curve, i, key.In);
                    AnimationUtility.SetKeyRightTangentMode(curve, i, key.Out);
                    AnimationUtility.SetKeyBroken(curve, i, key.Broken);
                }
            }
            Keyframe[] old = current != null ? current.keys : new Keyframe[0];
            for (int i = 0; i < keys.Count; i++)
            {
                CurveKey key = keys[i];
                Keyframe frame = curve[i];
                if (key.HasIn || key.In == AnimationUtility.TangentMode.Free)
                {
                    frame.inTangent = key.Frame.inTangent;
                }
                if (key.HasOut || key.Out == AnimationUtility.TangentMode.Free)
                {
                    frame.outTangent = key.Frame.outTangent;
                }
                frame.weightedMode = key.Frame.weightedMode;
                if (frame.weightedMode != WeightedMode.None)
                {
                    frame.inWeight = key.Frame.inWeight;
                    frame.outWeight = key.Frame.outWeight;
                }
                else
                {
                    // Weights nobody uses are not in the export. A key that stays keeps them.
                    int same = Array.FindIndex(old, k => k.time == frame.time && k.weightedMode == WeightedMode.None);
                    if (same >= 0)
                    {
                        frame.inWeight = old[same].inWeight;
                        frame.outWeight = old[same].outWeight;
                    }
                }
                curve.MoveKey(i, frame);
            }
        }

        // Renames a key's old name in a copy. Both names at once are refused.
        static bool NewName(ref JToken key, string old, string name, ref bool found, out string error)
        {
            error = null;
            if (Json.Get(key, old) == null)
            {
                return true;
            }
            if (Json.Get(key, name) != null)
            {
                error = "curve key: " + old + " is the old name of " + name + ", give " + name + " alone";
                return false;
            }
            found = true;
            var copy = (JObject)key.DeepClone();
            JProperty property = copy.Properties().First(p => string.Equals(p.Name, old, StringComparison.OrdinalIgnoreCase));
            property.Replace(new JProperty(name, property.Value));
            key = copy;
            return true;
        }

        // A key that may be left out, but when given must be a number. Left out it is 0.
        static bool OptionalNumber(JToken owner, string key, out double d, out string error)
        {
            d = 0;
            error = null;
            JToken v = Json.Get(owner, key);
            if (v == null || Json.TryDouble(v, out d))
            {
                return true;
            }
            error = "curve key " + key + " expects a number, got " + Show(v);
            return false;
        }

        // Names every key of the value that is not there.
        static bool Required(JToken owner, out string error, params string[] keys)
        {
            string[] missing = keys.Where(k => !Json.Has(owner, k)).ToArray();
            error = missing.Length == 0 ? null : string.Join(" and ", missing) + (missing.Length == 1 ? " is required" : " are required");
            return error == null;
        }

        static bool IsList(JArray list, JToken owner, string key, string form, out string error)
        {
            error = list != null ? null : key + " is a list of " + form + ", got " + Show(Json.Get(owner, key));
            return error == null;
        }

        // A key that may be left out, but when given must name a member of T.
        static bool OptionalEnum<T>(JToken owner, string key, ref T value, out string error) where T : struct
        {
            error = null;
            JToken v = Json.Get(owner, key);
            if (v == null)
            {
                return true;
            }
            T parsed;
            if (v.Type == JTokenType.String && EnumNames.TryParse((string)v, out parsed))
            {
                value = parsed;
                return true;
            }
            error = key + " is one of " + EnumNames.List(typeof(T)) + ", got " + Show(v);
            return false;
        }

        // current is the gradient the value replaces. Its Mode and ColorSpace stay when left out.
        static bool TryGradient(JToken value, Gradient current, out Gradient gradient, out string error)
        {
            gradient = null;
            error = Json.UnknownKeys(value, "Mode", "ColorSpace", "Colors", "Alphas");
            if (error != null)
            {
                return false;
            }
            const string color = "[t, r, g, b]";
            const string alpha = "[t, a]";
            if (!(value is JObject))
            {
                error = "expects {\"Colors\": [[t, r, g, b]], \"Alphas\": [[t, a]]}, got " + Show(value);
                return false;
            }
            GradientMode mode = current != null ? current.mode : GradientMode.Blend;
            ColorSpace space = current != null ? current.colorSpace : ColorSpace.Uninitialized;
            var colors = Json.Get(value, "Colors") as JArray;
            var alphas = Json.Get(value, "Alphas") as JArray;
            if (!OptionalEnum(value, "Mode", ref mode, out error) || !OptionalEnum(value, "ColorSpace", ref space, out error)
                || !Required(value, out error, "Colors", "Alphas") || !IsList(colors, value, "Colors", color, out error) || !IsList(alphas, value, "Alphas", alpha, out error))
            {
                return false;
            }
            var ck = new List<GradientColorKey>();
            foreach (JToken c in colors)
            {
                float[] f;
                if (!Floats(c, 4, out f))
                {
                    error = "Colors[" + ck.Count + "] is " + color + ", got " + Show(c);
                    return false;
                }
                ck.Add(new GradientColorKey(new Color(f[1], f[2], f[3]), f[0]));
            }
            var ak = new List<GradientAlphaKey>();
            foreach (JToken a in alphas)
            {
                float[] f;
                if (!Floats(a, 2, out f))
                {
                    error = "Alphas[" + ak.Count + "] is " + alpha + ", got " + Show(a);
                    return false;
                }
                ak.Add(new GradientAlphaKey(f[1], f[0]));
            }
            gradient = new Gradient { mode = mode, colorSpace = space };
            gradient.SetKeys(ck.ToArray(), ak.ToArray());
            return true;
        }
    }
}
