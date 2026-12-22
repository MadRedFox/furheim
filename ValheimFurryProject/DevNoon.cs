namespace ValheimFurryProject;

internal static class DevNoon
{
    internal static bool Available => SpeciesConfig.EnableDevMenu &&
        ZNet.instance != null && ZNet.instance.IsServer() && EnvMan.instance != null;

    internal static bool Held => Available && EnvMan.instance!.m_debugTimeOfDay && EnvMan.instance.m_debugTime == .5f;

    internal static void Toggle()
    {
        if (!Available)
        {
            Plugin.Log.LogWarning("[SpeciesMenu] Only the world host can override the time of day.");
            return;
        }

        // Аналог tod 0.5 и tod -1. Сетевые часы и таймеры мира продолжают идти.
        var env = EnvMan.instance!;
        bool hold = !Held;
        if (hold) env.m_debugTime = .5f;
        env.m_debugTimeOfDay = hold;
    }
}
