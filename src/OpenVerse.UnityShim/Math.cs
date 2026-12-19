using System;

namespace UnityEngine;

public static class Mathf
{
    public static float Epsilon;
    public const float PI = (float)Math.PI;
    public static float GammaToLinearSpace(float value) => 0f;
    public static float Tan(float f) => 0f;
    public static float Asin(float f) => 0f;
    public static float Atan2(float y, float x) => 0f;
    public static float Log(float f, float p) => 0f;
    public static float Log(float f) => 0f;
    public static float Log10(float f) => 0f;
    public static float Round(float f) => 0f;
    public static float Sign(float f) => 0f;
    public static float LerpAngle(float a, float b, float t) => 0f;
    public static bool Approximately(float a, float b) => false;
    public static float Abs(float f) => Math.Abs(f);
    public static int Abs(int f) => Math.Abs(f);
    public static float Min(float a, float b) => Math.Min(a, b);
    public static int Min(int a, int b) => Math.Min(a, b);
    public static float Max(float a, float b) => Math.Max(a, b);
    public static int Max(int a, int b) => Math.Max(a, b);
    public static float Floor(float f) => (float)Math.Floor(f);
    public static float Ceil(float f) => (float)Math.Ceiling(f);
    public static int FloorToInt(float f) => (int)Math.Floor(f);
    public static int CeilToInt(float f) => (int)Math.Ceiling(f);
    public static int RoundToInt(float f) => (int)Math.Round(f);
    public static float Clamp(float v, float a, float b) => v < a ? a : v > b ? b : v;
    public static int Clamp(int v, int a, int b) => v < a ? a : v > b ? b : v;
    public static float Clamp01(float v) => Clamp(v, 0f, 1f);
    public static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);
    public static float Sqrt(float f) => (float)Math.Sqrt(f);
    public static float Pow(float f, float p) => (float)Math.Pow(f, p);
    public static float Sin(float f) => (float)Math.Sin(f);
    public static float Cos(float f) => (float)Math.Cos(f);
}

public struct Vector2
{
    public float x, y;
    public Vector2 normalized => default;
    public float sqrMagnitude => 0f;
    public static Vector2 up => default;
    public static Vector2 right => default;
    public static Vector2 zero => new Vector2(0f, 0f);
    public static Vector2 one => new Vector2(1f, 1f);
    public float magnitude => Mathf.Sqrt(x * x + y * y);
    public static Vector2 Lerp(Vector2 a, Vector2 b, float t) => default;
    public static Vector2 Scale(Vector2 a, Vector2 b) => default;
    public static float Dot(Vector2 lhs, Vector2 rhs) => 0f;
    public static float Angle(Vector2 from, Vector2 to) => 0f;
    public static float Distance(Vector2 a, Vector2 b) => 0f;
    public static Vector2 operator /(Vector2 a, Vector2 b) => default;
    public static Vector2 operator -(Vector2 a) => default;
    public static Vector2 operator /(Vector2 a, float d) => default;
    public static bool operator ==(Vector2 lhs, Vector2 rhs) => false;
    public static bool operator !=(Vector2 lhs, Vector2 rhs) => false;
    public Vector2(float x, float y) { this.x = x; this.y = y; }
    public static Vector2 operator +(Vector2 a, Vector2 b) => new Vector2(a.x + b.x, a.y + b.y);
    public static Vector2 operator -(Vector2 a, Vector2 b) => new Vector2(a.x - b.x, a.y - b.y);
    public static Vector2 operator *(Vector2 a, float d) => new Vector2(a.x * d, a.y * d);
    public static Vector2 operator *(float d, Vector2 a) => new Vector2(a.x * d, a.y * d);
    public static implicit operator Vector2(Vector3 v) => new Vector2(v.x, v.y);
}

public struct Vector3
{
    public float x, y, z;
    public Vector3 normalized => default;
    public float sqrMagnitude => 0f;
    public static Vector3 back => default;
    public static Vector3 down => default;
    public static Vector3 left => default;
    public static Vector3 right => default;
    public static Vector3 zero => new Vector3(0f, 0f, 0f);
    public static Vector3 one => new Vector3(1f, 1f, 1f);
    public static Vector3 up => new Vector3(0f, 1f, 0f);
    public static Vector3 forward => new Vector3(0f, 0f, 1f);
    public float magnitude => Mathf.Sqrt(x * x + y * y + z * z);
    public static Vector3 Slerp(Vector3 a, Vector3 b, float t) => default;
    public static Vector3 Scale(Vector3 a, Vector3 b) => default;
    public static Vector3 Normalize(Vector3 value) => default;
    public static float Dot(Vector3 lhs, Vector3 rhs) => 0f;
    public static float Angle(Vector3 from, Vector3 to) => 0f;
    public static float SqrMagnitude(Vector3 vector) => 0f;
    public static Vector3 operator -(Vector3 a) => default;
    public static Vector3 operator /(Vector3 a, float d) => default;
    public static bool operator ==(Vector3 lhs, Vector3 rhs) => false;
    public static bool operator !=(Vector3 lhs, Vector3 rhs) => false;
    public Vector3(float x, float y) { this.x = x; this.y = y; z = 0f; }
    public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
    public static Vector3 operator +(Vector3 a, Vector3 b) => new Vector3(a.x + b.x, a.y + b.y, a.z + b.z);
    public static Vector3 operator -(Vector3 a, Vector3 b) => new Vector3(a.x - b.x, a.y - b.y, a.z - b.z);
    public static Vector3 operator *(Vector3 a, float d) => new Vector3(a.x * d, a.y * d, a.z * d);
    public static Vector3 operator *(float d, Vector3 a) => new Vector3(a.x * d, a.y * d, a.z * d);
    public static implicit operator Vector3(Vector2 v) => new Vector3(v.x, v.y, 0f);
    public static float Distance(Vector3 a, Vector3 b) => (a - b).magnitude;
    public static Vector3 Lerp(Vector3 a, Vector3 b, float t) => a + (b - a) * Mathf.Clamp01(t);
}

public struct Vector4
{
    public float x, y, z, w;
    public static Vector4 one => default;
    public static Vector4 zero => new Vector4(0f, 0f, 0f, 0f);
    public static Vector4 operator *(Vector4 a, float d) => default;
    public static Vector4 operator *(float d, Vector4 a) => default;
    public Vector4(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; }
}

public struct Vector2Int
{
    public int x, y;
    public static Vector2Int operator +(Vector2Int a, Vector2Int b) => default;
    public static Vector2Int operator /(Vector2Int a, int b) => default;
    public Vector2Int(int x, int y) { this.x = x; this.y = y; }
}

public struct Vector3Int
{
    public int x, y, z;
    public Vector3Int(int x, int y, int z) { this.x = x; this.y = y; this.z = z; }
}

public struct Quaternion
{
    public float x, y, z, w;
    public Vector3 eulerAngles { get => default; set { } }
    public static Quaternion identity => new Quaternion(0f, 0f, 0f, 1f);
    public static Quaternion FromToRotation(Vector3 fromDirection, Vector3 toDirection) => default;
    public static Quaternion Inverse(Quaternion rotation) => default;
    public static Quaternion Slerp(Quaternion a, Quaternion b, float t) => default;
    public static Quaternion AngleAxis(float angle, Vector3 axis) => default;
    public static Quaternion LookRotation(Vector3 forward, Vector3 upwards) => default;
    public static Quaternion LookRotation(Vector3 forward) => default;
    public static Quaternion operator *(Quaternion lhs, Quaternion rhs) => default;
    public static Vector3 operator *(Quaternion rotation, Vector3 point) => default;
    public Quaternion(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; }
    public static Quaternion Euler(float x, float y, float z) => identity;
}

public struct Matrix4x4
{
    public float m00, m10, m20, m30;
    public float m01, m11, m21, m31;
    public float m02, m12, m22, m32;
    public float m03, m13, m23, m33;
    public Matrix4x4 inverse => default;
    public float this[int row, int column] { get => 0f; set { } }
    public float this[int index] { get => 0f; set { } }
    public static Matrix4x4 identity => default;
    public static Matrix4x4 TRS(Vector3 pos, Quaternion q, Vector3 s) => default;
    public static Matrix4x4 Inverse(Matrix4x4 m) => default;
    public static Matrix4x4 operator *(Matrix4x4 lhs, Matrix4x4 rhs) => default;
    public static Vector4 operator *(Matrix4x4 lhs, Vector4 vector) => default;
    public Vector3 MultiplyPoint3x4(Vector3 point) => default;
    public Vector3 MultiplyVector(Vector3 vector) => default;
}

public struct Plane
{
    public Vector3 normal;
    public float distance;
}

public struct Ray
{
    public Vector3 origin { get => default; set { } }
    public Vector3 direction { get => default; set { } }
    public Vector3 GetPoint(float distance) => default;
    public new string ToString() => null;
    public string ToString(string format) => null;
    public string ToString(string format, IFormatProvider formatProvider) => null;
    public Ray(Vector3 origin, Vector3 direction) : this() { }
}

public struct Rect
{
    public float x, y, width, height;
    public float xMin { get => 0f; set { } }
    public float yMin { get => 0f; set { } }
    public float xMax { get => 0f; set { } }
    public float yMax { get => 0f; set { } }
    public Rect(float x, float y, float w, float h) { this.x = x; this.y = y; width = w; height = h; }
}

public struct RectInt
{
    public int x, y, width, height;
}

public class RectOffset
{
    public int left, right, top, bottom;
}

public struct Bounds
{
    public Vector3 center, size;
    public Vector3 extents { get => default; set { } }
    public Vector3 min { get => default; set { } }
    public Vector3 max { get => default; set { } }
}

public struct BoundsInt
{
    public Vector3Int position, size;
}

public struct RangeInt
{
    public int start, length;
    public RangeInt(int s, int l) { start = s; length = l; }
}

public struct LayerMask
{
    public int value;
    public static string LayerToName(int layer) => null;
    public static int NameToLayer(string layerName) => 0;
    public static implicit operator int(LayerMask m) => m.value;
}

public struct Color
{
    public float r, g, b, a;
    public static Color white => new Color(1f, 1f, 1f, 1f);
    public static Color black => new Color(0f, 0f, 0f, 1f);
    public static Color clear => new Color(0f, 0f, 0f, 0f);
    public static Color red => new Color(1f, 0f, 0f, 1f);
    public static Color green => new Color(0f, 1f, 0f, 1f);
    public static Color blue => new Color(0f, 0f, 1f, 1f);
    public static Color cyan => new Color(0f, 1f, 1f, 1f);
    public static Color magenta => new Color(1f, 0f, 1f, 1f);
    public static Color yellow => new Color(1f, 0.92f, 0.016f, 1f);
    public static Color gray => new Color(0.5f, 0.5f, 0.5f, 1f);
    public static Color grey => new Color(0.5f, 0.5f, 0.5f, 1f);
    public static Color operator *(Color a, Color b) => default;
    public static Color operator *(Color a, float b) => default;
    public static Color operator *(float b, Color a) => default;
    public static bool operator ==(Color lhs, Color rhs) => false;
    public static bool operator !=(Color lhs, Color rhs) => false;
    public static Color Lerp(Color a, Color b, float t) => default;
    public Color(float r, float g, float b) { this.r = r; this.g = g; this.b = b; a = 1f; }
    public Color(float r, float g, float b, float a) { this.r = r; this.g = g; this.b = b; this.a = a; }
}

public struct Color32
{
    public byte r, g, b, a;
    public Color32(byte r, byte g, byte b, byte a) { this.r = r; this.g = g; this.b = b; this.a = a; }
    public static implicit operator Color32(Color c) => new Color32((byte)(c.r * 255f), (byte)(c.g * 255f), (byte)(c.b * 255f), (byte)(c.a * 255f));
    public static implicit operator Color(Color32 c) => new Color(c.r / 255f, c.g / 255f, c.b / 255f, c.a / 255f);
}

public class ColorUtility
{
    public static string ToHtmlStringRGB(Color color) => null;
    public static string ToHtmlStringRGBA(Color color) => null;
}

public struct Keyframe
{
    public float time, value;
    public float inTangent { get => 0f; set { } }
    public float outTangent { get => 0f; set { } }
}

public class AnimationCurve
{
    public Keyframe[] keys = Array.Empty<Keyframe>();
    public Keyframe this[int index] { get => default; set { } }
    public int length => 0;
    public WrapMode preWrapMode { get => WrapMode.Default; set { } }
    public WrapMode postWrapMode { get => WrapMode.Default; set { } }
    public static AnimationCurve Linear(float timeStart, float valueStart, float timeEnd, float valueEnd) => null;
    public float Evaluate(float t) => 0f;
}

public class Gradient
{
    public GradientColorKey[] colorKeys = Array.Empty<GradientColorKey>();
    public GradientAlphaKey[] alphaKeys = Array.Empty<GradientAlphaKey>();
    public GradientMode mode;
}

public struct GradientColorKey
{
    public Color color;
    public float time;
}

public struct GradientAlphaKey
{
    public float alpha, time;
}
