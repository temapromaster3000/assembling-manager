using System;
using System.IO;
using System.Text;
using System.Text.Json;
using AssemblingManager.Core.Models;

namespace AssemblingManager.Revit.Services
{
    /// <summary>
    /// Хранение настроек экспорта листов в DWG в профиле пользователя.
    /// </summary>
    public static class ExportSettingsStorage
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true
        };

        public static string SettingsDirectory
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "AssemblingManager");
            }
        }

        public static string SettingsFilePath
        {
            get { return Path.Combine(SettingsDirectory, "dwg-export-settings.json"); }
        }

        public static DwgExportSettings Load()
        {
            try
            {
                if (!File.Exists(SettingsFilePath))
                {
                    return new DwgExportSettings();
                }

                string json = File.ReadAllText(SettingsFilePath, Encoding.UTF8);
                DwgExportSettings settings = JsonSerializer.Deserialize<DwgExportSettings>(json, JsonOptions);
                if (settings == null)
                {
                    return new DwgExportSettings();
                }

                settings.FileNamePrefix = settings.FileNamePrefix ?? string.Empty;
                return settings;
            }
            catch (Exception ex)
            {
                Logger.Warn($"Could not read DWG export settings: {ex.Message}");
                return new DwgExportSettings();
            }
        }

        public static void Save(DwgExportSettings settings)
        {
            if (settings == null)
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(SettingsDirectory);
                string json = JsonSerializer.Serialize(settings, JsonOptions);
                File.WriteAllText(SettingsFilePath, json, new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                Logger.Warn($"Could not save DWG export settings: {ex.Message}");
            }
        }
    }
}
