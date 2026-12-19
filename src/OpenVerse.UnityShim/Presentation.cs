using System;
using System.Collections.Generic;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace UnityEngine;

public class Camera : Behaviour
{
    public float nearClipPlane { get => 0f; set { } }
    public float farClipPlane { get => 0f; set { } }
    public float fieldOfView { get => 0f; set { } }
    public bool allowHDR { get => false; set { } }
    public bool allowMSAA { get => false; set { } }
    public float orthographicSize { get => 0f; set { } }
    public bool orthographic { get => false; set { } }
    public TransparencySortMode transparencySortMode { get => TransparencySortMode.Default; set { } }
    public float depth { get => 0f; set { } }
    public float aspect { get => 0f; set { } }
    public int cullingMask { get => 0; set { } }
    public int eventMask { get => 0; set { } }
    public Color backgroundColor { get => default; set { } }
    public DepthTextureMode depthTextureMode { get => DepthTextureMode.None; set { } }
    public Rect rect { get => default; set { } }
    public Rect pixelRect { get => default; set { } }
    public int pixelWidth => 0;
    public int pixelHeight => 0;
    public RenderTexture targetTexture { get => null; set { } }
    public Matrix4x4 worldToCameraMatrix { get => default; set { } }
    public Matrix4x4 projectionMatrix { get => default; set { } }
    public static int allCamerasCount => 0;
    public static Camera main => null;
    public CameraClearFlags clearFlags { get; set; }
    public Vector3 WorldToScreenPoint(Vector3 position) => default;
    public Vector3 WorldToViewportPoint(Vector3 position) => default;
    public Vector3 ViewportToWorldPoint(Vector3 position) => default;
    public Vector3 ScreenToWorldPoint(Vector3 position) => default;
    public Vector3 ScreenToViewportPoint(Vector3 position) => default;
    public Ray ScreenPointToRay(Vector3 pos) => default;
    public static int GetAllCameras(Camera[] cameras) => 0;
}

public class Light : Behaviour
{
    public float spotAngle { get => 0f; set { } }
    public float innerSpotAngle { get => 0f; set { } }
    public Color color { get => default; set { } }
    public float colorTemperature { get => 0f; set { } }
    public bool useColorTemperature { get => false; set { } }
    public float intensity { get => 0f; set { } }
    public float bounceIntensity { get => 0f; set { } }
    public bool useBoundingSphereOverride { get => false; set { } }
    public Vector4 boundingSphereOverride { get => default; set { } }
    public bool useViewFrustumForShadowCasterCull { get => false; set { } }
    public int shadowCustomResolution { get => 0; set { } }
    public float shadowBias { get => 0f; set { } }
    public float shadowNormalBias { get => 0f; set { } }
    public float shadowNearPlane { get => 0f; set { } }
    public bool useShadowMatrixOverride { get => false; set { } }
    public Matrix4x4 shadowMatrixOverride { get => default; set { } }
    public float range { get => 0f; set { } }
    public int cullingMask { get => 0; set { } }
    public int renderingLayerMask { get => 0; set { } }
    public float shadowStrength { get => 0f; set { } }
    public float shadowSoftness { get => 0f; set { } }
    public float shadowSoftnessFade { get => 0f; set { } }
    public float[] layerShadowCullDistances { get => null; set { } }
    public float cookieSize { get => 0f; set { } }
    public Texture cookie { get => null; set { } }
    public int bakedIndex { get => 0; set { } }
    public int commandBufferCount => 0;
    public static int pixelLightCount { get => 0; set { } }
    public float shadowConstantBias { get => 0f; set { } }
    public float shadowObjectSizeBias { get => 0f; set { } }
    public bool attenuate { get => false; set { } }
}

public class Renderer : Component
{
    public ShadowCastingMode shadowCastingMode { get => ShadowCastingMode.Off; set { } }
    public bool receiveShadows { get => false; set { } }
    public LightProbeUsage lightProbeUsage { get => LightProbeUsage.Off; set { } }
    public string sortingLayerName { get => null; set { } }
    public int sortingOrder { get => 0; set { } }
    public Material[] materials { get => null; set { } }
    public Material[] sharedMaterials { get => null; set { } }
    public Material material { get; set; }
    public Material sharedMaterial { get; set; }
    public bool enabled { get; set; } = true;
}

public class MeshRenderer : Renderer { }

public class SkinnedMeshRenderer : Renderer
{
    public bool updateWhenOffscreen { get => false; set { } }
    public bool forceMatrixRecalculationPerRender { get => false; set { } }
    public Transform rootBone { get => null; set { } }
    public Transform[] bones { get => null; set { } }
    public Mesh sharedMesh { get => null; set { } }
    public bool skinnedMotionVectors { get => false; set { } }
    public Bounds localBounds { get => default; set { } }
    public float GetBlendShapeWeight(int index) => 0f;
}

public class SpriteRenderer : Renderer
{
    public Sprite sprite { get => null; set { } }
    public Vector2 size { get => default; set { } }
    public float adaptiveModeThreshold { get => 0f; set { } }
    public Color color { get => default; set { } }
    public SpriteMaskInteraction maskInteraction { get => SpriteMaskInteraction.None; set { } }
    public bool flipX { get => false; set { } }
    public bool flipY { get => false; set { } }
}

public class LineRenderer : Renderer
{
    public int numPositions { get => 0; set { } }
    public float startWidth { get => 0f; set { } }
    public float endWidth { get => 0f; set { } }
    public float widthMultiplier { get => 0f; set { } }
    public int numCornerVertices { get => 0; set { } }
    public int numCapVertices { get => 0; set { } }
    public bool useWorldSpace { get => false; set { } }
    public bool loop { get => false; set { } }
    public Color startColor { get => default; set { } }
    public Color endColor { get => default; set { } }
    public int positionCount { get => 0; set { } }
    public float shadowBias { get => 0f; set { } }
    public bool generateLightingData { get => false; set { } }
    public AnimationCurve widthCurve { get => null; set { } }
    public Gradient colorGradient { get => null; set { } }
    public Vector3 GetPosition(int index) => default;
    public int GetPositions(Vector3[] positions) => 0;
}

public class MeshFilter : Component
{
    public Mesh mesh { get; set; }
    public Mesh sharedMesh { get; set; }
}

public class Mesh : Object
{
    public int vertexCount => 0;
    public Vector4[] tangents { get => null; set { } }
    public Vector2[] uv2 { get => null; set { } }
    public Vector3[] vertices { get; set; } = Array.Empty<Vector3>();
    public int[] triangles { get; set; } = Array.Empty<int>();
    public Vector2[] uv { get; set; } = Array.Empty<Vector2>();
    public Color32[] colors32 { get; set; } = Array.Empty<Color32>();
    public Vector3[] normals { get; set; } = Array.Empty<Vector3>();
    public Bounds bounds { get; set; }
    public void Clear() { }
    public void RecalculateBounds() { }
    public void RecalculateNormals() { }
    public void SetVertices(List<Vector3> v) { }
    public void SetTriangles(List<int> t, int sub) { }
    public void SetUVs(int ch, List<Vector2> uvs) { }
    public void SetColors(List<Color32> c) { }
    public void MarkDynamic() { }
}

public struct LOD
{
    public float screenRelativeTransitionHeight;
    public float fadeTransitionWidth;
    public Renderer[] renderers;
    public LOD(float screenRelativeTransitionHeight, Renderer[] renderers) : this() { }
}

public class LODGroup : Component
{
    public Vector3 localReferencePoint { get => default; set { } }
    public float size { get => 0f; set { } }
    public int lodCount => 0;
    public bool animateCrossFading { get => false; set { } }
    public bool enabled { get => false; set { } }
    public static float crossFadeAnimationDuration { get => 0f; set { } }
    public LOD[] GetLODs() => null;
}

public class Material : Object
{
    public Shader shader { get => null; set { } }
    public Color color { get => default; set { } }
    public Texture mainTexture { get => null; set { } }
    public Vector2 mainTextureOffset { get => default; set { } }
    public Vector2 mainTextureScale { get => default; set { } }
    public int renderQueue { get => 0; set { } }
    public int passCount => 0;
    public string[] shaderKeywords { get => null; set { } }
    public bool HasProperty(int nameID) => false;
    public bool HasProperty(string name) => false;
    public bool SetPass(int pass) => false;
    public float GetFloat(string name) => 0f;
    public float GetFloat(int nameID) => 0f;
    public int GetInt(string name) => 0;
    public int GetInt(int nameID) => 0;
    public Color GetColor(string name) => default;
    public Color GetColor(int nameID) => default;
    public Texture GetTexture(string name) => null;
    public Texture GetTexture(int nameID) => null;
    public Vector2 GetTextureOffset(string name) => default;
    public Vector2 GetTextureOffset(int nameID) => default;
    public Vector2 GetTextureScale(string name) => default;
    public Vector2 GetTextureScale(int nameID) => default;
    public Material(Material src) { }
    public Material() { }
    public void SetFloat(string n, float v) { }
    public void SetColor(string n, Color v) { }
}

public class Shader : Object
{
    public bool isSupported => false;
    public static Shader Find(string n) => null;
    public static int PropertyToID(string n) => 0;
}

public class Texture : Object
{
    public TextureWrapMode wrapMode { get => TextureWrapMode.Repeat; set { } }
    public FilterMode filterMode { get => FilterMode.Point; set { } }
    public int anisoLevel { get => 0; set { } }
    public Vector2 texelSize => default;
    public int width { get; set; }
    public int height { get; set; }
}

public class Texture2D : Texture
{
    public Color[] GetPixels(int x, int y, int blockWidth, int blockHeight, int miplevel) => null;
    public Color[] GetPixels(int x, int y, int blockWidth, int blockHeight) => null;
    public Color32[] GetPixels32(int miplevel) => null;
    public Color32[] GetPixels32() => null;
    public Color[] GetPixels(int miplevel) => null;
    public Color[] GetPixels() => null;
    public Texture2D(int w, int h) { width = w; height = h; }
    public Texture2D(int w, int h, TextureFormat f, bool mip) { width = w; height = h; }
}

public class Texture3D : Texture
{
    public int depth => 0;
    public TextureFormat format => default;
    public bool isReadable => false;
    public Color[] GetPixels(int miplevel) => null;
    public Color[] GetPixels() => null;
    public Color32[] GetPixels32(int miplevel) => null;
    public Color32[] GetPixels32() => null;
    public static Texture3D CreateExternalTexture(int width, int height, int depth, TextureFormat format, bool mipChain, IntPtr nativeTex) => null;
    public Color GetPixel(int x, int y, int z) => default;
    public Color GetPixel(int x, int y, int z, int mipLevel) => default;
    public Color GetPixelBilinear(float u, float v, float w) => default;
    public Color GetPixelBilinear(float u, float v, float w, int mipLevel) => default;
    public Texture3D(int width, int height, int depth, TextureFormat textureFormat, int mipCount) { }
    public Texture3D(int width, int height, int depth, TextureFormat textureFormat, int mipCount, IntPtr nativeTex) { }
    public Texture3D(int width, int height, int depth, TextureFormat textureFormat, bool mipChain) { }
    public Texture3D(int width, int height, int depth, TextureFormat textureFormat, bool mipChain, IntPtr nativeTex) { }
}

public class RenderTexture : Texture
{
    public RenderTextureFormat format { get => RenderTextureFormat.ARGB32; set { } }
    public static RenderTexture active { get => null; set { } }
    public int depth { get => 0; set { } }
    public bool Create() => false;
    public static RenderTexture GetTemporary(int width, int height, int depthBuffer, GraphicsFormat format, int antiAliasing) => null;
    public static RenderTexture GetTemporary(int width, int height, int depthBuffer, GraphicsFormat format) => null;
    public static RenderTexture GetTemporary(int width, int height, int depthBuffer, RenderTextureFormat format, RenderTextureReadWrite readWrite, int antiAliasing) => null;
    public static RenderTexture GetTemporary(int width, int height, int depthBuffer, RenderTextureFormat format, RenderTextureReadWrite readWrite) => null;
    public static RenderTexture GetTemporary(int width, int height, int depthBuffer, RenderTextureFormat format) => null;
    public static RenderTexture GetTemporary(int width, int height, int depthBuffer) => null;
    public static RenderTexture GetTemporary(int width, int height) => null;
}

public class Sprite : Object
{
    public Bounds bounds => default;
    public Rect textureRect => default;
    public Vector2 textureRectOffset => default;
    public Rect rect { get; set; }
    public Texture2D texture { get; set; }
    public static Sprite Create(Texture2D texture, Rect rect, Vector2 pivot, float pixelsPerUnit, uint extrude) => null;
    public static Sprite Create(Texture2D texture, Rect rect, Vector2 pivot, float pixelsPerUnit) => null;
    public static Sprite Create(Texture2D texture, Rect rect, Vector2 pivot) => null;
}

public class ComputeBuffer
{
    public int count => 0;
    public int stride => 0;
    public string name { set { } }
    public bool IsValid() => false;
    public IntPtr GetNativeBufferPtr() => default;
    public ComputeBuffer(int count, int stride) { }
    public ComputeBuffer(int count, int stride, ComputeBufferType type) { }
}

public class Graphics
{
    public static bool preserveFramebufferAlpha => false;
    public static bool ConvertTexture(Texture src, Texture dst) => false;
    public static bool ConvertTexture(Texture src, int srcElement, Texture dst, int dstElement) => false;
}

public class GL
{
    public const int TRIANGLES = 0;
    public const int TRIANGLE_STRIP = 0;
    public const int QUADS = 0;
    public const int LINES = 0;
    public const int LINE_STRIP = 0;
    public static bool wireframe { get => false; set { } }
    public static bool sRGBWrite { get => false; set { } }
    public static bool invertCulling { get => false; set { } }
    public static Matrix4x4 modelview { get => default; set { } }
    public static Matrix4x4 GetGPUProjectionMatrix(Matrix4x4 proj, bool renderIntoTexture) => default;
}

public class Gizmos
{
    public static Color color { get => default; set { } }
    public static Matrix4x4 matrix { get => default; set { } }
    public static Texture exposure { get => null; set { } }
    public static float probeSize => 0f;
}

public class Canvas : Behaviour { }
public class ParticleSystem : Component { }
public class Animation : Behaviour { }
public class Animator : Behaviour { }
public class AudioClip : Object { }
public class AudioSource : Behaviour { }

public class TextAsset : Object
{
    public byte[] bytes => null;
    public string text => null;
    public new string ToString() => null;
    public TextAsset() { }
    public TextAsset(string text) { }
}
