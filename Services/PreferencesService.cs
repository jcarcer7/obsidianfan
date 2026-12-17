using System;
using System.IO;
using System.Text.Json;
using ObsidianFan.Models;

namespace ObsidianFan.Services;

public class PreferencesService
{
    private readonly string _configPath;

    public PreferencesService()
    {
        string folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "ObsidianFan");
        Directory.CreateDirectory(folder);
        _configPath = Path.Combine(folder, "preferences.json");
    }

    public AppPreferences Load()
    {
        try
        {
            if (File.Exists(_configPath))
            {
                string json = File.ReadAllText(_configPath);
                var prefs = JsonSerializer.Deserialize<AppPreferences>(json);
                if (prefs != null)
                    return prefs;
            }
        }
        catch
        {
            // Ignore malformed config and return defaults
        }

        return new AppPreferences();
    }

    public void Save(AppPreferences prefs)
    {
        try
        {
            var options = new JsonSerializerOptions { WriteIndented = true };
            string json = JsonSerializer.Serialize(prefs, options);
            File.WriteAllText(_configPath, json);
        }
        catch
        {
            // Ignore write errors
        }
    }
}
