using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Events;
using Object = UnityEngine.Object;

namespace DotAsset
{
    // Rule R7: persistent UnityEvent calls whose target is set and has no method the call can use. Unity skips such a
    // call without a message. The method is looked up as UnityEventBase.FindMethod does when the event fires.
    // Suspicious reads the YAML and clears a file only when every call in it is proven right, so few files are loaded.
    // Check then decides on the loaded objects, the text alone never makes an issue.
    static class EventCalls
    {
        static readonly Regex Document = new Regex(@"^--- !u!(\d+) &(-?\d+)", RegexOptions.Compiled | RegexOptions.Multiline);
        static readonly Regex Call = new Regex(@"^(?<in> *)- m_Target: \{fileID: (?<id>-?\d+)(?<asset>, guid: [0-9a-f]{32})?[^}]*\}\r?\n(?<rest>(?:\k<in>  .*\r?\n?)*)",
            RegexOptions.Compiled | RegexOptions.Multiline);
        static readonly Regex Script = new Regex(@"^  m_Script: \{fileID: -?\d+, guid: ([0-9a-f]{32})", RegexOptions.Compiled | RegexOptions.Multiline);

        // True when a call in the text may be dead: not found by the text's own type names, or changed by a prefab
        // instance's override, which only the loaded object shows.
        public static bool Suspicious(string text)
        {
            if (text.IndexOf("m_PersistentCalls", StringComparison.Ordinal) < 0)
            {
                return false;
            }
            if (Regex.IsMatch(text, @"^ *propertyPath: .*m_PersistentCalls\.", RegexOptions.Multiline))
            {
                return true;
            }
            List<Match> docs = null;
            MatchCollection calls = Call.Matches(text);
            if (calls.Count != Regex.Matches(text, @"^ *m_MethodName:", RegexOptions.Multiline).Count)
            {
                // Written in a way this does not read.
                return true;
            }
            foreach (Match m in calls)
            {
                string rest = m.Groups["rest"].Value;
                string method = Value(rest, "m_MethodName");
                if (m.Groups["id"].Value == "0" || method.Length == 0 || Value(rest, "m_CallState") == "0")
                {
                    continue;
                }
                docs = docs ?? Document.Matches(text).Cast<Match>().ToList();
                int mode;
                Type target = m.Groups["asset"].Success ? null : TargetType(text, docs, m.Groups["id"].Value, Value(rest, "m_TargetAssemblyTypeName"));
                if (target == null || !int.TryParse(Value(rest, "m_Mode"), out mode))
                {
                    return true;
                }
                Type[] arguments = Arguments((PersistentListenerMode)mode, Value(rest, "m_ObjectArgumentAssemblyTypeName"), () => EventType(text, docs, m.Index));
                if (arguments == null || UnityEventBase.GetValidMethodInfo(target, method, arguments) == null)
                {
                    return true;
                }
            }
            return false;
        }

        // Every dead call of the objects. An object of a prefab instance is left to its source prefab when that is
        // scanned too and has the same dead call.
        public static void Check(string path, IEnumerable<Object> objects, HashSet<string> scanned, AuditReport report)
        {
            foreach (Object o in objects)
            {
                if (!(o is MonoBehaviour) && !(o is ScriptableObject))
                {
                    continue;
                }
                List<Dead> dead = Find(o);
                if (dead.Count == 0)
                {
                    continue;
                }
                var component = o as Component;
                Object source = component != null && PrefabUtility.IsPartOfPrefabInstance(component) ? PrefabUtility.GetCorrespondingObjectFromSource(component) : null;
                var known = source != null && scanned.Contains(AssetDatabase.GetAssetPath(source))
                    ? new HashSet<string>(Find(source).Select(d => d.Key)) : new HashSet<string>();
                string obj = component != null ? HierarchyPath.Of(component.gameObject) : o.name;
                foreach (Dead d in dead.Where(d => !known.Contains(d.Key)))
                {
                    JObject issue = report.Add("R7", "Error", path, obj + ": " + o.GetType().Name + "." + d.Event + " calls " + d.Method + " on " + d.Target.Name + ", which has "
                        + (d.OtherSignature ? "it only with other parameters" : "no such method") + ", so the call does nothing");
                    issue["Object"] = obj;
                    issue["Component"] = o.GetType().Name;
                    issue["Property"] = d.Property;
                    issue["Method"] = d.Method;
                    issue["Target"] = d.Target.FullName;
                }
            }
        }

        sealed class Dead
        {
            public string Event;
            public string Property;
            public string Method;
            public Type Target;
            public bool OtherSignature;

            public string Key
            {
                get { return Property + "|" + Method + "|" + Target.FullName; }
            }
        }

        static List<Dead> Find(Object o)
        {
            var dead = new List<Dead>();
            var so = new SerializedObject(o);
            SerializedProperty it = so.GetIterator();
            bool enter = true;
            while (it.Next(enter))
            {
                enter = it.propertyType == SerializedPropertyType.Generic || it.propertyType == SerializedPropertyType.ManagedReference;
                if (it.name != "m_PersistentCalls" || !it.propertyPath.Contains("."))
                {
                    continue;
                }
                enter = false;
                SerializedProperty calls = it.FindPropertyRelative("m_Calls");
                string owner = it.propertyPath.Substring(0, it.propertyPath.LastIndexOf('.'));
                for (int i = 0; calls != null && calls.isArray && i < calls.arraySize; i++)
                {
                    SerializedProperty call = calls.GetArrayElementAtIndex(i);
                    Object target = call.FindPropertyRelative("m_Target").objectReferenceValue;
                    string method = call.FindPropertyRelative("m_MethodName").stringValue;
                    if (target == null || string.IsNullOrEmpty(method) || call.FindPropertyRelative("m_CallState").intValue == (int)UnityEventCallState.Off)
                    {
                        continue;
                    }
                    Type type = target.GetType();
                    Type[] arguments = Arguments((PersistentListenerMode)call.FindPropertyRelative("m_Mode").intValue,
                        call.FindPropertyRelative("m_Arguments.m_ObjectArgumentAssemblyTypeName").stringValue, () => FieldTypes.Of(so.FindProperty(owner)));
                    bool named = Named(type, method);
                    // An event whose arguments cannot be told counts as right as long as the method's name is there.
                    if (arguments == null ? named : UnityEventBase.GetValidMethodInfo(type, method, arguments) != null)
                    {
                        continue;
                    }
                    dead.Add(new Dead { Event = owner, Property = call.propertyPath, Method = method, Target = type, OtherSignature = named });
                }
            }
            return dead;
        }

        static bool Named(Type type, string method)
        {
            for (; type != null && type != typeof(object); type = type.BaseType)
            {
                if (type.GetMember(method, MemberTypes.Method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static).Length > 0)
                {
                    return true;
                }
            }
            return false;
        }

        // The parameters the call's method needs, null when they cannot be told.
        static Type[] Arguments(PersistentListenerMode mode, string objectType, Func<Type> eventType)
        {
            switch (mode)
            {
                case PersistentListenerMode.Void:
                    return Type.EmptyTypes;
                case PersistentListenerMode.Int:
                    return new[] { typeof(int) };
                case PersistentListenerMode.Float:
                    return new[] { typeof(float) };
                case PersistentListenerMode.String:
                    return new[] { typeof(string) };
                case PersistentListenerMode.Bool:
                    return new[] { typeof(bool) };
                case PersistentListenerMode.Object:
                    return new[] { TypeNamed(objectType) ?? typeof(Object) };
                case PersistentListenerMode.EventDefined:
                    for (Type t = eventType(); t != null; t = t.BaseType)
                    {
                        if (t == typeof(UnityEvent))
                        {
                            return Type.EmptyTypes;
                        }
                        if (t.IsGenericType && t.Namespace == "UnityEngine.Events" && t.Name.StartsWith("UnityEvent`", StringComparison.Ordinal))
                        {
                            return t.GetGenericArguments();
                        }
                    }
                    return null;
                default:
                    return null;
            }
        }

        static Type TypeNamed(string name)
        {
            try
            {
                return string.IsNullOrEmpty(name) ? null : Type.GetType(name, false);
            }
            catch (Exception)
            {
                // A name that is no type name, or an assembly that does not load.
                return null;
            }
        }

        static string Value(string yaml, string key)
        {
            Match m = Regex.Match(yaml, @"^ *" + key + @": *(.*?)\r?$", RegexOptions.Multiline);
            return m.Success ? m.Groups[1].Value : string.Empty;
        }

        // A script is known by its GUID, the type name saved in the call is the old one after a class was renamed.
        static Type TargetType(string text, List<Match> docs, string id, string saved)
        {
            int at = docs.FindIndex(d => d.Groups[2].Value == id);
            if (at < 0)
            {
                return null;
            }
            return docs[at].Groups[1].Value == "114" ? ScriptClass(Body(text, docs, at)) : TypeNamed(saved);
        }

        static Type ScriptClass(string body)
        {
            Match script = Script.Match(body);
            var asset = script.Success ? AssetDatabase.LoadAssetAtPath<MonoScript>(AssetDatabase.GUIDToAssetPath(script.Groups[1].Value)) : null;
            return asset == null ? null : asset.GetClass();
        }

        static string Body(string text, List<Match> docs, int at)
        {
            int start = docs[at].Index;
            return text.Substring(start, (at + 1 < docs.Count ? docs[at + 1].Index : text.Length) - start);
        }

        // The type of the event that holds the call at index: the YAML keys above it, by falling indent, walked as
        // fields of the document's class. Null when a key is no field.
        static Type EventType(string text, List<Match> docs, int index)
        {
            int at = docs.FindLastIndex(d => d.Index < index);
            if (at < 0)
            {
                return null;
            }
            string[] lines = text.Substring(docs[at].Index, index - docs[at].Index).Split('\n');
            var keys = new List<string>();
            int bound = int.MaxValue;
            for (int i = lines.Length - 1; i >= 0 && bound > 2; i--)
            {
                Match line = Regex.Match(lines[i], @"^( *(?:- )*)(\w+):\s*$");
                if (line.Success && line.Groups[1].Length < bound)
                {
                    bound = line.Groups[1].Length;
                    keys.Insert(0, line.Groups[2].Value);
                }
            }
            if (keys.Count < 3 || keys[keys.Count - 1] != "m_Calls" || keys[keys.Count - 2] != "m_PersistentCalls")
            {
                return null;
            }
            Type type = ScriptClass(Body(text, docs, at));
            foreach (string key in keys.Take(keys.Count - 2))
            {
                FieldInfo field = null;
                for (Type t = type; t != null && field == null; t = t.BaseType)
                {
                    field = t.GetField(key, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                }
                if (field == null)
                {
                    return null;
                }
                type = field.FieldType;
                if (type.IsArray)
                {
                    type = type.GetElementType();
                }
                else if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
                {
                    type = type.GetGenericArguments()[0];
                }
            }
            return type;
        }
    }
}
