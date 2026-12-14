using System.Management;

namespace FanCurve;

public record FanInfo(int Id, string Name, int? SensorId);
public record SensorInfo(int Id, string Name);
public record ProfileInfo(int Id, string Name);
public record HardwareInfo(List<FanInfo> Fans, List<SensorInfo> Sensors, List<ProfileInfo> Profiles);

/// <summary>
/// Wrapper over the Alienware AWCC WMI interface (root\WMI AWCCWmiMethodFunction).
/// Protocol as in Linux drivers/platform/x86/dell/alienware-wmi-wmax.c: the 32-bit
/// argument packs operation | arg1 &lt;&lt; 8 | arg2 &lt;&lt; 16.
/// </summary>
public sealed class Awcc : IDisposable
{
    const string ThermalInformation = "Thermal_Information";
    const string ThermalControl = "Thermal_Control";
    const string GetFanSensors = "GetFanSensors";

    // Thermal_Information operations
    const byte OpSystemDescription = 0x02;
    const byte OpResourceId = 0x03;
    const byte OpTemperature = 0x04;
    const byte OpFanRpm = 0x05;
    const byte OpCurrentProfile = 0x0B;
    const byte OpFanBoost = 0x0C;
    // Thermal_Control operations
    const byte OpActivateProfile = 0x01;
    const byte OpSetFanBoost = 0x02;
    // GetFanSensors operations
    const byte OpFanSensorCount = 0x01;
    const byte OpFanSensorId = 0x02;

    public const int CustomProfile = 0x00;

    readonly ManagementObject _instance;
    readonly Lock _gate = new();

    public Awcc()
    {
        using var cls = new ManagementClass(@"root\WMI", "AWCCWmiMethodFunction", null);
        _instance = cls.GetInstances().Cast<ManagementObject>().FirstOrDefault()
            ?? throw new InvalidOperationException("Alienware AWCC interface not found on this computer.");
    }

    uint? Call(string method, byte op, byte a1 = 0, byte a2 = 0)
    {
        lock (_gate)
        {
            using var args = _instance.GetMethodParameters(method);
            args["arg2"] = (uint)(op | a1 << 8 | a2 << 16);
            using var result = _instance.InvokeMethod(method, args, null);
            var value = Convert.ToUInt32(result["argr"]);
            return value is 0xFFFFFFFF or 0xFFFFFFFE ? null : value;
        }
    }

    public int? Temperature(int sensorId)
    {
        var v = Call(ThermalInformation, OpTemperature, (byte)sensorId);
        // The BIOS occasionally reports nonsense (thousands of degrees); drop it.
        return v is null or > 150 ? null : (int)v;
    }

    public int? Rpm(int fanId) => (int?)Call(ThermalInformation, OpFanRpm, (byte)fanId);
    public int? Boost(int fanId) => (int?)Call(ThermalInformation, OpFanBoost, (byte)fanId);
    public int? Profile() => (int?)(Call(ThermalInformation, OpCurrentProfile) & 0xFF);
    public void SetBoost(int fanId, int raw) => Call(ThermalControl, OpSetFanBoost, (byte)fanId, (byte)Math.Clamp(raw, 0, 255));
    public void SetProfile(int profileId) => Call(ThermalControl, OpActivateProfile, (byte)profileId);

    public HardwareInfo Discover()
    {
        var desc = Call(ThermalInformation, OpSystemDescription) ?? 0;
        int fanCount = (int)(desc & 0xFF);
        int sensorCount = (int)(desc >> 8 & 0xFF);
        int unknownCount = (int)(desc >> 16 & 0xFF);
        int profileCount = (int)(desc >> 24 & 0xFF);

        var fans = new List<FanInfo>();
        var sensors = new List<SensorInfo>();
        var profiles = new List<ProfileInfo>();

        for (int i = 0; i < fanCount; i++)
        {
            if (Call(ThermalInformation, OpResourceId, (byte)i) is not uint id) break;
            int fanId = (int)(id & 0xFF);
            int? sensor = null;
            if (Call(GetFanSensors, OpFanSensorCount, (byte)fanId) is > 0
                && Call(GetFanSensors, OpFanSensorId, (byte)fanId, 0) is uint s)
                sensor = (int)(s & 0xFF);
            fans.Add(new FanInfo(fanId, FanName(fanId, sensor), sensor));
        }
        for (int i = fanCount; i < fanCount + sensorCount; i++)
        {
            if (Call(ThermalInformation, OpResourceId, (byte)i) is not uint id) break;
            int sensorId = (int)(id & 0xFF);
            sensors.Add(new SensorInfo(sensorId, SensorName(sensorId)));
        }
        int firstProfile = fanCount + sensorCount + unknownCount;
        for (int i = firstProfile; i < firstProfile + profileCount; i++)
        {
            if (Call(ThermalInformation, OpResourceId, (byte)i) is not uint id) break;
            int profileId = (int)(id & 0xFF);
            profiles.Add(new ProfileInfo(profileId, ProfileName(profileId)));
        }
        profiles.Sort((a, b) => ProfileOrder(a.Id).CompareTo(ProfileOrder(b.Id)));
        return new HardwareInfo(fans, sensors, profiles);
    }

    static string SensorName(int id) => id switch
    {
        0x01 => "CPU",
        0x03 => "Front",
        0x06 => "GPU",
        _ => $"Sensor 0x{id:X2}",
    };

    static string FanName(int id, int? sensor) => sensor switch
    {
        0x01 => "CPU fan",
        0x06 => "GPU fan",
        _ => id switch
        {
            0x32 => "CPU fan",
            0x33 => "GPU fan",
            _ => $"Fan 0x{id:X2}",
        },
    };

    public static string ProfileName(int id) => id switch
    {
        0x00 => "Custom (manual control)",
        0x96 or 0xA3 => "Quiet",
        0x97 or 0xA0 => "Balanced",
        0x98 or 0xA1 => "Balanced Performance",
        0x99 or 0xA4 => "Performance",
        0xA2 => "Cool",
        0xA5 => "Low Power",
        0xAB => "G-Mode",
        _ => $"Profile 0x{id:X2}",
    };

    static int ProfileOrder(int id) => id switch
    {
        0xA5 => 0,
        0x96 or 0xA3 => 1,
        0xA2 => 2,
        0x97 or 0xA0 => 3,
        0x98 or 0xA1 => 4,
        0x99 or 0xA4 => 5,
        0xAB => 6,
        _ => 7,
    };

    public void Dispose() => _instance.Dispose();
}
