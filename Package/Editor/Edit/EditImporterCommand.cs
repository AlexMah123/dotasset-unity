using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace DotAsset
{
    // Changes import settings and reimports. "Texture" and "Audio" take the keys ImporterExport's Summary prints,
    // "Properties" takes raw importer property paths for anything else (models, custom importers).
    // A target names one asset in "AssetPath", or many in "AssetPaths" where folders expand to the assets beneath.
    // Usage: dotasset.py EditImporter --args '-spec="C:/temp/textures.json" -apply'
    // Documentation~/Edit.md
    public sealed class EditImporterCommand : DotAssetCommand
    {
        static readonly string[] TextureKeys =
        {
            "SourceSize", "TextureType", "TextureShape", "sRGB", "AlphaSource", "AlphaIsTransparency", "ReadWrite", "Mipmaps",
            "MaxSize", "Compression", "CrunchedCompression", "CompressionQuality", "NPOTScale", "FilterMode", "WrapMode",
            "WrapModeV", "WrapModeW", "AnisoLevel", "SpriteMode", "PixelsPerUnit", "Platforms", "Sprites",
        };

        public override string Summary
        {
            get { return "Import settings of textures and audio (typed) and any importer (raw properties), then reimport"; }
        }

        public override bool TakesAssetList
        {
            get { return false; }
        }

        public override IEnumerable<string> Arguments
        {
            get { return new[] { "spec" }; }
        }

        public override ExitCode Execute(RunContext ctx)
        {
            JArray targets = Spec.LoadTargets(ctx);
            if (targets == null)
            {
                return ExitCode.Refused;
            }
            for (int i = 0; i < targets.Count; i++)
            {
                if (!Spec.CheckKeys(ctx, targets[i], "Targets[" + i + "]", "AssetPath", "AssetPaths", "Texture", "Audio", "Properties"))
                {
                    return ExitCode.Refused;
                }
                string shape = Json.ShapeError(targets[i], "Properties", JTokenType.Object);
                if (shape != null)
                {
                    ctx.Log.Error("Targets[" + i + "]: " + shape);
                    return ExitCode.Refused;
                }
                JToken tex = Json.Get(targets[i], "Texture");
                if (tex != null && !Spec.CheckKeys(ctx, tex, "Targets[" + i + "].Texture", TextureKeys))
                {
                    return ExitCode.Refused;
                }
                string platformError = CheckPlatforms(Json.Get(tex, "Platforms"));
                if (platformError != null)
                {
                    ctx.Log.Error("Targets[" + i + "].Texture.Platforms: " + platformError);
                    return ExitCode.Refused;
                }
                JToken audio = Json.Get(targets[i], "Audio");
                string audioError = audio == null ? null
                    : tex != null ? " and \"Texture\" are for different files, give each a target of its own" : AudioBlock.Check(audio);
                if (audioError != null)
                {
                    ctx.Log.Error("Targets[" + i + "].Audio" + audioError);
                    return ExitCode.Refused;
                }
                JToken sheet = Json.Get(tex, "Sprites");
                string sheetError = sheet == null ? null : SpriteSheet.CheckShape(sheet);
                if (sheetError != null)
                {
                    ctx.Log.Error("Targets[" + i + "].Texture.Sprites" + sheetError);
                    return ExitCode.Refused;
                }
                var many = Json.Get(targets[i], "AssetPaths");
                if (many != null && (!(many is JArray) || ((JArray)many).Any(t => t.Type != JTokenType.String)))
                {
                    ctx.Log.Error("Targets[" + i + "].AssetPaths is an array of path strings");
                    return ExitCode.Refused;
                }
            }

            // Every target's files first, progress counts them against all of them.
            var files = new List<List<string>>();
            int all = 0;
            foreach (JToken target in targets)
            {
                files.Add(HasBlock(target) ? Paths(ctx, target) : new List<string>());
                all += files[files.Count - 1].Count;
            }

            int written = 0;
            int done = 0;
            for (int i = 0; i < targets.Count; i++)
            {
                JToken target = targets[i];
                if (!HasBlock(target))
                {
                    ctx.FailTarget("Targets[" + i + "]", "needs \"Texture\", \"Audio\" or \"Properties\", there is nothing to change");
                    continue;
                }
                List<string> paths = files[i];
                if (paths.Count == 0)
                {
                    ctx.FailTarget("Targets[" + i + "]", Json.Has(target, "AssetPath") || Json.Has(target, "AssetPaths")
                        ? "its paths hold no asset this block applies to" : "needs \"AssetPath\" or \"AssetPaths\"");
                    continue;
                }
                foreach (string path in paths)
                {
                    ctx.Progress(done++, all, path);
                    if (WriteOne(ctx, path, target))
                    {
                        written++;
                    }
                }
            }
            ctx.Log.Info((ctx.DryRun ? "checked " : "reimported ") + written + " asset(s)");
            return ctx.FailedTargets.Count > 0 ? ExitCode.Failed : ExitCode.Success;
        }

        static bool HasBlock(JToken target)
        {
            return Json.Has(target, "Texture") || Json.Has(target, "Audio") || Json.Has(target, "Properties");
        }

        static List<string> Paths(RunContext ctx, JToken target)
        {
            var list = new List<string>();
            string one = Json.Str(target, "AssetPath");
            if (one != null)
            {
                list.Add(one);
            }
            var many = Json.Get(target, "AssetPaths") as JArray;
            if (many != null)
            {
                list.AddRange(many.Select(t => (string)t));
            }
            bool textureOnly = Json.Has(target, "Texture");
            bool audioOnly = Json.Has(target, "Audio");
            return AssetScan.Expand(list, p => textureOnly ? AssetImporter.GetAtPath(p) is TextureImporter
                : audioOnly ? AssetImporter.GetAtPath(p) is AudioImporter : AssetScan.HasSourceImporter(p), ctx.Log);
        }

        static bool WriteOne(RunContext ctx, string path, JToken target)
        {
            string refused = WriteTarget.Refused(ctx, path);
            if (refused != null)
            {
                ctx.FailTarget(path, refused);
                return false;
            }
            AssetImporter importer = AssetImporter.GetAtPath(path);
            if (importer == null)
            {
                ctx.FailTarget(path, "has no importer");
                return false;
            }
            ctx.BeginTarget();
            var errors = new List<string>();
            var changes = new List<JObject>();
            var gone = new List<string>();
            using (var snapshot = new AssetSnapshot(importer))
            {
                JToken tex = Json.Get(target, "Texture");
                if (tex != null)
                {
                    var ti = importer as TextureImporter;
                    if (ti == null)
                    {
                        ctx.FailTarget(path, "\"Texture\" needs a texture, this importer is a " + importer.GetType().Name);
                        return false;
                    }
                    // The summary lists a few platforms only, the ones the spec names are compared one by one.
                    var platforms = (Json.Get(tex, "Platforms") as JObject ?? new JObject()).Properties().Select(p => p.Name).ToList();
                    JObject before = TextureState(ti, platforms);
                    ApplyTexture(ti, tex, errors);
                    Diff("Texture", before, TextureState(ti, platforms), changes);
                    JToken sheet = Json.Get(tex, "Sprites");
                    string sheetError = errors.Count > 0 || sheet == null ? null : SpriteSheet.Apply(ti, sheet, changes, gone);
                    if (sheetError != null)
                    {
                        errors.Add("Texture.Sprites: " + sheetError);
                    }
                }
                JToken audio = Json.Get(target, "Audio");
                if (audio != null)
                {
                    var ai = importer as AudioImporter;
                    if (ai == null)
                    {
                        ctx.FailTarget(path, "\"Audio\" needs an audio file, this importer is a " + importer.GetType().Name);
                        return false;
                    }
                    var platforms = (Json.Obj(audio, "Platforms") ?? new JObject()).Properties().Select(p => p.Name).ToList();
                    JObject before = AudioState(ai, platforms);
                    string audioError = AudioBlock.Apply(ai, audio);
                    Diff("Audio", before, AudioState(ai, platforms), changes);
                    if (audioError != null)
                    {
                        errors.Add(audioError);
                    }
                }
                var props = Json.Obj(target, "Properties");
                if (errors.Count == 0 && props != null)
                {
                    var wc = new WriteContext { Changes = changes, Shown = ctx.Shown };
                    List<KeyValuePair<string, long>> sprites = Sprites(importer);
                    if (!PropertyIO.Write(importer, props, null, wc))
                    {
                        errors.AddRange(wc.Errors);
                    }
                    else
                    {
                        string taken = TakenSpriteId(sprites, Sprites(importer));
                        if (taken != null)
                        {
                            errors.Add(taken);
                        }
                    }
                }
                if (errors.Count > 0 || ctx.TargetFailed())
                {
                    ctx.FailTarget(path, errors.Count > 0 ? errors[0] : ctx.TargetError);
                    return false;
                }
                foreach (string name in gone)
                {
                    ctx.Log.Warn(path + ": " + name + " is gone, references to it break");
                }
                if (changes.Count == 0)
                {
                    // A rerun of a spec leaves the .meta and the import alone.
                    ctx.Log.Info(path + " already has these settings, left alone");
                    return false;
                }
                if (ctx.DryRun)
                {
                    ctx.Log.Info("would reimport " + path);
                    ctx.PlanChanges(path, changes);
                    ctx.PlanFile("reimport", path, tex != null ? "Texture settings" : audio != null ? "Audio settings" : null);
                    return true;
                }
                EditorUtility.SetDirty(importer);
                if (!ctx.Keep(path, importer.assetPath, true))
                {
                    return false;
                }
                ctx.BeforeSave(importer.assetPath + ".meta");
                importer.SaveAndReimport();
                if (ctx.SaveFailed(path))
                {
                    // The import may have used the settings the .meta did not get: they are put back and imported again.
                    snapshot.Dispose();
                    AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                    return false;
                }
                snapshot.Commit();
                ctx.Log.Info("reimported " + path);
                return true;
            }
        }

        // Name and id of each sprite in a sheet, in list order. Empty for any other importer.
        static List<KeyValuePair<string, long>> Sprites(AssetImporter importer)
        {
            var list = new List<KeyValuePair<string, long>>();
            SerializedProperty sprites = new SerializedObject(importer).FindProperty("m_SpriteSheet.m_Sprites");
            for (int i = 0; sprites != null && i < sprites.arraySize; i++)
            {
                SerializedProperty sprite = sprites.GetArrayElementAtIndex(i);
                list.Add(new KeyValuePair<string, long>(sprite.FindPropertyRelative("m_Name").stringValue,
                    sprite.FindPropertyRelative("m_InternalID").longValue));
            }
            return list;
        }

        // Prefabs reference a sprite by its id, which in a raw list stays with the position, not with the name.
        // Says why the new list would show another frame somewhere, or null. A first slicing has nothing to lose.
        static string TakenSpriteId(List<KeyValuePair<string, long>> before, List<KeyValuePair<string, long>> after)
        {
            if (before.Count == 0 || before.SequenceEqual(after))
            {
                return null;
            }
            // A name the sheet already had keeps its id.
            foreach (var sprite in after)
            {
                if (before.Any(b => b.Key == sprite.Key && b.Value != 0) && !before.Contains(sprite))
                {
                    string owner = before.FirstOrDefault(b => b.Value == sprite.Value).Key;
                    return TakesOver(sprite.Key, owner);
                }
            }
            // A new name may take the id of a sprite that is gone (a rename), not of one still in the list.
            var shared = after.Where(s => s.Value != 0).GroupBy(s => s.Value).FirstOrDefault(g => g.Count() > 1);
            if (shared != null)
            {
                var owner = shared.FirstOrDefault(s => before.Contains(s));
                if (owner.Key == null)
                {
                    owner = shared.First();
                }
                var names = shared.Select(s => s.Key).ToList();
                names.Remove(owner.Key);
                return TakesOver(names[0], owner.Key);
            }
            return null;
        }

        static string TakesOver(string sprite, string owner)
        {
            return "sprite '" + sprite + "' would " + (owner != null ? "take over the id of '" + owner + "'" : "get another id")
                + ", prefabs that use it would show another frame. Use Texture.Sprites, it keeps the ids by name. Give m_InternalID and m_SpriteID for every sprite to write the raw list, ImporterExport -full lists them";
        }

        // The summary ImporterExport prints, its Platforms replaced by the named platforms' settings, overridden or not.
        static JObject TextureState(TextureImporter t, List<string> platforms)
        {
            JObject state = ImporterExportCommand.TextureSummary(t);
            state.Remove("Platforms");
            // SpriteSheet.Apply plans these one by one.
            state.Remove("Sprites");
            // The summary shows these two for a sprite only, a spec can set them on any texture.
            state["SpriteMode"] = t.spriteImportMode.ToString();
            state["PixelsPerUnit"] = Json.F(t.spritePixelsPerUnit);
            // The summary names these two only when they differ from WrapMode.
            state["WrapModeV"] = t.wrapModeV.ToString();
            state["WrapModeW"] = t.wrapModeW.ToString();
            foreach (string name in platforms)
            {
                TextureImporterPlatformSettings ps = t.GetPlatformTextureSettings(name);
                state["Platforms." + name] = new JObject
                {
                    ["Override"] = ps.overridden,
                    ["MaxSize"] = ps.maxTextureSize,
                    ["Format"] = ps.format.ToString(),
                    ["Compression"] = ps.textureCompression.ToString(),
                    ["CompressionQuality"] = ps.compressionQuality,
                    ["CrunchedCompression"] = ps.crunchedCompression,
                };
            }
            return state;
        }

        // As TextureState, for audio. SampleRate is compared whether or not it is in use.
        static JObject AudioState(AudioImporter a, List<string> platforms)
        {
            JObject state = ImporterExportCommand.AudioSummary(a);
            state.Remove("Platforms");
            state["SampleRate"] = (long)a.defaultSampleSettings.sampleRateOverride;
            foreach (string name in platforms)
            {
                if (!a.ContainsSampleSettingsOverride(name))
                {
                    state["Platforms." + name] = null;
                    continue;
                }
                AudioImporterSampleSettings s = a.GetOverrideSampleSettings(name);
                JObject block = ImporterExportCommand.SampleSummary(s);
                block["SampleRate"] = (long)s.sampleRateOverride;
                state["Platforms." + name] = block;
            }
            return state;
        }

        // {"Property": "Texture.<key>", "Before", "After"} for each key that changed.
        static void Diff(string prefix, JObject before, JObject after, List<JObject> changes)
        {
            foreach (string key in before.Properties().Select(p => p.Name).Union(after.Properties().Select(p => p.Name)).ToList())
            {
                JToken was = before[key] ?? JValue.CreateNull();
                JToken now = after[key] ?? JValue.CreateNull();
                if (!JToken.DeepEquals(was, now))
                {
                    changes.Add(new JObject { ["Property"] = prefix + "." + key, ["Before"] = was, ["After"] = now });
                }
            }
        }

        // The texture type changes other settings with it and WrapMode sets every direction, so these two go first,
        // wherever they stand in the block.
        static int Order(JProperty p)
        {
            string key = p.Name.ToLowerInvariant();
            return key == "texturetype" ? 0 : key == "wrapmode" ? 1 : 2;
        }

        internal static void ApplyTexture(TextureImporter t, JToken tex, List<string> errors)
        {
            foreach (JProperty p in ((JObject)tex).Properties().OrderBy(Order))
            {
                string error = null;
                JToken v = p.Value;
                try
                {
                    switch (p.Name.ToLowerInvariant())
                    {
                        case "sourcesize":
                            // Read-only, there so an exported summary feeds back unchanged.
                            break;
                        case "texturetype":
                            error = SetEnum<TextureImporterType>(v, t.textureType, x => t.textureType = x);
                            break;
                        case "textureshape":
                            error = SetEnum<TextureImporterShape>(v, t.textureShape, x => t.textureShape = x);
                            break;
                        case "srgb":
                            Set(Json.Bool(tex, p.Name, t.sRGBTexture), t.sRGBTexture, x => t.sRGBTexture = x);
                            break;
                        case "alphasource":
                            error = SetEnum<TextureImporterAlphaSource>(v, t.alphaSource, x => t.alphaSource = x);
                            break;
                        case "alphaistransparency":
                            Set(Json.Bool(tex, p.Name, t.alphaIsTransparency), t.alphaIsTransparency, x => t.alphaIsTransparency = x);
                            break;
                        case "readwrite":
                            Set(Json.Bool(tex, p.Name, t.isReadable), t.isReadable, x => t.isReadable = x);
                            break;
                        case "mipmaps":
                            Set(Json.Bool(tex, p.Name, t.mipmapEnabled), t.mipmapEnabled, x => t.mipmapEnabled = x);
                            break;
                        case "maxsize":
                            int size = Json.Int(tex, p.Name, t.maxTextureSize);
                            error = CheckSize(size);
                            if (error == null)
                            {
                                Set(size, t.maxTextureSize, x => t.maxTextureSize = x);
                            }
                            break;
                        case "compression":
                            error = SetEnum<TextureImporterCompression>(v, t.textureCompression, x => t.textureCompression = x);
                            break;
                        case "crunchedcompression":
                            Set(Json.Bool(tex, p.Name, t.crunchedCompression), t.crunchedCompression, x => t.crunchedCompression = x);
                            break;
                        case "compressionquality":
                            Set(Json.Int(tex, p.Name, t.compressionQuality), t.compressionQuality, x => t.compressionQuality = x);
                            break;
                        case "npotscale":
                            error = SetEnum<TextureImporterNPOTScale>(v, t.npotScale, x => t.npotScale = x);
                            break;
                        case "filtermode":
                            error = SetEnum<FilterMode>(v, t.filterMode, x => t.filterMode = x);
                            break;
                        case "wrapmode":
                            error = SetEnum<TextureWrapMode>(v, t.wrapModeU, x => t.wrapModeU = x)
                                ?? SetEnum<TextureWrapMode>(v, t.wrapModeV, x => t.wrapModeV = x)
                                ?? SetEnum<TextureWrapMode>(v, t.wrapModeW, x => t.wrapModeW = x);
                            break;
                        case "wrapmodev":
                            error = SetEnum<TextureWrapMode>(v, t.wrapModeV, x => t.wrapModeV = x);
                            break;
                        case "wrapmodew":
                            error = SetEnum<TextureWrapMode>(v, t.wrapModeW, x => t.wrapModeW = x);
                            break;
                        case "anisolevel":
                            Set(Json.Int(tex, p.Name, t.anisoLevel), t.anisoLevel, x => t.anisoLevel = x);
                            break;
                        case "spritemode":
                            error = SetEnum<SpriteImportMode>(v, t.spriteImportMode, x => t.spriteImportMode = x);
                            break;
                        case "pixelsperunit":
                            Set((float)(double)v, t.spritePixelsPerUnit, x => t.spritePixelsPerUnit = x);
                            break;
                        case "platforms":
                            error = ApplyPlatforms(t, v as JObject);
                            break;
                    }
                }
                catch (SpecValueException e)
                {
                    // N7-2: Json.Bool and Json.Int name the key, which the line below names already.
                    error = e.Message.StartsWith(p.Name + ": ") ? e.Message.Substring(p.Name.Length + 2) : e.Message;
                }
                catch (Exception)
                {
                    error = "bad value " + ValueCodec.Show(v);
                }
                if (error != null)
                {
                    errors.Add("Texture." + p.Name + ": " + error);
                    return;
                }
            }
        }

        // Platform names and block keys, checked for every target before the first one is reimported.
        static string CheckPlatforms(JToken platforms)
        {
            if (platforms == null)
            {
                return null;
            }
            var obj = platforms as JObject;
            if (obj == null)
            {
                return "expects {\"<platform>\": {\"Override\", \"MaxSize\", \"Format\", ...}}";
            }
            foreach (var kv in obj)
            {
                if (Array.IndexOf(PlatformNames, kv.Key) < 0)
                {
                    return "unknown platform '" + kv.Key + "'. Platforms: " + string.Join(", ", PlatformNames);
                }
                if (!(kv.Value is JObject))
                {
                    return kv.Key + " is an object of settings";
                }
                string strays = Json.UnknownKeys(kv.Value, "Override", "MaxSize", "Format", "Compression", "CompressionQuality", "CrunchedCompression");
                if (strays != null)
                {
                    return kv.Key + ": " + strays;
                }
            }
            return null;
        }

        static string ApplyPlatforms(TextureImporter t, JObject platforms)
        {
            if (platforms == null)
            {
                return "expects {\"<platform>\": {\"Override\", \"MaxSize\", \"Format\", ...}}";
            }
            foreach (var kv in platforms)
            {
                // Unity hands back fresh settings for any name, a typo would write an override nobody reads.
                if (Array.IndexOf(PlatformNames, kv.Key) < 0)
                {
                    return "unknown platform '" + kv.Key + "'. Platforms: " + string.Join(", ", PlatformNames);
                }
                TextureImporterPlatformSettings ps = t.GetPlatformTextureSettings(kv.Key);
                JToken block = kv.Value;
                string strays = Json.UnknownKeys(block, "Override", "MaxSize", "Format", "Compression", "CompressionQuality", "CrunchedCompression");
                if (strays != null)
                {
                    return kv.Key + ": " + strays;
                }
                var was = new TextureImporterPlatformSettings();
                ps.CopyTo(was);
                ps.overridden = Json.Bool(block, "Override", true);
                if (Json.Has(block, "MaxSize"))
                {
                    int size = Json.Int(block, "MaxSize", 2048);
                    string error = CheckSize(size);
                    if (error != null)
                    {
                        return kv.Key + ".MaxSize: " + error;
                    }
                    ps.maxTextureSize = size;
                }
                if (Json.Has(block, "Format"))
                {
                    TextureImporterFormat format;
                    if (!EnumNames.TryParse(Json.Str(block, "Format"), out format))
                    {
                        return kv.Key + ".Format: '" + Json.Str(block, "Format") + "' is not a TextureImporterFormat";
                    }
                    ps.format = format;
                }
                if (Json.Has(block, "Compression"))
                {
                    TextureImporterCompression c;
                    if (!EnumNames.TryParse(Json.Str(block, "Compression"), out c))
                    {
                        return kv.Key + ".Compression: '" + Json.Str(block, "Compression") + "' is not one of " + string.Join(", ", Enum.GetNames(typeof(TextureImporterCompression)));
                    }
                    ps.textureCompression = c;
                }
                if (Json.Has(block, "CompressionQuality"))
                {
                    ps.compressionQuality = Json.Int(block, "CompressionQuality", 50);
                }
                if (Json.Has(block, "CrunchedCompression"))
                {
                    ps.crunchedCompression = Json.Bool(block, "CrunchedCompression", false);
                }
                if (ps.overridden != was.overridden || ps.maxTextureSize != was.maxTextureSize || ps.format != was.format
                    || ps.textureCompression != was.textureCompression || ps.compressionQuality != was.compressionQuality
                    || ps.crunchedCompression != was.crunchedCompression)
                {
                    t.SetPlatformTextureSettings(ps);
                }
            }
            return null;
        }

        public static readonly string[] PlatformNames =
        {
            "Standalone", "Android", "iPhone", "tvOS", "WebGL", "Windows Store Apps", "PS4", "PS5", "XboxOne",
            "GameCoreXboxOne", "GameCoreXboxSeries", "Nintendo Switch", "Switch", "LinuxHeadlessSimulation", "Server", "VisionOS", "Lumin", "Stadia",
        };

        static string CheckSize(int size)
        {
            if (size < 32 || size > 16384 || (size & (size - 1)) != 0)
            {
                return size + " is not a power of two between 32 and 16384";
            }
            return null;
        }

        // Writing a value that is already there can change other settings: the type NormalMap switches off "create from
        // grayscale", for one. So only a new value is written.
        static void Set<T>(T value, T current, Action<T> set)
        {
            if (!EqualityComparer<T>.Default.Equals(value, current))
            {
                set(value);
            }
        }

        static string SetEnum<T>(JToken v, T current, Action<T> set) where T : struct
        {
            T value;
            string text = v.Type == JTokenType.String ? (string)v : null;
            if (text == null || !EnumNames.TryParse(text, out value))
            {
                return "'" + v + "' is not one of " + string.Join(", ", Enum.GetNames(typeof(T)));
            }
            Set(value, current, set);
            return null;
        }
    }
}
