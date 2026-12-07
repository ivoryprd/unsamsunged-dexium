using Dexium.Core.Settings;
using Windows.Storage;

namespace Dexium;

/// <summary>Persists <see cref="DexiumSettings"/> in the app's local settings container.</summary>
public static class SettingsStore
{
    private const string ContainerName = "Dexium";

    public static DexiumSettings Load()
    {
        try
        {
            var container = ApplicationData.Current.LocalSettings.CreateContainer(ContainerName, ApplicationDataCreateDisposition.Always);
            var values = new Dictionary<string, string>();
            foreach (var pair in container.Values)
                if (pair.Value is string s) values[pair.Key] = s;
            return DexiumSettings.FromDictionary(values);
        }
        catch (Exception ex)
        {
            Diagnostics.Log.Error("Settings", "Could not load settings, using defaults", ex);
            return new DexiumSettings();
        }
    }

    public static void Save(DexiumSettings settings)
    {
        try
        {
            var container = ApplicationData.Current.LocalSettings.CreateContainer(ContainerName, ApplicationDataCreateDisposition.Always);
            foreach (var pair in settings.ToDictionary())
                container.Values[pair.Key] = pair.Value;
        }
        catch (Exception ex)
        {
            Diagnostics.Log.Error("Settings", "Could not save settings", ex);
        }
    }
}
