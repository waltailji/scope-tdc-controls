using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Events;

namespace ScopeTdcControls
{
    /// <summary>
    /// A copy of a piece of the game's UI, made by hand instead of with Instantiate. The game checks
    /// its cached copy of a mod on every launch after the one that compiles it, and refuses any call
    /// to UnityEngine.Object.Instantiate (every overload: it matches by name), whatever the manifest's
    /// permissions; a mod that calls it is then skipped without a word in the log.
    ///
    /// Like Instantiate, it carries over what Unity saves of each component: public and [SerializeField]
    /// fields, with references to objects inside the copy pointing at their copies. Unlike it, every
    /// UnityEvent starts empty (none of the stock button's clicks), and the components the caller
    /// leaves out aren't made at all. The copy comes back inactive, so nothing in it wakes up before
    /// it has its settings: the caller finishes it, then switches it on.
    /// </summary>
    static class UiCopy
    {
        const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        static readonly HashSet<Type> loggedSkips = new HashSet<Type>();

        public static GameObject Copy(GameObject template, Transform parent, Func<Component, bool> leaveOut)
        {
            var map = new Dictionary<UnityEngine.Object, UnityEngine.Object>();
            var pairs = new List<KeyValuePair<Component, Component>>();
            var root = Build(template.transform, parent, true, map, pairs, leaveOut);
            foreach (var p in pairs) CopySettings(p.Key, p.Value, map);
            return root;
        }

        static GameObject Build(Transform src, Transform parent, bool isRoot, Dictionary<UnityEngine.Object, UnityEngine.Object> map,
                                List<KeyValuePair<Component, Component>> pairs, Func<Component, bool> leaveOut)
        {
            var go = src is RectTransform ? new GameObject(src.name, typeof(RectTransform)) : new GameObject(src.name);
            if (isRoot) go.SetActive(false);
            go.transform.SetParent(parent, false);
            if (!isRoot) go.SetActive(src.gameObject.activeSelf);
            go.layer = src.gameObject.layer;
            map[src.gameObject] = go;
            map[src] = go.transform;
            CopyTransform(src, go.transform);

            var seen = new Dictionary<Type, int>();
            foreach (var c in src.GetComponents<Component>())
            {
                if (c == null || c is Transform) continue; // (null: a missing script)
                if (leaveOut != null && leaveOut(c)) continue;
                var type = c.GetType();
                int k;
                seen.TryGetValue(type, out k);
                seen[type] = k + 1;

                // one a component before it brought along already (an Image's CanvasRenderer), else a new one
                Component copy = null;
                int found = 0;
                foreach (var existing in go.GetComponents(type))
                {
                    if (existing.GetType() != type) continue;
                    if (found++ == k) { copy = existing; break; }
                }
                if (copy == null) copy = go.AddComponent(type);
                if (copy == null) { LogSkip(type, "couldn't add it"); continue; }
                map[c] = copy;
                pairs.Add(new KeyValuePair<Component, Component>(c, copy));
            }

            foreach (Transform child in src) Build(child, go.transform, false, map, pairs, leaveOut);
            return go;
        }

        static void CopyTransform(Transform src, Transform dst)
        {
            var s = src as RectTransform;
            var d = dst as RectTransform;
            if (s != null && d != null)
            {
                d.anchorMin = s.anchorMin;
                d.anchorMax = s.anchorMax;
                d.pivot = s.pivot;
                d.sizeDelta = s.sizeDelta;
                d.anchoredPosition3D = s.anchoredPosition3D;
            }
            else dst.localPosition = src.localPosition;
            dst.localRotation = src.localRotation;
            dst.localScale = src.localScale;
        }

        static void CopySettings(Component src, Component dst, Dictionary<UnityEngine.Object, UnityEngine.Object> map)
        {
            var behaviour = src as Behaviour;
            if (behaviour != null) ((Behaviour)dst).enabled = behaviour.enabled;

            if (src is MonoBehaviour)
            {
                for (var t = src.GetType(); t != null && t != typeof(MonoBehaviour); t = t.BaseType)
                    foreach (var f in t.GetFields(Fields))
                    {
                        if (!Saved(f) || typeof(UnityEventBase).IsAssignableFrom(f.FieldType)) continue; // (its own, empty)
                        object v;
                        if (Value(f.GetValue(src), map, 0, out v)) f.SetValue(dst, v);
                    }
                return;
            }

            // the engine's own components keep their settings in the engine: the ones a button uses
            var cr = src as CanvasRenderer;
            if (cr != null) { ((CanvasRenderer)dst).cullTransparentMesh = cr.cullTransparentMesh; return; }
            var cg = src as CanvasGroup;
            if (cg != null)
            {
                var d = (CanvasGroup)dst;
                d.alpha = cg.alpha;
                d.interactable = cg.interactable;
                d.blocksRaycasts = cg.blocksRaycasts;
                d.ignoreParentGroups = cg.ignoreParentGroups;
                return;
            }
            var an = src as Animator;
            if (an != null)
            {
                var d = (Animator)dst;
                d.runtimeAnimatorController = an.runtimeAnimatorController;
                d.updateMode = an.updateMode;
                d.cullingMode = an.cullingMode;
                return;
            }
            LogSkip(src.GetType(), "its settings stay at their defaults");
        }

        /// <summary>A field Unity saves (and Instantiate copies).</summary>
        static bool Saved(FieldInfo f)
        {
            if (f.IsStatic || f.IsInitOnly || f.IsLiteral || f.IsNotSerialized) return false;
            return f.IsPublic || f.IsDefined(typeof(SerializeField), true) || f.IsDefined(typeof(SerializeReference), true);
        }

        /// <summary>A field's value for the copy; false leaves the copy's own.</summary>
        static bool Value(object v, Dictionary<UnityEngine.Object, UnityEngine.Object> map, int depth, out object result)
        {
            result = null;
            if (v == null) return true;
            var uo = v as UnityEngine.Object;
            if (uo != null)
            {
                UnityEngine.Object mine;
                result = map.TryGetValue(uo, out mine) ? mine : uo; // inside the copy: its copy; else the same (a sprite, a sound)
                return true;
            }
            var type = v.GetType();
            if (type.IsPrimitive || type.IsEnum || v is string) { result = v; return true; }
            if (v is UnityEventBase || v is Delegate || depth > 8) return false;

            if (type.IsArray)
            {
                var a = (Array)v;
                var copy = Array.CreateInstance(type.GetElementType(), a.Length);
                for (int i = 0; i < a.Length; i++)
                {
                    object e;
                    if (Value(a.GetValue(i), map, depth + 1, out e)) copy.SetValue(e, i);
                }
                result = copy;
                return true;
            }
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
            {
                IList list;
                try { list = (IList)Activator.CreateInstance(type); }
                catch { return false; }
                foreach (var item in (IList)v)
                {
                    object e;
                    list.Add(Value(item, map, depth + 1, out e) ? e : null);
                }
                result = list;
                return true;
            }

            object into;
            if (type.IsValueType) into = v; // (already a boxed copy)
            else
            {
                if (!type.IsDefined(typeof(SerializableAttribute), false)) return false; // Unity doesn't save it
                try { into = Activator.CreateInstance(type, true); }
                catch { return false; }
            }
            for (var t = type; t != null && t != typeof(object) && t != typeof(ValueType); t = t.BaseType)
                foreach (var f in t.GetFields(Fields))
                {
                    if (!Saved(f)) continue;
                    object fv;
                    if (Value(f.GetValue(v), map, depth + 1, out fv)) f.SetValue(into, fv);
                }
            result = into;
            return true;
        }

        static void LogSkip(Type type, string why)
        {
            if (loggedSkips.Add(type))
                Debug.LogWarning(ScopeTdcControlsMod.Tag + " copying a stock button: " + type.FullName + " left out (" + why + ")");
        }
    }
}
