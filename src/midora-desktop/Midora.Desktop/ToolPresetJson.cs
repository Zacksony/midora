using System.IO;
using System.Text.Json;
using Midora.Common.Coordination;
using System.Security.Cryptography;

namespace Midora.Desktop;

internal static class ToolPresetJson
{
    // Keep the identity as well as the hash: deleting and recreating identical JSON
    // with the same name must invalidate an older delete confirmation.
    internal static string Revision(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Preset links are not supported.");
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaximumBytes) throw new InvalidDataException("The preset exceeds its file size limit.");
        try
        {
            return WindowsStorageIdentity.Read(stream.SafeFileHandle).Token +
                Convert.ToHexString(SHA256.HashData(stream));
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new IOException("Cannot verify the preset file.", ex);
        }
    }

    internal static void Delete(string path, string? revision)
    {
        using var guard = ResourceGate.ForFile(path);
        if (revision is null || Revision(path) != revision)
            throw new IOException("This preset changed. Refresh the list before deleting it.");
        File.Delete(path);
    }

    internal const int MaximumBytes = 262_144;
    internal static T Read<T>(string path, JsonSerializerOptions options)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan);
        if (stream.Length > MaximumBytes) throw new InvalidDataException("The preset exceeds its file size limit.");
        byte[] bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        using JsonDocument document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16 });
        CheckDuplicates(document.RootElement);
        return JsonSerializer.Deserialize<T>(bytes, options) ?? throw new InvalidDataException("The preset is empty.");
    }

    private static void CheckDuplicates(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
        { foreach (var value in element.EnumerateArray()) CheckDuplicates(value); return; }
        if (element.ValueKind != JsonValueKind.Object) return;
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!names.Add(property.Name)) throw new InvalidDataException($"Duplicate preset property '{property.Name}'.");
            CheckDuplicates(property.Value);
        }
    }
}
