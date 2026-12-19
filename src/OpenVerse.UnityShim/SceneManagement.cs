namespace UnityEngine.SceneManagement;

public enum LoadSceneMode { Single, Additive }

public class SceneManager
{
    public static int sceneCount => 0;
    public static int sceneCountInBuildSettings => 0;
    public static AsyncOperation LoadSceneAsync(int sceneBuildIndex, LoadSceneMode mode) => null;
    public static AsyncOperation LoadSceneAsync(int sceneBuildIndex) => null;
    public static AsyncOperation LoadSceneAsync(string sceneName, LoadSceneMode mode) => null;
    public static AsyncOperation LoadSceneAsync(string sceneName) => null;
    public static bool UnloadScene(int sceneBuildIndex) => false;
    public static bool UnloadScene(string sceneName) => false;
    public static AsyncOperation UnloadSceneAsync(int sceneBuildIndex) => null;
    public static AsyncOperation UnloadSceneAsync(string sceneName) => null;
}
