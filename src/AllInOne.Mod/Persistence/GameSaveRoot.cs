extern alias unity;

namespace AllInOne.Mod.Persistence;

internal static class GameSaveRoot
{
    public static string Path => unity::UnityEngine.Application.persistentDataPath;
}
