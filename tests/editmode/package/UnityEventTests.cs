using System;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Events;

namespace DotAsset.Tests
{
    // The spec of "Connect a button to a method" in Documentation~/Edit.md, run as written but for the asset path, the
    // receiving script and its method. Change both together.
    public sealed class UnityEventTests : RunFixture
    {
        const string Menu = Folder + "/Menu.prefab";

        [Test]
        public void TheManualsExampleConnectsAButton()
        {
            // Named by string, the tests do not reference uGUI.
            if (Type.GetType("UnityEngine.UI.Button, UnityEngine.UI") == null)
            {
                Assert.Ignore("needs com.unity.ugui");
            }
            Ok("CreateAsset", Spec(@"{'Assets': [{'Kind': 'Prefab', 'Path': '" + Menu + @"', 'Root': 'Menu', 'RectTransform': true,
                'Components': ['RunTestButton'],
                'Ops': [{'Op': 'AddGameObject', 'Parent': 'Menu', 'Name': 'PlayButton', 'Components': ['Button']}]}]}"));

            // m_CallState 2, runtime only: saved, and Invoke in edit mode does not call it.
            Ok("EditPrefab", Connect(2) + " -apply");
            AssertExported(2);
            Assert.AreEqual(0, Click());

            // 1, editor and runtime, so the click can be tried here.
            Ok("EditPrefab", Spec(@"{'Targets': [{'AssetPath': '" + Menu + @"', 'Ops': [
                {'Op': 'Set', 'Path': 'Menu/PlayButton', 'Component': 'Button',
                 'Properties': {'m_OnClick.m_PersistentCalls.m_Calls[0].m_CallState': 1}}]}]}") + " -apply");
            AssertExported(1);
            Assert.AreEqual(1, Click());
        }

        string Connect(int callState)
        {
            return Spec(@"{'Targets': [{'AssetPath': '" + Menu + @"', 'Ops': [
                {'Op': 'Set', 'Path': 'Menu/PlayButton', 'Component': 'Button', 'ArrayOps': [
                  {'Property': 'm_OnClick.m_PersistentCalls.m_Calls', 'Append': {
                    'm_Target': {'Object': 'Menu', 'Component': 'RunTestButton'},
                    'm_TargetAssemblyTypeName': 'DotAsset.Tests.RunTestButton, DotAsset.Tests.Runtime',
                    'm_MethodName': 'Fire',
                    'm_Mode': 1,
                    'm_CallState': " + callState + @" }}]}]}]}");
        }

        // The one call in the export, every field the manual names.
        void AssertExported(int callState)
        {
            JObject export = Export("PrefabExport", Menu);
            JToken calls = export.SelectToken("$..m_OnClick.m_PersistentCalls.m_Calls");
            Assert.IsNotNull(calls, export.ToString());
            Assert.AreEqual(1, ((JArray)calls).Count, calls.ToString());
            JToken call = calls[0];
            Assert.AreEqual("Menu", (string)call["m_Target"]["Object"], call.ToString());
            Assert.AreEqual("RunTestButton", (string)call["m_Target"]["Component"], call.ToString());
            Assert.AreEqual("DotAsset.Tests.RunTestButton, DotAsset.Tests.Runtime", (string)call["m_TargetAssemblyTypeName"]);
            Assert.AreEqual("Fire", (string)call["m_MethodName"]);
            Assert.AreEqual(1, (int)Number(call["m_Mode"]), call.ToString());
            Assert.AreEqual(callState, (int)Number(call["m_CallState"]), call.ToString());
        }

        // An enum exports as its name: Void is 1, and EditorAndRuntime 1, RuntimeOnly 2.
        static int Number(JToken value)
        {
            if (value.Type == JTokenType.Integer)
            {
                return (int)value;
            }
            string name = (string)value;
            return name == "Void" ? (int)PersistentListenerMode.Void : (int)(UnityEventCallState)Enum.Parse(typeof(UnityEventCallState), name);
        }

        // Invokes the saved prefab's onClick and returns how often Fire ran.
        static int Click()
        {
            GameObject root = PrefabUtility.LoadPrefabContents(Menu);
            try
            {
                Component button = root.transform.Find("PlayButton").GetComponent("Button");
                ((UnityEvent)button.GetType().GetProperty("onClick").GetValue(button, null)).Invoke();
                return root.GetComponent<RunTestButton>().fired;
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
        }
    }
}
