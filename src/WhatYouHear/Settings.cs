using System.IO;
using System.Text.Json;

namespace WhatYouHear
{
    public class Settings
    {
        public string OutputFolder { get; set; } =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "WhatYouHear");
        public int BitDepth { get; set; } = 32;
        public bool EverythingMode { get; set; } = false;
        public string LastAppExe { get; set; } = "";
        public string LastDeviceId { get; set; } = "";
        public bool AlwaysOnTop { get; set; } = false;
        public double Width { get; set; } = 480;
        public double Height { get; set; } = 720;

        static string FilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WhatYouHear", "settings.json");

        public static Settings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
            }
            catch { }
            return new Settings();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }
    }
}
