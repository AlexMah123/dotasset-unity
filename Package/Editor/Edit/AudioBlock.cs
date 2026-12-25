using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace DotAsset
{
    // EditImporter's "Audio" block, in the terms of ImporterExport's Summary of an audio file.
    static class AudioBlock
    {
        static readonly string[] SampleKeys = { "LoadType", "Preload", "Compression", "Quality", "SampleRateSetting", "SampleRate" };
        static readonly string[] Switches = { "ForceToMono", "Normalize", "LoadInBackground", "Ambisonic" };

        // The names AudioImporter knows. Server, which TextureImporter has, is not one.
        public static readonly string[] Platforms =
        {
            "Standalone", "Android", "iPhone", "tvOS", "WebGL", "Windows Store Apps", "PS4", "PS5", "XboxOne",
            "GameCoreXboxOne", "GameCoreXboxSeries", "Switch", "Nintendo Switch", "LinuxHeadlessSimulation", "VisionOS",
        };

        // Keys, platform names and values, checked for every target before the first one is reimported.
        // Null, or what is wrong, starting with the path below "Audio".
        public static string Check(JToken audio)
        {
            var keys = new List<string>(Switches);
            keys.AddRange(SampleKeys);
            keys.Add("Platforms");
            if (!(audio is JObject))
            {
                return " is an object of settings: " + string.Join(", ", keys.ToArray());
            }
            string strays = Json.UnknownKeys(audio, keys.ToArray());
            if (strays != null)
            {
                return ": " + strays;
            }
            try
            {
                foreach (string key in Switches)
                {
                    Json.Bool(audio, key, false);
                }
            }
            catch (SpecValueException e)
            {
                return "." + e.Message;
            }
            var settings = new AudioImporterSampleSettings();
            string error = ReadSample(audio, ref settings, false);
            if (error != null)
            {
                return "." + error;
            }
            JToken platforms = Json.Get(audio, "Platforms");
            if (platforms == null)
            {
                return null;
            }
            if (!(platforms is JObject))
            {
                return ".Platforms expects {\"<platform>\": {\"Override\", \"LoadType\", \"Compression\", ...}}";
            }
            var platformKeys = new List<string>(SampleKeys) { "Override" };
            foreach (var kv in (JObject)platforms)
            {
                if (Array.IndexOf(Platforms, kv.Key) < 0)
                {
                    return ".Platforms: unknown platform '" + kv.Key + "'. Platforms: " + string.Join(", ", Platforms);
                }
                if (!(kv.Value is JObject))
                {
                    return ".Platforms." + kv.Key + " is an object of settings";
                }
                strays = Json.UnknownKeys(kv.Value, platformKeys.ToArray());
                if (strays != null)
                {
                    return ".Platforms." + kv.Key + ": " + strays;
                }
                try
                {
                    Json.Bool(kv.Value, "Override", true);
                }
                catch (SpecValueException e)
                {
                    return ".Platforms." + kv.Key + "." + e.Message;
                }
                error = ReadSample(kv.Value, ref settings, false);
                if (error != null)
                {
                    return ".Platforms." + kv.Key + "." + error;
                }
            }
            return null;
        }

        // Puts the sample settings of a block into s. With current, s holds what the file has, which SampleRate alone
        // depends on. Without it only what the block says by itself can be refused.
        static string ReadSample(JToken block, ref AudioImporterSampleSettings s, bool current)
        {
            string key = null;
            try
            {
                string error = null;
                if (Json.Has(block, key = "LoadType"))
                {
                    error = Name(Json.Get(block, key), ref s.loadType);
                }
                if (error == null && Json.Has(block, key = "Compression"))
                {
                    error = Name(Json.Get(block, key), ref s.compressionFormat);
                }
                if (error == null && Json.Has(block, key = "SampleRateSetting"))
                {
                    error = Name(Json.Get(block, key), ref s.sampleRateSetting);
                }
                if (error != null)
                {
                    return key + ": " + error;
                }
                s.preloadAudioData = Json.Bool(block, "Preload", s.preloadAudioData);
                if (Json.Has(block, key = "Quality"))
                {
                    JToken v = Json.Get(block, key);
                    if ((v.Type != JTokenType.Float && v.Type != JTokenType.Integer) || (double)v < 0 || (double)v > 1)
                    {
                        return key + ": " + ValueCodec.Show(v) + " is not a number from 0 to 1";
                    }
                    s.quality = (float)(double)v;
                }
                if (Json.Has(block, key = "SampleRate"))
                {
                    int rate = Json.Int(block, key, 0);
                    if (rate <= 0)
                    {
                        return key + ": " + rate + " is not a rate in Hz";
                    }
                    if ((current || Json.Has(block, "SampleRateSetting")) && s.sampleRateSetting != AudioSampleRateSetting.OverrideSampleRate)
                    {
                        return key + ": needs \"SampleRateSetting\": \"OverrideSampleRate\"";
                    }
                    s.sampleRateOverride = (uint)rate;
                }
            }
            catch (SpecValueException e)
            {
                return e.Message;
            }
            return null;
        }

        static string Name<T>(JToken v, ref T value) where T : struct
        {
            T parsed;
            if (v.Type != JTokenType.String || !EnumNames.TryParse((string)v, out parsed))
            {
                return "'" + v + "' is not one of " + string.Join(", ", Enum.GetNames(typeof(T)));
            }
            value = parsed;
            return null;
        }

        static bool Same(AudioImporterSampleSettings a, AudioImporterSampleSettings b)
        {
            return a.loadType == b.loadType && a.preloadAudioData == b.preloadAudioData && a.compressionFormat == b.compressionFormat
                && a.quality.Equals(b.quality) && a.sampleRateSetting == b.sampleRateSetting && a.sampleRateOverride == b.sampleRateOverride;
        }

        // Writes a checked block into the importer, only what differs. Null, or why this file cannot take it.
        public static string Apply(AudioImporter importer, JToken audio)
        {
            bool mono = Json.Bool(audio, "ForceToMono", importer.forceToMono);
            if (mono != importer.forceToMono)
            {
                importer.forceToMono = mono;
            }
            bool background = Json.Bool(audio, "LoadInBackground", importer.loadInBackground);
            if (background != importer.loadInBackground)
            {
                importer.loadInBackground = background;
            }
            bool ambisonic = Json.Bool(audio, "Ambisonic", importer.ambisonic);
            if (ambisonic != importer.ambisonic)
            {
                importer.ambisonic = ambisonic;
            }
            // The inspector's Normalize has no property.
            using (var so = new SerializedObject(importer))
            {
                SerializedProperty normalize = so.FindProperty("m_Normalize");
                normalize.boolValue = Json.Bool(audio, "Normalize", normalize.boolValue);
                so.ApplyModifiedPropertiesWithoutUndo();
            }

            AudioImporterSampleSettings s = importer.defaultSampleSettings;
            string error = ReadSample(audio, ref s, true);
            if (error != null)
            {
                return "Audio." + error;
            }
            if (!Same(s, importer.defaultSampleSettings))
            {
                importer.defaultSampleSettings = s;
            }

            var platforms = Json.Obj(audio, "Platforms");
            if (platforms == null)
            {
                return null;
            }
            foreach (var kv in platforms)
            {
                bool had = importer.ContainsSampleSettingsOverride(kv.Key);
                if (!Json.Bool(kv.Value, "Override", true))
                {
                    if (had && !importer.ClearSampleSettingOverride(kv.Key))
                    {
                        return "Audio.Platforms." + kv.Key + ": Unity did not remove the override";
                    }
                    continue;
                }
                // A new override starts from the default settings.
                AudioImporterSampleSettings was = had ? importer.GetOverrideSampleSettings(kv.Key) : importer.defaultSampleSettings;
                AudioImporterSampleSettings now = was;
                error = ReadSample(kv.Value, ref now, true);
                if (error != null)
                {
                    return "Audio.Platforms." + kv.Key + "." + error;
                }
                if ((!had || !Same(was, now)) && !importer.SetOverrideSampleSettings(kv.Key, now))
                {
                    return "Audio.Platforms." + kv.Key + ": Unity refused these settings, a format the platform does not have, or its build support is not installed";
                }
            }
            return null;
        }
    }
}
