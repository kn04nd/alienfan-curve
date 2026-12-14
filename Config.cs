using System.Text.Json;
using System.Text.Json.Serialization;

namespace FanCurve;

public class CurvePoint
{
    public double T { get; set; }
    public double P { get; set; }
    public CurvePoint() { }
    public CurvePoint(double t, double p) { T = t; P = p; }
}

public class FanCurveDef
{
    public int FanId { get; set; }
    /// <summary>"avg", "max", or "sensor:&lt;id&gt;".</summary>
    public string Source { get; set; } = "avg";
    public List<CurvePoint> Points { get; set; } = [];
}

public class Preset
{
    public string Name { get; set; } = "";
    public List<FanCurveDef> Fans { get; set; } = [];
}

public class ControlSettings
{
    /// <summary>°C the temperature must fall below a point before the fan slows down.</summary>
    public double Hysteresis { get; set; } = 4;
    public double RampUpPerSec { get; set; } = 15;
    public double RampDownPerSec { get; set; } = 3;
    /// <summary>Exponential smoothing factor for temperatures (1 = no smoothing).</summary>
    public double Smoothing { get; set; } = 0.35;
    public int PollMs { get; set; } = 1000;
    /// <summary>Any sensor at or above this forces 100%.</summary>
    public double FailsafeTemp { get; set; } = 95;
    /// <summary>BIOS profile restored when the app exits in curve/manual mode.</summary>
    public int ExitProfile { get; set; } = 0xA0;
}

public class AppConfig
{
    /// <summary>"curve", "manual" or "bios".</summary>
    public string Mode { get; set; } = "curve";
    public int BiosProfile { get; set; } = 0xA0;
    /// <summary>Fan id (decimal string) to percent.</summary>
    public Dictionary<string, double> Manual { get; set; } = [];
    public string ActivePreset { get; set; } = "Balanced";
    public List<Preset> Presets { get; set; } = [];
    public ControlSettings Control { get; set; } = new();
}

public sealed class ConfigStore
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    readonly string _path;
    readonly HardwareInfo _hw;
    readonly Lock _gate = new();
    AppConfig _current;

    public ConfigStore(string path, HardwareInfo hw)
    {
        _path = path;
        _hw = hw;
        AppConfig? loaded = null;
        try
        {
            if (File.Exists(path)) loaded = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(path), Json);
        }
        catch (Exception)
        {
            File.Copy(path, path + ".bad", overwrite: true);
        }
        _current = Normalize(loaded ?? new AppConfig());
        Save(_current);
    }

    public AppConfig Current { get { lock (_gate) return _current; } }

    public AppConfig Update(AppConfig next)
    {
        next = Normalize(next);
        Save(next);
        return next;
    }

    void Save(AppConfig cfg)
    {
        lock (_gate)
        {
            _current = cfg;
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(cfg, Json));
            File.Move(tmp, _path, overwrite: true);
        }
    }

    /// <summary>Fills defaults and repairs anything the UI or a hand edit might break.</summary>
    AppConfig Normalize(AppConfig cfg)
    {
        if (cfg.Mode is not ("curve" or "manual" or "bios")) cfg.Mode = "curve";
        cfg.Control ??= new();
        var c = cfg.Control;
        c.Hysteresis = Math.Clamp(c.Hysteresis, 0, 20);
        c.RampUpPerSec = Math.Clamp(c.RampUpPerSec, 1, 100);
        c.RampDownPerSec = Math.Clamp(c.RampDownPerSec, 0.5, 100);
        c.Smoothing = Math.Clamp(c.Smoothing, 0.05, 1);
        c.PollMs = Math.Clamp(c.PollMs, 500, 5000);
        c.FailsafeTemp = Math.Clamp(c.FailsafeTemp, 70, 105);
        if (!_hw.Profiles.Any(p => p.Id == c.ExitProfile) && _hw.Profiles.Count > 0)
            c.ExitProfile = DefaultProfile();
        if (!_hw.Profiles.Any(p => p.Id == cfg.BiosProfile) && _hw.Profiles.Count > 0)
            cfg.BiosProfile = DefaultProfile();

        cfg.Manual ??= [];
        foreach (var fan in _hw.Fans)
        {
            var key = fan.Id.ToString();
            cfg.Manual[key] = Math.Clamp(cfg.Manual.GetValueOrDefault(key, 30), 0, 100);
        }

        cfg.Presets = (cfg.Presets ?? []).Where(p => !string.IsNullOrWhiteSpace(p?.Name))
            .GroupBy(p => p.Name.Trim()).Select(g => g.First()).ToList();
        if (cfg.Presets.Count == 0) cfg.Presets = DefaultPresets();
        foreach (var preset in cfg.Presets)
        {
            preset.Name = preset.Name.Trim();
            preset.Fans ??= [];
            preset.Fans.RemoveAll(f => f is null || _hw.Fans.All(h => h.Id != f.FanId));
            foreach (var fan in _hw.Fans.Where(h => preset.Fans.All(f => f.FanId != h.Id)))
                preset.Fans.Add(new FanCurveDef { FanId = fan.Id, Points = BalancedPoints() });
            foreach (var curve in preset.Fans)
            {
                if (!IsValidSource(curve.Source)) curve.Source = "avg";
                curve.Points = (curve.Points ?? [])
                    .Select(p => new CurvePoint(Math.Round(Math.Clamp(p.T, 0, 110)), Math.Round(Math.Clamp(p.P, 0, 100))))
                    .GroupBy(p => p.T).Select(g => g.First()).OrderBy(p => p.T).ToList();
                if (curve.Points.Count < 2) curve.Points = BalancedPoints();
            }
            preset.Fans.Sort((a, b) => _hw.Fans.FindIndex(f => f.Id == a.FanId).CompareTo(_hw.Fans.FindIndex(f => f.Id == b.FanId)));
        }
        if (cfg.Presets.All(p => p.Name != cfg.ActivePreset)) cfg.ActivePreset = cfg.Presets[0].Name;
        return cfg;
    }

    bool IsValidSource(string? s) =>
        s is "avg" or "max"
        || (s is not null && s.StartsWith("sensor:") && int.TryParse(s[7..], out var id) && _hw.Sensors.Any(x => x.Id == id));

    int DefaultProfile() =>
        _hw.Profiles.FirstOrDefault(p => p.Id is 0xA0 or 0x97)?.Id ?? _hw.Profiles[0].Id;

    static List<CurvePoint> BalancedPoints() =>
        [new(40, 0), new(50, 15), new(60, 30), new(70, 50), new(80, 75), new(90, 100)];

    List<Preset> DefaultPresets()
    {
        Preset Make(string name, List<CurvePoint> pts) => new()
        {
            Name = name,
            Fans = _hw.Fans.Select(f => new FanCurveDef
            {
                FanId = f.Id,
                Source = "avg",
                Points = pts.Select(p => new CurvePoint(p.T, p.P)).ToList(),
            }).ToList(),
        };
        return
        [
            Make("Quiet", [new(40, 0), new(60, 0), new(68, 20), new(76, 45), new(85, 75), new(92, 100)]),
            Make("Balanced", BalancedPoints()),
            Make("Performance", [new(40, 20), new(50, 35), new(60, 55), new(70, 75), new(78, 95), new(85, 100)]),
        ];
    }
}
