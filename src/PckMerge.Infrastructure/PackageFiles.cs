using PckMerge.Core;
using System.Security.Cryptography;

namespace PckMerge.Infrastructure;

public static class PackageFiles
{
    public static List<string> Find(string path)
    {
        path = Path.GetFullPath(path);
        var backup = path.EndsWith(".pck.bkp", StringComparison.OrdinalIgnoreCase);
        if (!File.Exists(path) || (!path.EndsWith(".pck", StringComparison.OrdinalIgnoreCase) && !backup))
            throw new InvalidDataException("Selecione um arquivo .pck ou .pck.bkp existente: " + path);
        if (backup)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Selecione um arquivo real, sem link simbólico.");
            return [path]; // In-place saving only produces single-part backups.
        }
        var prefix = Path.ChangeExtension(path, null);
        var result = new List<string> { path };
        for (var i = 0; ; ++i)
        {
            var part = prefix + ".pkx" + (i == 0 ? "" : i.ToString());
            if (!File.Exists(part)) break;
            result.Add(part);
        }
        var candidates = Directory.EnumerateFiles(Path.GetDirectoryName(path)!, Path.GetFileName(prefix) + ".pkx*")
            .Where(x => Path.GetExtension(x).Equals(".pkx", StringComparison.OrdinalIgnoreCase) ||
                (Path.GetExtension(x).StartsWith(".pkx", StringComparison.OrdinalIgnoreCase) && int.TryParse(Path.GetExtension(x)[4..], out _)));
        if (candidates.Any(x => !result.Contains(x, StringComparer.OrdinalIgnoreCase)))
            throw new InvalidDataException("A sequência de partes .pkx está incompleta: " + path);
        if (result.Any(x => (File.GetAttributes(x) & FileAttributes.ReparsePoint) != 0))
            throw new InvalidDataException("Selecione arquivos reais, sem links simbólicos.");
        return result;
    }
    public static async Task<List<Part>> Fingerprint(string path, CancellationToken ct = default)
    {
        var parts = new List<Part>();
        foreach (var file in Find(path)) parts.Add(new(Path.GetFileName(file), new FileInfo(file).Length, await Data.HashFile(file, ct)));
        return parts;
    }
    public static async Task Verify(Package package, CancellationToken ct = default)
    {
        if (!(await Fingerprint(package.SnapshotPath, ct)).SequenceEqual(package.Parts))
            throw new InvalidDataException("O backup foi alterado: " + package.SnapshotPath);
    }
    public static async Task<Package> Copy(string source, string folder, CancellationToken ct = default)
    {
        Directory.CreateDirectory(folder);
        var files = Find(source);
        // Lock every part before copying any bytes; updater activity must not produce mixed snapshots.
        var handles = new List<FileStream>();
        try
        {
            foreach (var file in files) handles.Add(new(file, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true));
            if (!Find(source).SequenceEqual(files, StringComparer.OrdinalIgnoreCase)) throw new IOException("O conjunto de partes mudou durante a cópia.");
            string SnapshotName(string path) => path.EndsWith(".pck.bkp", StringComparison.OrdinalIgnoreCase)
                ? Path.GetFileNameWithoutExtension(path) : Path.GetFileName(path);
            var package = new Package { OriginalPath = Path.GetFullPath(source), SnapshotPath = Path.Combine(folder, SnapshotName(source)) };
            foreach (var input in handles)
            {
                var destination = Path.Combine(folder, SnapshotName(input.Name));
                await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[65536]; int count;
                while ((count = await input.ReadAsync(buffer, ct)) != 0)
                {
                    hash.AppendData(buffer, 0, count); await output.WriteAsync(buffer.AsMemory(0, count), ct);
                }
                output.Flush(true);
                package.Parts.Add(new(Path.GetFileName(destination), output.Length, Convert.ToHexString(hash.GetHashAndReset())));
            }
            if (!Find(source).SequenceEqual(files, StringComparer.OrdinalIgnoreCase)) throw new IOException("O conjunto de partes mudou durante a cópia.");
            return package;
        }
        finally { foreach (var file in handles) file.Dispose(); }
    }
}
