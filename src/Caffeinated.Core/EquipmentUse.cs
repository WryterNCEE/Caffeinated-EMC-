namespace Caffeinated.Core;

/// <summary>One item of equipment that a run used, as its record names it (ISO/IEC 17025 6.4.13, 7.5.1).</summary>
public sealed record EquipmentUse(string Role, string Name, string Model, string Serial, DateOnly? CalibrationDue, string Certificate)
{
    public string Describe() =>
        $"{Role}: {Name} · {Model} s/n {Serial} · " +
        (CalibrationDue is { } d ? $"calibration due {d:yyyy-MM-dd}" : "calibration due date not recorded") +
        (Certificate.Length > 0 ? $" (certificate {Certificate})" : "");
}
