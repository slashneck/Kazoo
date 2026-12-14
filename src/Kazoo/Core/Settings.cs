using System.Text.Json;

namespace Kazoo.Core;

/// <summary>A key or side mouse button with its modifiers. Key is a Windows virtual key code, 0 when not set.</summary>
public sealed record Hotkey
{
    public int Key { get; init; }
    public bool Ctrl { get; init; }
    public bool Alt { get; init; }
    public bool Shift { get; init; }
    public bool Win { get; init; }
    public string Label { get; init; } = "";

    public bool SameKeys(Hotkey? o) => o != null && Key == o.Key && Ctrl == o.Ctrl && Alt == o.Alt && Shift == o.Shift && Win == o.Win;
}

public sealed class Settings
{
    // Devices. Empty follows the Windows default.
    public string HeadphonesId { get; set; } = "";
    public string MicId { get; set; } = "";
    /// <summary>The playback side of the virtual cable that Discord listens to. Empty until it's set up.</summary>
    public string CableId { get; set; } = "";
    public bool SendMic { get; set; } = true;
    /// <summary>Makes the virtual mic the Windows default while Kazoo runs.</summary>
    public bool AutoMic { get; set; } = true;
    /// <summary>Kazoo installed the cable, so it may name it and put it back.</summary>
    public bool OwnsCable { get; set; }
    /// <summary>The default mics from before, one per Windows role, while the virtual one is in their place.</summary>
    public string?[]? RealMics { get; set; }

    // Levels, 1 = unchanged
    public double HearVolume { get; set; } = 0.6;
    public double SendVolume { get; set; } = 0.6;
    /// <summary>0 in settings from before 1.0.2, where the others got sounds far too loud.</summary>
    public int VolumeScale { get; set; }
    public double MicVolume { get; set; } = 1;
    public bool HearOn { get; set; } = true; // off: the sounds only go to the others
    public bool SendOn { get; set; } = true; // off: the sounds only play for you

    public bool DuckWhileTalking { get; set; }
    public Hotkey? PushToTalk { get; set; } // held down while a sound plays

    // Reactions: a pad id, "board:<id>" for any sound of a board, or empty
    public string JoinSound { get; set; } = "";
    public string LeaveSound { get; set; } = "";

    // Catch
    public bool CatchEnabled { get; set; }
    public int CatchSeconds { get; set; } = 20;
    public string CatchSource { get; set; } = "all"; // all | discord

    // Hotkeys
    public Hotkey? StopHotkey { get; set; }
    public Hotkey? SearchHotkey { get; set; }
    public Hotkey? CatchHotkey { get; set; }
    public Hotkey? PauseHotkey { get; set; } // switches all the other hotkeys off and on
    public Hotkey? RandomHotkey { get; set; }

    // App
    public string Theme { get; set; } = "dark"; // dark | light | system
    public bool Animations { get; set; } = true;
    public int PadSize { get; set; } = 168;
    public bool StartWithWindows { get; set; }
    public bool CloseToTray { get; set; }
    public bool TrayHintShown { get; set; }
    /// <summary>Says once per start that Discord's noise suppression damages sounds.</summary>
    public bool FilterHint { get; set; } = true;
    public bool CheckForUpdates { get; set; } = true;
    public bool SetupDone { get; set; }
    public int[]? Window { get; set; }

    private static string FilePath => Path.Combine(AppPaths.DataDir, "settings.json");
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static Settings Load()
    {
        foreach (string path in new[] { FilePath, FilePath + ".bak" })
        {
            try
            {
                if (File.Exists(path) && JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Json) is { } loaded) return loaded.Rescaled();
            }
            catch (Exception ex)
            {
                Log.Warn($"Couldn't read {Path.GetFileName(path)}: {ex.Message}");
            }
        }
        return new Settings { VolumeScale = 1 };
    }

    /// <summary>Volume for the others as a factor. Squared, so the knob feels even, and at most about as loud as a voice in a call.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public double SendGain => LoudestForOthers * Math.Pow(Math.Clamp(SendVolume, 0, 1), 2);
    internal const double LoudestForOthers = 0.35;

    /// <summary>Moves the knob to where the new scale sounds like the old one did. Untouched ones get the new default.</summary>
    private Settings Rescaled()
    {
        if (VolumeScale > 0) return this;
        SendVolume = Math.Abs(SendVolume - 0.8) < 0.001 ? 0.6 : Math.Round(Math.Min(1, Math.Sqrt(Math.Max(0, SendVolume) / LoudestForOthers)), 2);
        VolumeScale = 1;
        return this;
    }

    public void Save()
    {
        try { SafeFile.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json)); }
        catch (Exception ex) { Log.Error("Saving the settings failed", ex); }
    }
}
