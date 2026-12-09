using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AemeathLauncher;

public sealed class CropSettings
{
    [JsonPropertyName("intro_grass")]
    public double IntroGrass { get; set; } = 10;

    [JsonPropertyName("hero_mecha")]
    public double HeroMecha { get; set; } = 16;

    [JsonPropertyName("outro_watercolor")]
    public double OutroWatercolor { get; set; } = 16;
}

public sealed class BlessingPosition
{
    [JsonPropertyName("xPercent")]
    public double XPercent { get; set; } = 80;

    [JsonPropertyName("yPercent")]
    public double YPercent { get; set; } = 86;
}

public sealed class AudioSettings
{
    [JsonPropertyName("mute")]
    public bool Mute { get; set; } = true;

    [JsonPropertyName("volume")]
    public double Volume { get; set; } = 0.72;
}

public sealed class PetSettings
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    [JsonPropertyName("skin")]
    public string Skin { get; set; } = "sword";

    [JsonPropertyName("size")]
    public double Size { get; set; } = 88;

    [JsonPropertyName("offsetRight")]
    public double OffsetRight { get; set; } = 48;

    [JsonPropertyName("offsetBottom")]
    public double OffsetBottom { get; set; } = 26;

    [JsonPropertyName("railPos")]
    public double RailPos { get; set; } = 0.78;

    [JsonPropertyName("railOffsetY")]
    public double RailOffsetY { get; set; } = 0.0;

    [JsonPropertyName("railExtraWidth")]
    public double RailExtraWidth { get; set; } = 0.0;

    [JsonPropertyName("fallbackRailBottom")]
    public double FallbackRailBottom { get; set; } = 116.0;

    [JsonPropertyName("fallbackRailCenterRatio")]
    public double FallbackRailCenterRatio { get; set; } = 0.50;

    [JsonPropertyName("patrolEnabled")]
    public bool PatrolEnabled { get; set; } = false;

    [JsonPropertyName("soundEnabled")]
    public bool SoundEnabled { get; set; } = true;

    [JsonPropertyName("flipHorizontal")]
    public bool FlipHorizontal { get; set; } = false;

    [JsonPropertyName("autoRandomSwitch")]
    public bool AutoRandomSwitch { get; set; } = false;

    [JsonPropertyName("opacity")]
    public double Opacity { get; set; } = 1.0;
}

public sealed class LauncherConfig
{
    [JsonPropertyName("antigravityPath")]
    public string AntigravityPath { get; set; } = "";

    [JsonPropertyName("maxWaitSeconds")]
    public double MaxWaitSeconds { get; set; } = 10.0;

    [JsonPropertyName("maximizeOnLaunch")]
    public bool MaximizeOnLaunch { get; set; } = true;

    [JsonPropertyName("showSubBlessing")]
    public bool ShowSubBlessing { get; set; } = true;

    [JsonPropertyName("cropBottomPercent")]
    public CropSettings CropBottomPercent { get; set; } = new();

    [JsonPropertyName("blessingPos")]
    public BlessingPosition BlessingPos { get; set; } = new();

    [JsonPropertyName("audio")]
    public AudioSettings Audio { get; set; } = new();

    [JsonPropertyName("pet")]
    public PetSettings Pet { get; set; } = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static string ResolveProjectRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 6 && dir is not null; i++)
        {
            if (File.Exists(Path.Combine(dir.FullName, "web", "index.html")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        return AppContext.BaseDirectory;
    }

    public static LauncherConfig Load(string rootDir)
    {
        string configPath = Path.Combine(rootDir, "config.json");
        if (!File.Exists(configPath))
        {
            var defaultCfg = new LauncherConfig();
            defaultCfg.Save(rootDir);
            return defaultCfg;
        }

        try
        {
            string json = File.ReadAllText(configPath);
            return JsonSerializer.Deserialize<LauncherConfig>(json, JsonOptions) ?? new LauncherConfig();
        }
        catch
        {
            return new LauncherConfig();
        }
    }

    public void Save(string rootDir)
    {
        try
        {
            string configPath = Path.Combine(rootDir, "config.json");
            string json = JsonSerializer.Serialize(this, JsonOptions);
            File.WriteAllText(configPath, json);
        }
        catch
        {
            // 忽略只读目录或权限不足导致的写配置异常，避免阻塞启动
        }
    }

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);
}
