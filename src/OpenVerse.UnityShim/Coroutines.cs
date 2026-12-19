using System;
using System.Collections;

namespace UnityEngine;

public class MonoBehaviour : Behaviour
{
    // Nothing ticks frames here, so a coroutine runs to the end at once. The cap ends "while (!done) yield return null"
    public Coroutine StartCoroutine(IEnumerator r) { if (Scheduler != null) return Scheduler(r); Drain(r, 0); return null; }

    public static Func<IEnumerator, Coroutine> Scheduler;
    public Coroutine StartCoroutine(string method) => null;

    static void Drain(IEnumerator r, int depth)
    {
        if (r == null || depth > 32) return;
        for (int i = 0; i < 10000; i++)
        {
            bool moved;
            try { moved = r.MoveNext(); } catch { break; }
            if (!moved) break;
            if (r.Current is IEnumerator inner) Drain(inner, depth + 1);
        }
    }

    public void StopCoroutine(IEnumerator r) { }
    public void StopCoroutine(Coroutine c) { }
    public void StopAllCoroutines() { }
}

public class Coroutine { }

public class AsyncOperation
{
    public bool isDone => true;
    public float progress => 1f;
    public int priority { get; set; }
    public bool allowSceneActivation { get; set; }
}

public class ResourceRequest : AsyncOperation
{
    public Object asset => null;
}

public class WaitForEndOfFrame { }
public class WaitForFixedUpdate { }

public class WaitForSeconds
{
    public WaitForSeconds(float seconds) { }
}

public class WaitForSecondsRealtime
{
    public float waitTime { get => 0f; set { } }
    public bool keepWaiting => false;
    public WaitForSecondsRealtime(float time) { }
}

public class WaitUntil
{
    public bool keepWaiting => false;
    public WaitUntil(Func<bool> predicate) { }
}

public class WaitWhile
{
    public bool keepWaiting => false;
    public WaitWhile(Func<bool> predicate) { }
}
