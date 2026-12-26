using System.Text.Json.Serialization;

namespace NexaRemote.App;

internal sealed class FavoriteDevice
{
    public string DeviceId { get; set; } = string.Empty;

    public string VerificationCode { get; set; } = string.Empty;

    public string NoteName { get; set; } = string.Empty;

    public long AddedAtUnixMs { get; set; }

    [JsonIgnore]
    public string FormattedDeviceId
    {
        get
        {
            var digits = new string(DeviceId.Where(char.IsDigit).ToArray());
            return digits.Length == 9
                ? $"{digits[..3]} {digits[3..6]} {digits[6..]}"
                : DeviceId;
        }
    }

    [JsonIgnore]
    public string DisplayName =>
        string.IsNullOrWhiteSpace(NoteName) ? $"Device {FormattedDeviceId}" : NoteName.Trim();

    [JsonIgnore]
    public string NormalizedDeviceId => new string(DeviceId.Where(char.IsDigit).ToArray());

    public FavoriteDevice Clone() => new()
    {
        DeviceId = DeviceId,
        VerificationCode = VerificationCode,
        NoteName = NoteName,
        AddedAtUnixMs = AddedAtUnixMs,
    };
}
