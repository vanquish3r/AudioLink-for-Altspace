// AudioLink for Altspace: the Visual Scripting graph that feeds AudioLink, made from this file.
//
// Altspace worlds can't run AudioLink's own C# (AudioLink.cs), so a graph does its job: every frame it reads the
// last 4092 samples of the sound with AudioSource.GetOutputData, as AudioLink.cs does, and gives them to the
// unchanged AudioLink.shader in mat_AudioLink (_Samples0L to _Samples3R, 1023 each). Only the AudioSources it
// is pointed at count, never the AudioListener's mix, so people's voices don't move it.
//
// Where the sound comes from (the graph looks again every second, so it follows the player as it changes):
//   audioSource, audioSourceRight   set these on the AudioLink object to use your own AudioSource(s); the right
//                                   one is optional (without it the left is used for both sides).
//   SourceRoots                     otherwise, objects whose child AudioSources play the sound. By default the
//                                   scene's "Fire-V-Player World Video", under which Fire-V-Player puts its world
//                                   video player's screen (speakers "Video Sound FrontLeft", "...FrontRight" and so
//                                   on, or one speaker).
//   SearchPoints, SearchRadius      and objects with a collider on the UI layer within SearchRadius of these (their
//                                   whole object, from the top): Fire-V-Player's BS Browser screen, whose speaker is
//                                   "OraSpeaker", isn't under anything the space has, so put a point at the screen.
//   SpeakerName1, SpeakerName2      only AudioSources with one of these in their name count ("Video Sound" and
//                                   "Speaker"), so the space's own sounds never do. A speaker with "Right" in its name
//                                   is the right side; one with "Left" (or the first other one), the left.
// A sound that plays outside Unity (the Altspace space page, or a BS Browser page on Quest, which plays its
// own sound) can't be read, and neither can a muted one (Unity stops working on a source it can't hear): then
// AudioLink gets silence.
//
// Altspace's graphs can only use the members on the SDK's list (VsStubsAllowed): no GameObject.Find and no
// System.Array, so the four 1023-sample blocks AudioLink.cs copies out of one 4092-sample read are four reads
// instead, of the newest 1023, 2046, 3069 and 4092 samples, each given whole to its _Samples property: the shader's
// arrays hold 1023, so it gets the first 1023 values of each (the oldest come first), which is the block.
//
// GameObject > AudioLink > AudioLink for Altspace adds the AudioLink object (or updates the selected one) and
// writes the graph to Assets/AudioLink for Altspace/AudioLink.asset. Tools > AudioLink > Write Altspace Graph writes
// the graph again after this file changes.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unity.VisualScripting;
using UnityEditor;
using UnityEngine;

namespace AudioLink.Altspace.EditorTools
{
    internal static class AudioLinkAltspaceGraph
    {
        const string Folder = "Assets/AudioLink for Altspace";
        const string GraphPath = Folder + "/AudioLink.asset";
        const string ObjectName = "AudioLink";
        const string PackageRoot = "Packages/com.llealloo.audiolink/Runtime/";
        const string MaterialPath = PackageRoot + "Materials/mat_AudioLink.mat";
        const string TexturePath = PackageRoot + "RenderTextures/rt_AudioLink.asset";
        // Fire-V-Player's world video home (see the header).
        const string WorldVideoName = "Fire-V-Player World Video";
        // AudioLink.cs's buffers: four blocks of 1023 samples per side.
        const int Block = 1023;
        // Clicks only reach colliders on the UI layer (5), so Fire-V-Player's screens are on it.
        const int UILayerMask = 1 << 5;

        [MenuItem("GameObject/AudioLink/AudioLink for Altspace", false, 10)]
        static void AddToScene()
        {
            var graph = WriteGraph();
            if (graph == null) return;
            var go = Selection.activeGameObject != null && Selection.activeGameObject.scene.IsValid() &&
                     Selection.activeGameObject.GetComponent<ScriptMachine>() != null ? Selection.activeGameObject : null;
            if (go == null)
            {
                go = new GameObject(ObjectName);
                Undo.RegisterCreatedObjectUndo(go, "Add AudioLink for Altspace");
            }
            var machine = go.GetComponent<ScriptMachine>() ?? Undo.AddComponent<ScriptMachine>(go);
            machine.nest.source = GraphSource.Macro;
            machine.nest.macro = graph;
            SetVariables(go);
            Selection.activeGameObject = go;
            EditorUtility.SetDirty(go);
        }

        [MenuItem("Tools/AudioLink/Write Altspace Graph")]
        static void Rewrite()
        {
            var graph = WriteGraph();
            if (graph == null) return;
            foreach (var m in UnityEngine.Object.FindObjectsByType<ScriptMachine>(FindObjectsInactive.Include, FindObjectsSortMode.InstanceID))
            {
                if (m.nest.macro != graph) continue;
                SetVariables(m.gameObject);
                EditorUtility.SetDirty(m.gameObject);
            }
            Debug.Log("[AudioLink] Wrote " + GraphPath + " again.");
        }

        /// <summary>The object's variables: the material, texture and buffers, and the sources, keeping ones already set.</summary>
        static void SetVariables(GameObject go)
        {
            var vars = Variables.Object(go);
            vars.Set("audioMaterial", AssetDatabase.LoadAssetAtPath<Material>(MaterialPath));
            vars.Set("audioRenderTexture", AssetDatabase.LoadAssetAtPath<CustomRenderTexture>(TexturePath));
            if (!vars.IsDefined("audioSource")) vars.Set("audioSource", null);
            if (!vars.IsDefined("audioSourceRight")) vars.Set("audioSourceRight", null);
            if (!vars.IsDefined("SourceRoots"))
            {
                var roots = new AotList();
                var home = go.scene.GetRootGameObjects().FirstOrDefault(r => r.name == WorldVideoName);
                if (home != null) roots.Add(home);
                vars.Set("SourceRoots", roots);
            }
            if (!vars.IsDefined("SearchPoints")) vars.Set("SearchPoints", new AotList());
            if (!vars.IsDefined("SearchRadius")) vars.Set("SearchRadius", 1f);
            if (!vars.IsDefined("SpeakerName1")) vars.Set("SpeakerName1", "Video Sound");
            if (!vars.IsDefined("SpeakerName2")) vars.Set("SpeakerName2", "Speaker");
            // The buffers (graphs can't make arrays): the newest 1023, 2046, 3069 and 4092 samples of each side.
            for (var k = 1; k <= 4; k++)
            {
                vars.Set("L" + k, new float[Block * k]);
                vars.Set("R" + k, new float[Block * k]);
            }
            vars.Set("Zero", new float[Block]);
            vars.Set("Left", null);
            vars.Set("Right", null);
            vars.Set("FindAt", 0f);
            vars.Set("Sending", false);
        }

        static ScriptGraphAsset WriteGraph()
        {
            if (AssetDatabase.LoadAssetAtPath<Material>(MaterialPath) == null)
            {
                Debug.LogError("[AudioLink] " + MaterialPath + " is missing: add the AudioLink package first.");
                return null;
            }
            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets", Path.GetFileName(Folder));
            var asset = AssetDatabase.LoadAssetAtPath<ScriptGraphAsset>(GraphPath);
            var b = new Builder();
            Build(b);
            if (asset == null)
            {
                asset = ScriptableObject.CreateInstance<ScriptGraphAsset>();
                asset.graph = b.Graph;
                AssetDatabase.CreateAsset(asset, GraphPath);
            }
            else
            {
                asset.graph = b.Graph;
                EditorUtility.SetDirty(asset);
            }
            AssetDatabase.SaveAssets();
            return asset;
        }

        static readonly string[] Blocks = { "_Samples0", "_Samples1", "_Samples2", "_Samples3" };

        static void Build(Builder b)
        {
            // Start: AudioLink's texture for every shader, and each _Samples property set with 1023 values, which fixes
            // its length (see the header).
            b.At(0, 0);
            var start = b.Add(new Start());
            var global = b.Invoke(typeof(Shader), "SetGlobalTexture", typeof(string), typeof(Texture));
            global.defaultValues["%name"] = "_AudioTexture";
            var o = b.Call(start.trigger, global, null, ("%value", b.Get("audioRenderTexture")));
            b.Silence(o);

            b.At(0, 300);
            var update = b.Add(new Update());
            var steps = b.Add(new Sequence { outputCount = 2 });
            b.C(update.trigger, steps.enter);

            // Once a second: the sources again.
            b.At(200, 500);
            ValueOutput Now() => b.Member(typeof(Time), "time", null);
            var due = b.If(steps.multiOutputs[0], b.Ge(Now(), b.Get("FindAt")));
            o = b.Set(due.ifTrue, "FindAt", b.FPlus(Now(), b.Lit(1f)));
            o = b.Set(o, "Left", b.Get("audioSource"));
            o = b.Set(o, "Right", b.Get("audioSourceRight"));
            var found = b.Add(new Sequence { outputCount = 2 });
            b.C(o, found.enter);
            var own = b.NotNull(found.multiOutputs[0], b.Get("Left"));
            var looks = b.Add(new Sequence { outputCount = 2 });
            b.C(own.ifNull, looks.enter);

            // The speakers under an object (from a SourceRoots entry, or a UI collider's top object).
            b.At(200, 700);
            var check = b.Event("AudioLinkCheck", 1);
            var children = b.Invoke(typeof(GameObject), "GetComponentsInChildren", typeof(Type), typeof(bool));
            children.defaultValues["%type"] = typeof(AudioSource);
            children.defaultValues["%includeInactive"] = false;
            var rootOk = b.NotNull(check.trigger, check.argumentPorts[0]);
            o = b.Call(rootOk.ifNotNull, children, check.argumentPorts[0]);
            var speakers = b.Add(new ForEach());
            b.V(children.result, speakers.collection);
            b.C(o, speakers.enter);
            ValueOutput NameHas(ValueOutput part)
            {
                var has = b.Invoke(typeof(string), "Contains", typeof(string));
                b.V(b.Member(typeof(Component), "name", speakers.currentItem), has.target);
                b.V(part, Builder.In(has, "%value"));
                return has.result;
            }
            var ours = b.If(speakers.body, b.Or(NameHas(b.Get("SpeakerName1")), NameHas(b.Get("SpeakerName2"))));
            var right = b.If(ours.ifTrue, NameHas(b.Lit("Right")));
            b.Set(right.ifTrue, "Right", speakers.currentItem);
            var noLeft = b.NotNull(right.ifFalse, b.Get("Left"));
            b.Set(noLeft.ifNull, "Left", speakers.currentItem);
            var left = b.If(noLeft.ifNotNull, NameHas(b.Lit("Left")));
            b.Set(left.ifTrue, "Left", speakers.currentItem);

            b.At(200, 1000);
            var roots = b.Add(new ForEach());
            b.V(b.Get("SourceRoots"), roots.collection);
            b.C(looks.multiOutputs[0], roots.enter);
            b.Trigger(roots.body, "AudioLinkCheck", roots.currentItem);

            b.At(200, 1150);
            var points = b.Add(new ForEach());
            b.V(b.Get("SearchPoints"), points.collection);
            b.C(looks.multiOutputs[1], points.enter);
            var pointOk = b.NotNull(points.body, points.currentItem);
            var overlap = b.Invoke(typeof(Physics), "OverlapSphere", typeof(Vector3), typeof(float), typeof(int), typeof(QueryTriggerInteraction));
            overlap.defaultValues["%layerMask"] = UILayerMask;
            overlap.defaultValues["%queryTriggerInteraction"] = QueryTriggerInteraction.Collide;
            o = b.Call(pointOk.ifNotNull, overlap, null, ("%position", b.Member(typeof(Transform), "position", points.currentItem)),
                ("%radius", b.Get("SearchRadius")));
            var hits = b.Add(new ForEach());
            b.V(overlap.result, hits.collection);
            b.C(o, hits.enter);
            var top = b.Member(typeof(Transform), "gameObject", b.Member(typeof(Transform), "root", b.Member(typeof(Component), "transform", hits.currentItem)));
            b.Trigger(hits.body, "AudioLinkCheck", top);

            // One speaker plays both sides.
            b.At(200, 1300);
            var noRight = b.NotNull(found.multiOutputs[1], b.Get("Right"));
            b.Set(noRight.ifNull, "Right", b.Get("Left"));

            // Every frame: the samples, as AudioLink.cs sends them; silence once when the sound goes.
            b.At(200, 1500);
            var have = b.NotNull(steps.multiOutputs[1], b.Get("Left"));
            o = have.ifNotNull;
            foreach (var side in new[] { "L", "R" })
                for (var k = 1; k <= 4; k++)
                {
                    var read = b.Invoke(typeof(AudioSource), "GetOutputData", typeof(float[]), typeof(int));
                    read.defaultValues["%channel"] = 0;
                    o = b.Call(o, read, b.Get(side == "L" ? "Left" : "Right"), ("%samples", b.Get(side + k)));
                }
            // The newest 4092 samples hold the oldest block (_Samples0), and the newest 1023 the newest (_Samples3).
            foreach (var side in new[] { "L", "R" })
                for (var k = 0; k < 4; k++)
                    o = b.SetSamples(o, Blocks[k] + side, side + (4 - k));
            var volume = b.Invoke(typeof(Mathf), "Clamp", typeof(float), typeof(float), typeof(float));
            b.V(b.Member(typeof(AudioSource), "volume", b.Get("Left")), Builder.In(volume, "%value"));
            volume.defaultValues["%min"] = 0.01f;
            volume.defaultValues["%max"] = 1f;
            var setVolume = b.Invoke(typeof(Material), "SetFloat", typeof(string), typeof(float));
            setVolume.defaultValues["%name"] = "_SourceVolume";
            o = b.Call(o, setVolume, b.Get("audioMaterial"), ("%value", volume.result));
            b.Set(o, "Sending", b.Lit(true));

            b.At(200, 1800);
            var was = b.If(have.ifNull, b.Get("Sending"));
            b.Set(b.Silence(was.ifTrue), "Sending", b.Lit(false));
        }

        sealed class Builder
        {
            public readonly FlowGraph Graph = new FlowGraph();
            float x, y;
            public void At(float nx, float ny) { x = nx; y = ny; }
            public T Add<T>(T unit) where T : IUnit
            {
                Graph.units.Add(unit);
                unit.position = new Vector2(x, y);
                x += 200;
                return unit;
            }
            public void C(ControlOutput a, ControlInput b) => Graph.controlConnections.Add(new ControlConnection(a, b));
            public void V(ValueOutput a, ValueInput b) => Graph.valueConnections.Add(new ValueConnection(a, b));
            public static ValueInput In(IUnit u, string key) =>
                u.valueInputs.FirstOrDefault(p => p.key == key) ?? throw new Exception(u.GetType().Name + " has no input " + key);
            public ControlOutput Then(ControlOutput from, IUnit unit)
            {
                if (from != null) C(from, unit.controlInputs.First());
                return unit.controlOutputs.FirstOrDefault();
            }
            public ValueOutput Get(string name)
            {
                var u = Add(new GetVariable { kind = VariableKind.Object });
                u.defaultValues["name"] = name;
                return u.value;
            }
            public ControlOutput Set(ControlOutput from, string name, ValueOutput value)
            {
                var u = Add(new SetVariable { kind = VariableKind.Object });
                u.defaultValues["name"] = name;
                V(value, u.input);
                return Then(from, u);
            }
            public ValueOutput Lit<T>(T value) => Add(new Literal(typeof(T), value)).output;
            public InvokeMember Invoke(Type type, string name, params Type[] args) => Add(new InvokeMember(new Member(type, name, args)));
            public ControlOutput Call(ControlOutput from, InvokeMember call, ValueOutput target, params (string, ValueOutput)[] args)
            {
                if (target != null) V(target, call.target);
                foreach (var (key, value) in args) V(value, In(call, key));
                return Then(from, call);
            }
            public ValueOutput Member(Type type, string name, ValueOutput target)
            {
                var u = Add(new GetMember(new Member(type, name)));
                if (target != null) V(target, u.target);
                return u.value;
            }
            public If If(ControlOutput from, ValueOutput condition)
            {
                var u = Add(new If());
                V(condition, u.condition);
                if (from != null) C(from, u.enter);
                return u;
            }
            public NullCheck NotNull(ControlOutput from, ValueOutput value)
            {
                var u = Add(new NullCheck());
                V(value, u.input);
                if (from != null) C(from, u.enter);
                return u;
            }
            public ValueOutput Ge(ValueOutput a, ValueOutput b)
            {
                var u = Add(new GreaterOrEqual());
                V(a, u.a);
                V(b, u.b);
                return u.comparison;
            }
            public ValueOutput FPlus(ValueOutput a, ValueOutput b)
            {
                var u = Add(new ScalarSum());
                V(a, In(u, "0"));
                V(b, In(u, "1"));
                return u.sum;
            }
            public ValueOutput Or(ValueOutput a, ValueOutput b)
            {
                var u = Add(new Or());
                V(a, u.a);
                V(b, u.b);
                return u.result;
            }
            public ControlOutput SetSamples(ControlOutput o, string property, string array)
            {
                var u = Invoke(typeof(Material), "SetFloatArray", typeof(string), typeof(float[]));
                u.defaultValues["%name"] = property;
                return Call(o, u, Get("audioMaterial"), ("%values", Get(array)));
            }
            /// <summary>Every _Samples property set to 1023 zeros.</summary>
            public ControlOutput Silence(ControlOutput o)
            {
                foreach (var side in new[] { "L", "R" })
                    foreach (var block in Blocks)
                        o = SetSamples(o, block + side, "Zero");
                return o;
            }
            public CustomEvent Event(string name, int arguments)
            {
                var u = Add(new CustomEvent { argumentCount = arguments });
                u.defaultValues["name"] = name;
                return u;
            }
            /// <summary>Triggers the custom event on this object with one argument.</summary>
            public ControlOutput Trigger(ControlOutput o, string name, ValueOutput argument)
            {
                var u = Add(new TriggerCustomEvent { argumentCount = 1 });
                u.defaultValues["name"] = name;
                V(argument, u.arguments[0]);
                return Then(o, u);
            }
        }
    }
}
