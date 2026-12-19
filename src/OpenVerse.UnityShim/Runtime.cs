using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace UnityEngine;

public class Application
{
    public static string streamingAssetsPath => null;
    public static NetworkReachability internetReachability => NetworkReachability.NotReachable;
    public static string persistentDataPath => Path.GetTempPath();
    public static string dataPath => Path.GetTempPath();
    public static string temporaryCachePath => Path.GetTempPath();
    public static bool isEditor => false;
    public static bool isPlaying => true;
    public static RuntimePlatform platform => RuntimePlatform.WindowsPlayer;
    public static string version => "1.0";
    public static string unityVersion => "2021.3.0f1";
    public static int targetFrameRate { get; set; } = 60;
    public static SystemLanguage systemLanguage => SystemLanguage.Japanese;
    public static event Func<bool> wantsToQuit;
    public static void Quit() { }
}

public static class Time
{
    public static float timeSinceLevelLoad => 0f;
    public static float unscaledTime => 0f;
    public static float fixedDeltaTime { get => 0f; set { } }
    public static float smoothDeltaTime => 0f;
    public static float timeScale { get => 0f; set { } }
    public static int frameCount => 0;
    public static float time => (float)(DateTime.UtcNow - Epoch).TotalSeconds;
    public static float deltaTime { get; set; } = 1f / 60f;
    public static float unscaledDeltaTime { get; set; } = 1f / 60f;
    public static float realtimeSinceStartup => time;
    static readonly DateTime Epoch = DateTime.UtcNow;
}

public static class Debug
{
    public static bool isDebugBuild => false;
    public static void Log(object m) { }
    public static void LogWarning(object m) { }
    public static void LogError(object m) { }
    public static void LogException(Exception e) { }
}

public static class StackTraceUtility
{
    public static string ExtractStackTrace() => null;
    public static string ExtractStringFromException(object exception) => null;
}

public static class Random
{
    public struct State { }
    static System.Random _r = new System.Random(12345);
    public static float value => (float)_r.NextDouble();
    public static Vector3 insideUnitSphere => Vector3.zero;
    public static Vector2 insideUnitCircle => Vector2.zero;
    public static State state { get; set; }
    public static void InitState(int seed) => _r = new System.Random(seed);
    public static int Range(int minInclusive, int maxExclusive) => _r.Next(minInclusive, maxExclusive);
    public static float Range(float min, float max) => (float)(min + _r.NextDouble() * (max - min));
}

public static class PlayerPrefs
{
    static readonly Dictionary<string, object> _v = new Dictionary<string, object>();
    public static void SetInt(string k, int v) => _v[k] = v;
    public static void SetFloat(string k, float v) => _v[k] = v;
    public static void SetString(string k, string v) => _v[k] = v;
    public static int GetInt(string k, int d = 0) => _v.TryGetValue(k, out var v) ? (int)v : d;
    public static float GetFloat(string k, float d = 0f) => _v.TryGetValue(k, out var v) ? (float)v : d;
    public static string GetString(string k, string d = "") => _v.TryGetValue(k, out var v) ? (string)v : d;
    public static bool HasKey(string k) => _v.ContainsKey(k);
    public static void DeleteKey(string k) => _v.Remove(k);
    public static void DeleteAll() => _v.Clear();
    public static void Save() { }
}

public class Resources
{
    public static Object[] FindObjectsOfTypeAll(Type type) => null;
    public static Object Load(string path) => null;
    public static Object Load(string path, Type systemTypeInstance) => null;
    public static ResourceRequest LoadAsync(string path) => null;
    public static ResourceRequest LoadAsync(string path, Type type) => null;
    public static Object[] LoadAll(string path, Type systemTypeInstance) => null;
    public static Object[] LoadAll(string path) => null;
    public static Object GetBuiltinResource(Type type, string path) => null;
    public static AsyncOperation UnloadUnusedAssets() => null;
    public static Object InstanceIDToObject(int instanceID) => null;
    public static T Load<T>(string path) where T : Object => null;
    public static T[] LoadAll<T>(string path) where T : Object => new T[0];
    public static ResourceRequest LoadAsync<T>(string path) where T : Object => null;
}

public class Caching
{
    public static bool compressionEnabled { get => false; set { } }
    public static bool ready => false;
    public static int spaceUsed => 0;
    public static long spaceOccupied => 0L;
    public static int spaceAvailable => 0;
    public static long spaceFree => 0L;
    public static long maximumAvailableDiskSpace { get => 0L; set { } }
    public static int expirationDelay { get => 0; set { } }
    public static int cacheCount => 0;
    public static bool ClearCache() => false;
    public static bool ClearCache(int expiration) => false;
    public static bool ClearAllCachedVersions(string assetBundleName) => false;
    public static bool IsVersionCached(string url, int version) => false;
    public static bool MarkAsUsed(string url, int version) => false;
    public static int GetVersionFromCache(string url) => 0;
    public static bool CleanCache() => false;
}

public static class Screen
{
    public static float dpi => 0f;
    public static int sleepTimeout { get => 0; set { } }
    public static bool autorotateToLandscapeLeft { get => false; set { } }
    public static bool autorotateToLandscapeRight { get => false; set { } }
    public static int width => 1920;
    public static int height => 1080;
    public static ScreenOrientation orientation { get; set; }
    public static bool fullScreen { get; set; }
}

public class Display
{
    public static Display[] displays;
    public int renderingWidth => 0;
    public int renderingHeight => 0;
    public int systemWidth => 0;
    public int systemHeight => 0;
    public bool active => false;
    public bool requiresBlitToBackbuffer => false;
    public bool requiresSrgbBlitToBackbuffer => false;
    public static Display main => null;
    public static bool MultiDisplayLicense() => false;
    public static Vector3 RelativeMouseAt(Vector3 inputMouseCoordinates) => default;
}

public class Cursor
{
    public static bool visible { get => false; set { } }
    public static CursorLockMode lockState { get => CursorLockMode.None; set { } }
}

public static class SystemInfo
{
    // LeanThreadPool sizes itself by this, and a single worker keeps the AI's jobs in order
    public static int processorCount => 1;
    public static string graphicsDeviceVersion => null;
    public static int graphicsShaderLevel => 0;
    public static bool supports3DTextures => false;
    public static bool supportsComputeShaders => false;
    public static string deviceModel => "headless";
    public static string deviceUniqueIdentifier => "headless";
    public static string operatingSystem => "headless";
    public static int systemMemorySize => 8192;
    public static int graphicsMemorySize => 1024;
    public static string graphicsDeviceName => "none";
    public static bool SupportsRenderTextureFormat(RenderTextureFormat format) => false;
    public static bool SupportsTextureFormat(TextureFormat format) => false;
    public static bool IsFormatSupported(GraphicsFormat format, FormatUsage usage) => false;
}

public class QualitySettings : Object
{
    public static int pixelLightCount { get => 0; set { } }
    public static int shadowCascades { get => 0; set { } }
    public static float shadowDistance { get => 0f; set { } }
    public static float shadowNearPlaneOffset { get => 0f; set { } }
    public static float shadowCascade2Split { get => 0f; set { } }
    public static Vector3 shadowCascade4Split { get => default; set { } }
    public static float lodBias { get => 0f; set { } }
    public static int masterTextureLimit { get => 0; set { } }
    public static int maximumLODLevel { get => 0; set { } }
    public static int particleRaycastBudget { get => 0; set { } }
    public static bool softParticles { get => false; set { } }
    public static bool softVegetation { get => false; set { } }
    public static int vSyncCount { get => 0; set { } }
    public static int antiAliasing { get => 0; set { } }
    public static int asyncUploadTimeSlice { get => 0; set { } }
    public static int asyncUploadBufferSize { get => 0; set { } }
    public static bool asyncUploadPersistentBuffer { get => false; set { } }
    public static bool realtimeReflectionProbes { get => false; set { } }
    public static bool billboardsFaceCameraPosition { get => false; set { } }
    public static float resolutionScalingFixedDPIFactor { get => 0f; set { } }
    public static bool streamingMipmapsActive { get => false; set { } }
    public static float streamingMipmapsMemoryBudget { get => 0f; set { } }
    public static int streamingMipmapsRenderersPerFrame { get => 0; set { } }
    public static int streamingMipmapsMaxLevelReduction { get => 0; set { } }
    public static bool streamingMipmapsAddAllCameras { get => false; set { } }
    public static int streamingMipmapsMaxFileIORequests { get => 0; set { } }
    public static int maxQueuedFrames { get => 0; set { } }
    public static string[] names => null;
    public static ColorSpace desiredColorSpace => ColorSpace.Gamma;
    public static ColorSpace activeColorSpace => ColorSpace.Gamma;
    public static int GetQualityLevel() => 0;
}

public class RenderSettings : Object
{
    public static float ambientSkyboxAmount { get => 0f; set { } }
    public static bool fog { get => false; set { } }
    public static float fogStartDistance { get => 0f; set { } }
    public static float fogEndDistance { get => 0f; set { } }
    public static FogMode fogMode { get => default; set { } }
    public static Color fogColor { get => default; set { } }
    public static float fogDensity { get => 0f; set { } }
    public static AmbientMode ambientMode { get => AmbientMode.Skybox; set { } }
    public static Color ambientSkyColor { get => default; set { } }
    public static Color ambientEquatorColor { get => default; set { } }
    public static Color ambientGroundColor { get => default; set { } }
    public static float ambientIntensity { get => 0f; set { } }
    public static Color ambientLight { get => default; set { } }
    public static Color subtractiveShadowColor { get => default; set { } }
    public static Material skybox { get => null; set { } }
    public static Light sun { get => null; set { } }
    public static float reflectionIntensity { get => 0f; set { } }
    public static int reflectionBounces { get => 0; set { } }
    public static int defaultReflectionResolution { get => 0; set { } }
    public static float haloStrength { get => 0f; set { } }
    public static float flareStrength { get => 0f; set { } }
    public static float flareFadeSpeed { get => 0f; set { } }
}
