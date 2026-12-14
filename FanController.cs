using System.Diagnostics;

namespace FanCurve;

public record SensorState(int Id, string Name, int? Temp, double? Smoothed);
public record FanState(int Id, string Name, int? Rpm, int? Boost, double Output, double Target, double? InputTemp, string Source);
public record ControllerState(
    long Time, string Mode, int? Profile, string? ProfileName, string? ActivePreset,
    bool Failsafe, string? Error, List<SensorState> Sensors, List<FanState> Fans);
public record HistorySample(long T, double?[] Temps, int?[] Rpms, double[] Outputs);

/// <summary>
/// Polls temperatures and fans, evaluates the active curve and writes fan boost.
/// Boost is the only knob the BIOS exposes: 0 leaves the fan on the BIOS curve
/// of the active profile, 255 is full speed. Writes only stick in the Custom profile.
/// </summary>
public sealed class FanController(Awcc awcc, ConfigStore store, HardwareInfo hw, ILogger<FanController> log) : BackgroundService
{
    const int HistoryLength = 600;

    readonly Dictionary<int, double> _smoothed = [];
    readonly Dictionary<int, int> _lastTemp = [];
    readonly Dictionary<int, double> _output = [];
    readonly Queue<HistorySample> _history = new();
    readonly Lock _gate = new();
    readonly Lock _tickGate = new();
    readonly Stopwatch _clock = Stopwatch.StartNew();

    string? _appliedMode;
    int? _appliedBiosProfile;
    double _lastTick;
    volatile bool _reapply;
    volatile bool _halted;
    ControllerState? _state;

    public ControllerState? State { get { lock (_gate) return _state; } }
    public HistorySample[] History() { lock (_gate) return [.. _history]; }

    /// <summary>Forces the next tick to re-assert profile and boost (after resume from sleep).</summary>
    public void Reapply() => _reapply = true;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var cfg = store.Current;
            try
            {
                lock (_tickGate) Tick(cfg);
            }
            catch (Exception ex)
            {
                log.LogError(ex, "tick failed");
                lock (_gate) _state = (_state ?? EmptyState(cfg)) with { Error = ex.Message };
            }
            try { await Task.Delay(cfg.Control.PollMs, ct); } catch (OperationCanceledException) { }
        }
    }

    void Tick(AppConfig cfg)
    {
        if (_halted) return;
        var c = cfg.Control;
        double now = _clock.Elapsed.TotalSeconds;
        double dt = _lastTick == 0 ? 1 : Math.Clamp(now - _lastTick, 0.1, 10);
        _lastTick = now;

        // Temperatures: keep the last good reading when the BIOS returns garbage.
        var sensors = new List<SensorState>();
        foreach (var s in hw.Sensors)
        {
            int? t = awcc.Temperature(s.Id);
            if (t is int good) _lastTemp[s.Id] = good;
            else if (_lastTemp.TryGetValue(s.Id, out var last)) t = last;
            if (t is int v)
                _smoothed[s.Id] = _smoothed.TryGetValue(s.Id, out var prev) ? prev + c.Smoothing * (v - prev) : v;
            sensors.Add(new SensorState(s.Id, s.Name, t, _smoothed.TryGetValue(s.Id, out var sm) ? Math.Round(sm, 1) : null));
        }
        bool failsafe = sensors.Any(s => s.Temp >= c.FailsafeTemp);

        int? profile = awcc.Profile();
        bool modeChanged = _appliedMode != cfg.Mode || _reapply;
        _reapply = false;

        if (cfg.Mode == "bios")
        {
            if (modeChanged || _appliedBiosProfile != cfg.BiosProfile)
            {
                foreach (var f in hw.Fans) awcc.SetBoost(f.Id, 0);
                awcc.SetProfile(cfg.BiosProfile);
                _appliedBiosProfile = cfg.BiosProfile;
                profile = cfg.BiosProfile;
                foreach (var f in hw.Fans) _output[f.Id] = 0;
                log.LogInformation("BIOS profile {Profile:X2}", cfg.BiosProfile);
            }
        }
        else
        {
            _appliedBiosProfile = null;
            // Hotkeys, sleep or another app can switch the profile; manual control needs Custom.
            if (profile != Awcc.CustomProfile)
            {
                awcc.SetProfile(Awcc.CustomProfile);
                profile = Awcc.CustomProfile;
                log.LogInformation("switched to Custom profile");
            }
        }
        _appliedMode = cfg.Mode;

        var preset = cfg.Presets.FirstOrDefault(p => p.Name == cfg.ActivePreset);
        var fans = new List<FanState>();
        foreach (var fan in hw.Fans)
        {
            double output = _output.GetValueOrDefault(fan.Id, 0);
            double target = 0;
            double? input = null;
            string source = "";

            if (cfg.Mode == "manual")
            {
                target = cfg.Manual.GetValueOrDefault(fan.Id.ToString(), 0);
                output = target;
            }
            else if (cfg.Mode == "curve" && preset?.Fans.FirstOrDefault(f => f.FanId == fan.Id) is { } curve)
            {
                source = curve.Source;
                input = InputTemp(curve.Source);
                if (input is double t)
                {
                    double up = Evaluate(curve.Points, t);
                    // Hysteresis: slowing down requires the curve to drop even with
                    // the temperature shifted up by the band, so the fan doesn't hunt.
                    double down = Evaluate(curve.Points, t + c.Hysteresis);
                    target = up > output ? up : down < output ? down : output;
                    output = target > output
                        ? Math.Min(target, output + c.RampUpPerSec * dt)
                        : Math.Max(target, output - c.RampDownPerSec * dt);
                }
            }

            if (failsafe && cfg.Mode != "bios") output = target = 100;
            _output[fan.Id] = output;

            int? boost = awcc.Boost(fan.Id);
            if (cfg.Mode != "bios")
            {
                int raw = (int)Math.Round(output * 2.55);
                if (boost != raw || modeChanged)
                {
                    awcc.SetBoost(fan.Id, raw);
                    boost = raw;
                }
            }
            fans.Add(new FanState(fan.Id, fan.Name, awcc.Rpm(fan.Id), boost, Math.Round(output, 1),
                Math.Round(target, 1), input is null ? null : Math.Round(input.Value, 1), source));
        }

        var state = new ControllerState(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), cfg.Mode, profile,
            profile is int p ? Awcc.ProfileName(p) : null, preset?.Name, failsafe, null, sensors, fans);
        lock (_gate)
        {
            _state = state;
            _history.Enqueue(new HistorySample(state.Time,
                [.. sensors.Select(s => (double?)s.Temp)], [.. fans.Select(f => f.Rpm)], [.. fans.Select(f => f.Output)]));
            while (_history.Count > HistoryLength) _history.Dequeue();
        }
    }

    double? InputTemp(string source)
    {
        if (source.StartsWith("sensor:") && int.TryParse(source[7..], out var id))
            return _smoothed.TryGetValue(id, out var v) ? v : null;
        if (_smoothed.Count == 0) return null;
        return source == "max" ? _smoothed.Values.Max() : _smoothed.Values.Average();
    }

    /// <summary>Linear interpolation between points; flat beyond the ends.</summary>
    public static double Evaluate(List<CurvePoint> pts, double t)
    {
        if (pts.Count == 0) return 0;
        if (t <= pts[0].T) return pts[0].P;
        for (int i = 1; i < pts.Count; i++)
        {
            if (t <= pts[i].T)
            {
                var a = pts[i - 1];
                var b = pts[i];
                return a.P + (b.P - a.P) * (t - a.T) / (b.T - a.T);
            }
        }
        return pts[^1].P;
    }

    ControllerState EmptyState(AppConfig cfg) =>
        new(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), cfg.Mode, null, null, cfg.ActivePreset, false, null, [], []);

    /// <summary>Hands the fans back to the BIOS. Called on exit and Windows shutdown.</summary>
    public void Restore()
    {
        lock (_tickGate) RestoreLocked();
    }

    void RestoreLocked()
    {
        _halted = true;
        var cfg = store.Current;
        if (cfg.Mode == "bios") return;
        try
        {
            foreach (var f in hw.Fans) awcc.SetBoost(f.Id, 0);
            awcc.SetProfile(cfg.Control.ExitProfile);
            _appliedMode = null;
            log.LogInformation("restored BIOS profile {Profile:X2}", cfg.Control.ExitProfile);
        }
        catch (Exception ex)
        {
            log.LogError(ex, "restore failed");
        }
    }

    public override async Task StopAsync(CancellationToken ct)
    {
        await base.StopAsync(ct);
        Restore();
    }
}
