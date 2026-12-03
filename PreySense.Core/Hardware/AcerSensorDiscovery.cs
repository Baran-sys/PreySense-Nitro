using System;
using System.Collections.Generic;
using System.Linq;

namespace PreySense.Core.Hardware;

public enum AcerSensorId : byte
{
    CpuTemperature = 1,
    CpuFanRpm = 2,
    SystemTemperature = 3,
    SystemFanRpm = 4,
    System2FanRpm = 5,
    GpuFanRpm = 6,
    Gpu2FanRpm = 7,
    GpuTemperatureAltA = 9,
    GpuTemperature = 10,
    GpuTemperatureAltB = 11
}

public sealed record AcerFanChannel(
    string Name,
    AcerSensorId RpmSensor,
    int? GroupBit = null,
    byte? SpeedId = null)
{
    public bool Controllable => GroupBit.HasValue && SpeedId.HasValue;

    public static readonly AcerFanChannel Cpu = new("CPU", AcerSensorId.CpuFanRpm, GroupBit: 0, SpeedId: 1);
    public static readonly AcerFanChannel Gpu = new("GPU", AcerSensorId.GpuFanRpm, GroupBit: 3, SpeedId: 4);
    public static readonly AcerFanChannel Gpu2 = new("GPU 2", AcerSensorId.Gpu2FanRpm, GroupBit: 4, SpeedId: 5);
    public static readonly AcerFanChannel System = new("System", AcerSensorId.SystemFanRpm);
    public static readonly AcerFanChannel System2 = new("System 2", AcerSensorId.System2FanRpm);

    public static IReadOnlyList<AcerFanChannel> Known { get; } = [Cpu, Gpu, Gpu2, System, System2];
}

public static class AcerSensorDiscovery
{
    public static IReadOnlyList<AcerSensorId> DecodeSupportedSensorMask(ulong rawOutput)
    {
        if ((rawOutput & 0xFF) != 0)
            return [];

        ulong mask = rawOutput >> 24;
        if (mask == 0)
            return [];

        var result = new List<AcerSensorId>();
        foreach (AcerSensorId id in Enum.GetValues<AcerSensorId>())
        {
            if ((mask & (1UL << ((int)id - 1))) != 0)
                result.Add(id);
        }
        return result;
    }

    public static IReadOnlyList<AcerFanChannel> DiscoverFans(IReadOnlyCollection<AcerSensorId> sensors)
    {
        if (sensors is null || sensors.Count == 0)
            return [AcerFanChannel.Cpu, AcerFanChannel.Gpu];

        var found = AcerFanChannel.Known.Where(f => sensors.Contains(f.RpmSensor)).ToList();
        return found.Count > 0 ? found : [AcerFanChannel.Cpu, AcerFanChannel.Gpu];
    }

    public static ulong BuildFanBehaviorMask(IEnumerable<(int GroupBit, byte Behavior)> settings)
    {
        ulong mask = 0;
        ulong modes = 0;
        foreach (var (bit, behavior) in settings)
        {
            mask |= 1UL << bit;
            modes |= (ulong)behavior << (16 + 2 * bit);
        }
        return mask | modes;
    }
}
