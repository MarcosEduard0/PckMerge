using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PckMerge.Core;

public enum Choice { Pending, Official, Custom, Delete, Imported }
public sealed record Entry(string Path, long Size, string Sha256);
public sealed record Part(string Name, long Size, string Sha256);
public sealed class Package
{
    public string OriginalPath { get; set; } = "";
    public string SnapshotPath { get; set; } = "";
    public string Format { get; set; } = "";
    public List<Part> Parts { get; set; } = [];
    public List<Entry> Entries { get; set; } = [];
}
public sealed class MergeItem
{
    public string Path { get; set; } = "";
    public Entry? Base { get; set; }
    public Entry? Custom { get; set; }
    public Entry? Official { get; set; }
    public string Status { get; set; } = "";
    public bool Conflict { get; set; }
    public Choice Choice { get; set; }
    public Entry? Imported { get; set; }
    public string? ImportedPath { get; set; }
    public bool MergedByLines { get; set; }
    [JsonIgnore] public Entry? Expected => Choice switch
    {
        Choice.Official => Official, Choice.Custom => Custom, Choice.Imported => Imported ?? throw new InvalidDataException("Correção importada ausente: " + Path),
        Choice.Delete => null, _ => throw new InvalidOperationException($"Conflito pendente: {Path}")
    };
    public string Decision => Choice switch
    {
        Choice.Pending => "Pendente", Choice.Official => Official is null ? "Remover (jogo)" : "Original novo",
        Choice.Custom => Custom is null ? "Remover (personalizado)" : "Personalizado",
        Choice.Delete => "Remover", Choice.Imported => MergedByLines ? "Mesclado por linhas" : "Arquivo importado", _ => ""
    };
}
public sealed class Session
{
    public int SchemaVersion { get; set; } = 1;
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTimeOffset Created { get; set; } = DateTimeOffset.UtcNow;
    public string Directory { get; set; } = "";
    public Package Base { get; set; } = new();
    public Package Custom { get; set; } = new();
    public Package Official { get; set; } = new();
    // User-selected sources are distinct from the rotating, immutable working snapshots.
    public Package? BaseSource { get; set; }
    public Package? CustomSource { get; set; }
    public List<MergeItem> Items { get; set; } = [];
    public string State { get; set; } = "Criada";
    public string? ResultPath { get; set; }
    public string? BackupPath { get; set; }
    public string? PristineBackupPath { get; set; }
    public string? InstalledManifestHash { get; set; }
    public List<Part> ResultParts { get; set; } = [];
    public string? PersonalizedSnapshotPath { get; set; }
    public string? ReferenceRoot { get; set; }
    public int Pending => Items.Count(x => x.Choice == Choice.Pending);
}
public sealed class WorkerRequest
{
    public string Operation { get; set; } = "analyze";
    public string Root { get; set; } = "";
    public string PackagePath { get; set; } = "";
    public string? EntryPath { get; set; }
    public string? Destination { get; set; }
    public Session? Session { get; set; }
}
public sealed class WorkerResponse
{
    public bool Success { get; set; }
    public string? Error { get; set; }
    public Package? Package { get; set; }
    public string? Output { get; set; }
}
public static class Data
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, Converters = { new JsonStringEnumConverter() }, PropertyNameCaseInsensitive = true
    };
    public static string Hash(ReadOnlySpan<byte> data) => Convert.ToHexString(SHA256.HashData(data));
    public static async Task<string> HashFile(string path, CancellationToken cancellation = default)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
        return Convert.ToHexString(await SHA256.HashDataAsync(file, cancellation));
    }
    public static void Save<T>(string path, T value)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(file, value, Json); file.Flush(true);
        }
        File.Move(temp, path, true);
    }
    public static T Load<T>(string path) => JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json)
        ?? throw new InvalidDataException("Documento vazio: " + path);
}
