using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace BrowserDockBox;

public class PresetSlotConfig
{
    public string ProcessName { get; set; } = "";
    public string ExecutablePath { get; set; } = "";
    public string ProfileDirectory { get; set; } = "";
    public string Url { get; set; } = "";
    public string TitleKeyword { get; set; } = "";
    public int Left { get; set; }
    public int Top { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public bool Maximized { get; set; } = false;
}

public class DockConfig
{
    public double Left { get; set; } = 80;
    public double Top { get; set; } = 40;

    public bool Topmost { get; set; } = true;

    // 0 = CornerPeekHorizontal (右下角極小微露・橫排 — 突破瀏覽器500px限制與遊戲最小視窗限制!)
    // 1 = CornerPeekVertical   (右下角極小微露・直排)
    // 2 = RealShrinkSideBySide (真視窗縮小並排)
    // 3 = RealShrinkStacked    (真視窗縮小上下排)
    public int LayoutMode { get; set; } = 0;

    // Visible peek area size (physical pixels) in CornerPeek mode
    public int PeekWidth { get; set; } = 110;
    public int PeekHeight { get; set; } = 55;

    // Target shrunk window size in RealShrink mode
    public int ShrinkWidth { get; set; } = 420;
    public int ShrinkHeight { get; set; } = 260;

    // Countdown timer duration in minutes (default 5 min)
    public int TimerMinutes { get; set; } = 5;

    // Sound alert settings
    public bool SoundEnabled { get; set; } = true;
    public string SoundTrackId { get; set; } = "short_chime";
    public double SoundVolume { get; set; } = 0.65;

    // Auto-launch / auto-bind preset windows on startup
    public bool AutoLaunchPresetsOnStartup { get; set; } = false;
    public List<PresetSlotConfig> PresetSlots { get; set; } = new();

    private static string ConfigPath => Path.Combine(AppContext.BaseDirectory, "dock_config.json");

    public static DockConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var cfg = JsonSerializer.Deserialize<DockConfig>(File.ReadAllText(ConfigPath));
                if (cfg != null) return cfg;
            }
        }
        catch { }
        return new DockConfig();
    }

    public void Save()
    {
        try
        {
            var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(ConfigPath, json);
        }
        catch { }
    }
}
