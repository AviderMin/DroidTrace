using System.Text.Json;
using System.Text.Json.Serialization;
using DroidTrace.Core.Capture;

namespace DroidTrace.App.WinUI.Services;

/// <summary>持久化应用设置数据模型。</summary>
public sealed record AppSettingsData(
    string ThemeMode,
    CapturePreset DefaultPreset,
    bool DefaultRedact,
    bool AutoProbeRootOnConnect,
    bool AutoScreenshotOnConnect,
    string ExportDirectory)
{
    public static string DefaultExportPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DroidTrace",
        "exports");

    public static AppSettingsData CreateDefault() => new(
        ThemeMode: "Default",
        DefaultPreset: CapturePreset.MaxCapability,
        DefaultRedact: true,
        AutoProbeRootOnConnect: true,
        AutoScreenshotOnConnect: true,
        ExportDirectory: DefaultExportPath);
}

/// <summary>读写 %LOCALAPPDATA%\DroidTrace\settings.json。</summary>
public static class AppSettings
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string SettingsFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DroidTrace",
        "settings.json");

    public static AppSettingsData Load()
    {
        try
        {
            if (!File.Exists(SettingsFilePath))
                return AppSettingsData.CreateDefault();
            var json = File.ReadAllText(SettingsFilePath);
            var parsed = JsonSerializer.Deserialize<AppSettingsData>(json, JsonOptions);
            if (parsed is null)
                return AppSettingsData.CreateDefault();
            return Normalize(parsed);
        }
        catch
        {
            return AppSettingsData.CreateDefault();
        }
    }

    public static AppSettingsData Save(AppSettingsData data)
    {
        var normalized = Normalize(data);
        var dir = Path.GetDirectoryName(SettingsFilePath)!;
        Directory.CreateDirectory(dir);
        Directory.CreateDirectory(normalized.ExportDirectory);
        File.WriteAllText(SettingsFilePath, JsonSerializer.Serialize(normalized, JsonOptions));
        return normalized;
    }

    public static ElementTheme ToElementTheme(string? mode) => mode switch
    {
        "Light" => ElementTheme.Light,
        "Dark" => ElementTheme.Dark,
        _ => ElementTheme.Default,
    };

    public static string FromElementTheme(ElementTheme theme) => theme switch
    {
        ElementTheme.Light => "Light",
        ElementTheme.Dark => "Dark",
        _ => "Default",
    };

    private static AppSettingsData Normalize(AppSettingsData data)
    {
        var theme = data.ThemeMode is "Light" or "Dark" or "Default" ? data.ThemeMode : "Default";
        var exportDir = string.IsNullOrWhiteSpace(data.ExportDirectory)
            ? AppSettingsData.DefaultExportPath
            : data.ExportDirectory.Trim();
        return data with { ThemeMode = theme, ExportDirectory = exportDir };
    }
}
