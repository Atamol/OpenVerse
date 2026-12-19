using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace UnityEngine;

public class Object
{
    public HideFlags hideFlags { get => HideFlags.None; set { } }
    public string name { get; set; } = "";
    public int GetInstanceID() => 0;
    public static void Destroy(Object o) { }
    public static void Destroy(Object o, float t) { }
    // Instantiate(null) has to stay null, as the client skips building its UI on that check
    public static T Instantiate<T>(T original) where T : Object => original;
    public static T Instantiate<T>(T original, Transform parent) where T : Object => original;
    public static T Instantiate<T>(T original, Transform parent, bool worldPositionStays) where T : Object => original;
    public static Object Instantiate(Object original) => original;
    public static Object Instantiate(Object original, Transform parent) => original;
    public static Object Instantiate(Object original, Transform parent, bool worldPositionStays) => original;
    public static Object Instantiate(Object original, Vector3 position, Quaternion rotation) => original;
    public static Object Instantiate(Object original, Vector3 position, Quaternion rotation, Transform parent) => original;
    public static void DontDestroyOnLoad(Object o) { }
    public static T FindObjectOfType<T>() where T : Object => null;
    public static T[] FindObjectsOfType<T>() where T : Object => Array.Empty<T>();
    public override string ToString() => name;
    public static bool operator ==(Object a, Object b) => (object)a == b;
    public static bool operator !=(Object a, Object b) => (object)a != b;
    public override bool Equals(object o) => (object)this == o;
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
    public static void DestroyImmediate(Object o) { }
    public static implicit operator bool(Object o) => (object)o != null;
}

public class Component : Object
{
    GameObject _go;
    public string tag { get => null; set { } }
    public GameObject gameObject { get => _go ?? (_go = new GameObject()); set => _go = value; }
    public Transform transform => gameObject.transform;
    public Component GetComponentInChildren(Type t, bool includeInactive) => null;
    public Component GetComponentInChildren(Type t) => null;
    public Component[] GetComponentsInChildren(Type t, bool includeInactive) => null;
    public Component[] GetComponentsInChildren(Type t) => null;
    public Component GetComponentInParent(Type t) => null;
    public Component[] GetComponents(Type type) => null;
    public bool CompareTag(string tag) => false;
    public T GetComponent<T>() where T : class => gameObject.GetComponent<T>();
}

public class Behaviour : Component
{
    public bool isActiveAndEnabled => false;
    public bool enabled { get; set; } = true;
}

public class GameObject : Object
{
    Transform _tf;
    public int layer { get => 0; set { } }
    public bool activeInHierarchy => false;
    public string tag { get => null; set { } }
    public GameObject gameObject => null;
    public bool activeSelf { get; private set; } = true;
    public Transform transform => _tf ?? (_tf = new Transform());
    public Component GetComponentInChildren(Type type, bool includeInactive) => null;
    public Component GetComponentInChildren(Type type) => null;
    public Component GetComponentInParent(Type type, bool includeInactive) => null;
    public Component GetComponentInParent(Type type) => null;
    public Component[] GetComponents(Type type) => null;
    public Component[] GetComponentsInChildren(Type type) => null;
    public Component[] GetComponentsInChildren(Type type, bool includeInactive) => null;
    public bool CompareTag(string tag) => false;
    public static GameObject Find(string name) => null;
    public GameObject() { }
    public GameObject(string n) => name = n;
    public void SetActive(bool v) => activeSelf = v;

    // Callers never check for null, so a component is made on demand
    readonly Dictionary<Type, object> _components = new Dictionary<Type, object>();

    public T GetComponent<T>() where T : class
    {
        if (_components.TryGetValue(typeof(T), out var c)) return (T)c;
        object made = null;
        try { made = Activator.CreateInstance(typeof(T), nonPublic: true); } catch { }
        if (made is Component comp) comp.gameObject = this;
        _components[typeof(T)] = made;
        return (T)made;
    }

    public T AddComponent<T>() where T : class, new() => GetComponent<T>();
}

public class Transform : Component, IEnumerable
{
    public Vector3 right { get => default; set { } }
    public Vector3 up { get => default; set { } }
    public Vector3 forward { get => default; set { } }
    public Matrix4x4 worldToLocalMatrix => default;
    public Matrix4x4 localToWorldMatrix => default;
    public Vector3 lossyScale => default;
    public bool hasChanged { get => false; set { } }
    public Vector3 position { get; set; }
    public Vector3 localPosition { get; set; }
    public Vector3 localScale { get; set; } = Vector3.one;
    public Vector3 eulerAngles { get; set; }
    public Vector3 localEulerAngles { get; set; }
    public Quaternion rotation { get; set; } = Quaternion.identity;
    public Quaternion localRotation { get; set; } = Quaternion.identity;
    public Transform parent { get; set; }
    public int childCount => 0;
    public Vector3 TransformDirection(Vector3 direction) => default;
    public Vector3 TransformDirection(float x, float y, float z) => default;
    public Vector3 InverseTransformDirection(Vector3 direction) => default;
    public Vector3 InverseTransformDirection(float x, float y, float z) => default;
    public Vector3 TransformPoint(Vector3 position) => default;
    public Vector3 TransformPoint(float x, float y, float z) => default;
    public Vector3 InverseTransformPoint(Vector3 position) => default;
    public Vector3 InverseTransformPoint(float x, float y, float z) => default;
    public Transform Find(string n) => null;
    public Transform GetChild(int i) => null;
    public void SetParent(Transform p) => parent = p;
    public void SetParent(Transform p, bool worldPositionStays) => parent = p;
    public void SetAsLastSibling() { }
    public void SetAsFirstSibling() { }
    public void SetSiblingIndex(int i) { }
    public int GetSiblingIndex() => 0;
    public void Translate(Vector3 t) { }
    public void Rotate(Vector3 r) { }
    public IEnumerator GetEnumerator() { yield break; }
}

public class RectTransform : Transform
{
    public Rect rect => default;
    public Vector2 sizeDelta { get; set; }
    public Vector2 anchoredPosition { get; set; }
}

public class ScriptableObject : Object { }
