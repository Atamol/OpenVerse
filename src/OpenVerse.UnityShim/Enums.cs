namespace UnityEngine;

public enum CameraClearFlags { Skybox = 1, Color = 2, SolidColor = 2, Depth = 3, Nothing = 4 }
public enum ColorSpace { Uninitialized = -1, Gamma, Linear }

public enum ComputeBufferType
{
    Default = 0,
    Raw = 1,
    Append = 2,
    Counter = 4,
    Constant = 8,
    Structured = 16,
    DrawIndirect = 256,
    IndirectArguments = 256,
    GPUMemory = 512
}

public enum CursorLockMode { None, Locked, Confined }
public enum DepthTextureMode { None = 0, Depth = 1, DepthNormals = 2, MotionVectors = 4 }
public enum FilterMode { Point, Bilinear, Trilinear }
public enum FogMode { Linear = 1, Exponential, ExponentialSquared }
public enum GradientMode { Blend, Fixed }

public enum HideFlags
{
    None = 0,
    HideInHierarchy = 1,
    HideInInspector = 2,
    DontSaveInEditor = 4,
    NotEditable = 8,
    DontSaveInBuild = 16,
    DontUnloadUnusedAsset = 32,
    DontSave = 52,
    HideAndDontSave = 61
}

public enum KeyCode { None = 0, Escape = 27, Space = 32, Return = 13 }
public enum LogType { Error, Assert, Warning, Log, Exception }
public enum MeshTopology { Triangles = 0, Quads = 2, Lines = 3, LineStrip = 4, Points = 5 }
public enum NetworkReachability { NotReachable, ReachableViaCarrierDataNetwork, ReachableViaLocalAreaNetwork }
public enum RenderTextureFormat { ARGB32 = 0, Depth = 1, ARGBHalf = 2, Default = 7 }
public enum RenderTextureReadWrite { Default, Linear, sRGB }

public enum RuntimeInitializeLoadType
{
    AfterSceneLoad,
    BeforeSceneLoad,
    AfterAssembliesLoaded,
    BeforeSplashScreen,
    SubsystemRegistration
}

public enum RuntimePlatform { WindowsPlayer = 2, WindowsEditor = 7, Android = 11, IPhonePlayer = 8, OSXPlayer = 1 }
public enum ScreenOrientation { Portrait = 1, LandscapeLeft = 3, LandscapeRight = 4, AutoRotation = 5 }
public enum SendMessageOptions { RequireReceiver, DontRequireReceiver }
public enum Space { World, Self }
public enum SpriteMaskInteraction { None, VisibleInsideMask, VisibleOutsideMask }
public enum SystemLanguage { Japanese = 13, English = 10, Unknown = 42 }
public enum TextureFormat { Alpha8 = 1, RGBA32 = 4, ARGB32 = 5, RGB24 = 3 }
public enum TextureWrapMode { Repeat, Clamp, Mirror, MirrorOnce }
public enum TransparencySortMode { Default, Perspective, Orthographic, CustomAxis }
public enum WrapMode { Once = 1, Loop = 2, PingPong = 4, Default = 0, ClampForever = 8, Clamp = 1 }
