namespace FamilyPhotoSync.Server.Infrastructure;

/// <summary>Formatting helpers shared by the Razor Pages.</summary>
public static class DisplayFormat
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB"];

    public static string Bytes(long bytes)
    {
        double value = bytes;
        var unit = 0;

        while (value >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return $"{value:0.#} {Units[unit]}";
    }

    /// <summary>Formats a UTC instant in the server's local time zone.</summary>
    public static string FromUtc(DateTime? value) =>
        value is null || value.Value == DateTime.MinValue
            ? "—"
            : DateTime.SpecifyKind(value.Value, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm");

    /// <summary>Formats a wall-clock (already local) value.</summary>
    public static string Local(DateTime? value) =>
        value is null || value.Value == DateTime.MinValue
            ? "—"
            : value.Value.ToString("yyyy-MM-dd HH:mm");

    public static string Date(DateTime? value) =>
        value is null || value.Value == DateTime.MinValue
            ? "—"
            : value.Value.ToString("yyyy-MM-dd");
}
