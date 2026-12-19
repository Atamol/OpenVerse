using System;

namespace UnityEngine;

public class AddComponentMenu : Attribute
{
    public string componentMenu => null;
    public int componentOrder => 0;
    public AddComponentMenu(string menuName) { }
    public AddComponentMenu(string menuName, int order) { }
}

public class ContextMenu : Attribute
{
    public string menuItem;
    public bool validate;
    public int priority;
    public ContextMenu(string itemName) { }
    public ContextMenu(string itemName, bool isValidateFunction) { }
    public ContextMenu(string itemName, bool isValidateFunction, int priority) { }
}

public class DisallowMultipleComponent : Attribute { }
public class ExecuteAlways : Attribute { }
public class ExecuteInEditMode : Attribute { }

public class HeaderAttribute
{
    public string header;
    public HeaderAttribute(string header) { }
}

public class HideInInspector : Attribute { }
public class ImageEffectOpaque : Attribute { }
public class ImageEffectTransformsToLDR : Attribute { }

public class MultilineAttribute
{
    public int lines;
    public MultilineAttribute() { }
    public MultilineAttribute(int lines) { }
}

public class RangeAttribute
{
    public float min, max;
    public RangeAttribute(float min, float max) { }
}

public class RequireComponent : Attribute
{
    public Type m_Type0, m_Type1, m_Type2;
    public RequireComponent(Type requiredComponent) { }
    public RequireComponent(Type requiredComponent, Type requiredComponent2) { }
    public RequireComponent(Type requiredComponent, Type requiredComponent2, Type requiredComponent3) { }
}

public class RuntimeInitializeOnLoadMethodAttribute
{
    public RuntimeInitializeLoadType loadType { get => RuntimeInitializeLoadType.AfterSceneLoad; set { } }
    public RuntimeInitializeOnLoadMethodAttribute() { }
    public RuntimeInitializeOnLoadMethodAttribute(RuntimeInitializeLoadType loadType) { }
}

public class SerializeField : Attribute { }

public class TooltipAttribute
{
    public string tooltip;
    public TooltipAttribute(string tooltip) { }
}
