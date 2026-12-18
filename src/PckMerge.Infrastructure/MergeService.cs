using PckMerge.Core;

namespace PckMerge.Infrastructure;

public sealed class MergeService(WorkerClient worker)
{
    public static string DefaultRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PckMerge", "sessions");
    public static void Save(Session session) => Data.Save(Path.Combine(session.Directory, "session.json"), session);
    public static Session Load(string path)
    {
        var session = Data.Load<Session>(path);
        if (session.SchemaVersion != 1) throw new InvalidDataException("Versão de sessão não suportada.");
        session.Directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        foreach (var package in new[] { session.Base, session.Custom, session.Official })
        {
            Paths.Inside(session.Directory, package.SnapshotPath); MergePlanner.Catalog(package);
        }
        foreach (var item in session.Items)
        {
            Paths.Internal(item.Path);
            if (item.ImportedPath is not null) Paths.Inside(session.Directory, item.ImportedPath);
        }
        return session;
    }
    public async Task<Session> Analyze(string baseline, string custom, string official, IProgress<string>? progress = null,
        CancellationToken cancellation = default, string? sessionsRoot = null, string? workspace = null)
    {
        var session = new Session();
        session.Directory = Path.GetFullPath(workspace ?? Path.Combine(sessionsRoot ?? DefaultRoot, session.Id));
        Directory.CreateDirectory(session.Directory);
        try
        {
            session.Base = await AnalyzeOne(baseline, "base");
            session.Custom = await AnalyzeOne(custom, "custom");
            session.Official = await AnalyzeOne(official, "official");
            session.Items = MergePlanner.Compare(session.Base, session.Custom, session.Official);
            session.State = session.Pending == 0 ? "Pronta para gerar" : "Conflitos pendentes";
            Save(session); return session;
        }
        catch { session.State = "Análise interrompida"; Save(session); throw; }

        async Task<Package> AnalyzeOne(string source, string role)
        {
            progress?.Report("Criando backup e analisando: " + Path.GetFileName(source));
            var raw = await PackageFiles.Copy(source, Path.Combine(session.Directory, "inputs", role), cancellation);
            var working = await PackageFiles.Copy(raw.SnapshotPath, Path.Combine(session.Directory, "work", role), cancellation);
            var response = await worker.Run(new() { Root = session.Directory, PackagePath = working.SnapshotPath }, cancellation);
            var analyzed = response.Package ?? throw new InvalidDataException("Catálogo ausente.");
            raw.Format = analyzed.Format; raw.Entries = analyzed.Entries;
            await PackageFiles.Verify(raw, cancellation); return raw;
        }
    }
    public async Task<string> Generate(Session session, string exportFolder, CancellationToken cancellation = default)
    {
        var expected = MergePlanner.Expected(session);
        foreach (var package in new[] { session.Base, session.Custom, session.Official }) await PackageFiles.Verify(package, cancellation);
        var destination = Path.GetFullPath(exportFolder);
        Directory.CreateDirectory(destination);
        if (Directory.EnumerateFileSystemEntries(destination).Any()) throw new IOException("Escolha uma pasta vazia para exportar o resultado.");
        if (destination.StartsWith(session.Directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Exporte para uma pasta fora da sessão.");
        session.State = "Gerando"; Save(session);
        try
        {
            var response = await worker.Run(new() { Operation = "build", Root = session.Directory, Session = session }, cancellation);
            var output = response.Output ?? throw new InvalidDataException("Resultado ausente.");
            Paths.Inside(session.Directory, output);
            var validated = response.Package ?? throw new InvalidDataException("Validação ausente.");
            MergePlanner.Validate(expected, validated);
            var exported = await PackageFiles.Copy(output, destination, cancellation);
            await PackageFiles.Verify(exported, cancellation);
            session.ResultPath = exported.SnapshotPath; session.ResultParts = exported.Parts;
            session.State = "Validada e exportada"; Save(session);
            // The pristine new official archive remains the next baseline, never the merged output.
            Data.Save(Path.Combine(session.Directory, "next-cycle.json"), new NextCycle(session.Official.SnapshotPath, session.ResultPath, session.Id));
            return session.ResultPath;
        }
        catch { session.State = "Geração interrompida"; Save(session); throw; }
    }
    public async Task<string> SaveInPlace(Session session, CancellationToken cancellation = default)
    {
        var expected = MergePlanner.Expected(session);
        foreach (var package in new[] { session.Base, session.Custom, session.Official }) await PackageFiles.Verify(package, cancellation);
        var target = Path.GetFullPath(session.Official.OriginalPath);
        if (!target.EndsWith(".pck", StringComparison.OrdinalIgnoreCase) || session.Official.Parts.Count != 1)
            throw new InvalidDataException("A substituição exige um original novo .pck de parte única.");
        if (new[] { session.Base.OriginalPath, session.Custom.OriginalPath }.Any(path =>
            string.Equals(Path.GetFullPath(path), target, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("O original novo deve ser um arquivo diferente da base e do personalizado.");

        var installedHere = string.Equals(session.ResultPath, target, StringComparison.OrdinalIgnoreCase) && session.ResultParts.Count == 1;
        var before = installedHere ? session.ResultParts : session.Official.Parts;
        async Task CheckFile(string path, IReadOnlyList<Part> parts, CancellationToken ct)
        {
            var actual = await PackageFiles.Fingerprint(path, ct);
            if (actual.Count != 1 || parts.Count != 1 || actual[0].Size != parts[0].Size || actual[0].Sha256 != parts[0].Sha256)
                throw new IOException("O arquivo mudou desde a comparação. Refaça a análise antes de substituir: " + path);
        }
        async Task<string> PreservePersonalized(string source, IReadOnlyList<Part> parts)
        {
            var archive = await PackageFiles.Copy(source, Path.Combine(session.Directory, "results", Guid.NewGuid().ToString("N")), cancellation);
            await CheckFile(archive.SnapshotPath, parts, cancellation);
            return archive.SnapshotPath;
        }
        await CheckFile(target, before, cancellation);
        if (session.PristineBackupPath is not null) await CheckFile(session.PristineBackupPath, session.Official.Parts, cancellation);
        var manifestHash = Data.Hash(System.Text.Encoding.UTF8.GetBytes(string.Join('\n', expected.OrderBy(x => x.Path, StringComparer.Ordinal)
            .Select(x => $"{x.Path}|{x.Size}|{x.Sha256}"))));
        if (installedHere && session.InstalledManifestHash == manifestHash && session.PristineBackupPath is not null)
        {
            if (session.PersonalizedSnapshotPath is null || !File.Exists(session.PersonalizedSnapshotPath))
                session.PersonalizedSnapshotPath = await PreservePersonalized(target, before);
            else await CheckFile(session.PersonalizedSnapshotPath, before, cancellation);
            session.State = "Validada e instalada"; Save(session);
            Data.Save(Path.Combine(session.Directory, "next-cycle.json"), new NextCycle(session.PristineBackupPath, session.PersonalizedSnapshotPath, session.Id));
            CleanTemporaryData(session);
            return target;
        }

        var folder = Path.GetDirectoryName(target)!;
        var id = Guid.NewGuid().ToString("N");
        var staged = Path.Combine(folder, $".{Path.GetFileName(target)}.{id}.tmp");
        var backup = session.ReferenceRoot is not null
            ? Path.Combine(folder, $".{Path.GetFileName(target)}.{id}.rollback.pck")
            : Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(target)}.{DateTime.Now:yyyyMMdd-HHmmssfff}.{id[..8]}.pck.bkp");
        var priorResult = session.ResultPath;
        var priorParts = session.ResultParts;
        var priorBackup = session.BackupPath;
        var priorPristine = session.PristineBackupPath;
        var priorManifest = session.InstalledManifestHash;
        var priorPersonalized = session.PersonalizedSnapshotPath;
        var replaced = false;
        var preparedHash = "";
        static void DeleteStaging(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Debug.WriteLine(ex); }
        }
        session.State = "Gerando para substituir"; Save(session);
        try
        {
            var response = await worker.Run(new() { Operation = "build", Root = session.Directory, Session = session }, cancellation);
            var output = Paths.Inside(session.Directory, response.Output ?? throw new InvalidDataException("Resultado ausente."));
            var validated = response.Package ?? throw new InvalidDataException("Validação ausente.");
            MergePlanner.Validate(expected, validated);
            if (validated.Parts.Count != 1) throw new InvalidDataException("Resultado multipartes não pode substituir este pacote.");
            preparedHash = validated.Parts[0].Sha256;
            // A game patch may overwrite the installed path. Retain the merged bytes independently for the next three-way comparison.
            var personalized = await PreservePersonalized(output, validated.Parts);
            await using (var input = new FileStream(output, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true))
            await using (var copy = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                await input.CopyToAsync(copy, cancellation); copy.Flush(true);
            }
            if (new FileInfo(staged).Length != validated.Parts[0].Size || await Data.HashFile(staged, cancellation) != validated.Parts[0].Sha256)
                throw new IOException("A cópia preparada para instalação diverge do resultado validado.");
            await CheckFile(target, before, cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (session.ReferenceRoot is not null)
                RollingReferences.RecordInstall(session, backup, before, validated.Parts, personalized, manifestHash);
            // Same directory/volume: Windows preserves the old target as the backup during replacement.
            if (File.Exists(backup)) throw new IOException("O nome do backup já existe. Nenhum arquivo foi substituído.");
            File.Replace(staged, target, backup);
            replaced = true;
            // Complete the commit even if cancellation arrives after the replacement.
            await CheckFile(backup, before, CancellationToken.None);
            await CheckFile(target, validated.Parts, CancellationToken.None);
            session.ResultPath = target;
            session.ResultParts = await PackageFiles.Fingerprint(target);
            session.BackupPath = backup;
            session.PristineBackupPath ??= backup;
            session.InstalledManifestHash = manifestHash;
            session.PersonalizedSnapshotPath = personalized;
            session.State = "Validada e instalada";
            Save(session);
            Data.Save(Path.Combine(session.Directory, "next-cycle.json"), new NextCycle(session.PristineBackupPath, personalized, session.Id));
        }
        catch (Exception failure)
        {
            if (replaced)
            {
                var restore = Path.Combine(folder, $".{Path.GetFileName(target)}.{id}.restore.tmp");
                try
                {
                    if (!File.Exists(target) || await Data.HashFile(target) != preparedHash)
                        throw new IOException("O destino foi alterado por outro processo depois da troca; ele foi preservado para revisão.");
                    File.Copy(backup, restore, false);
                    File.Replace(restore, target, null);
                }
                catch (Exception restoreFailure)
                {
                    throw new IOException($"Não foi possível finalizar nem restaurar automaticamente. O backup está preservado em: {backup}",
                        new AggregateException(failure, restoreFailure));
                }
                finally { DeleteStaging(restore); }
            }
            session.ResultPath = priorResult; session.ResultParts = priorParts;
            session.BackupPath = priorBackup; session.PristineBackupPath = priorPristine; session.InstalledManifestHash = priorManifest;
            session.PersonalizedSnapshotPath = priorPersonalized;
            session.State = "Instalação interrompida";
            try { Save(session); }
            catch (Exception metadataFailure) when (metadataFailure is IOException or UnauthorizedAccessException) { System.Diagnostics.Debug.WriteLine(metadataFailure); }
            throw;
        }
        finally { DeleteStaging(staged); }

        CleanTemporaryData(session);
        return target;
    }
    internal static void CleanTemporaryData(Session session)
    {
        // Only disposable worker data; raw snapshots/imports remain available for session recovery.
        foreach (var name in new[] { "work", "preview", "generation" })
        {
            try
            {
                var scratch = Paths.Inside(session.Directory, Path.Combine(session.Directory, name));
                if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { System.Diagnostics.Debug.WriteLine(ex); }
        }
    }

    public async Task<string?> ReadVersion(Session session, Package package, string internalPath, CancellationToken ct = default)
    {
        if (!package.Entries.Any(x => x.Path == internalPath)) return null;
        var entry = package.Entries.Single(x => x.Path == internalPath);
        var key = Data.Hash(System.Text.Encoding.UTF8.GetBytes(string.Join('|', package.Parts.Select(x => x.Sha256))))[..16];
        var scratch = Path.Combine(session.Directory, "preview", key);
        Directory.CreateDirectory(scratch);
        var output = Path.Combine(scratch, entry.Sha256 + ".bin");
        if (File.Exists(output) && await Data.HashFile(output, ct) == entry.Sha256) return output;
        var marker = Path.Combine(scratch, "copy.json");
        Package copy;
        if (File.Exists(marker)) copy = Data.Load<Package>(marker);
        else
        {
            copy = await PackageFiles.Copy(package.SnapshotPath, Path.Combine(scratch, Guid.NewGuid().ToString("N")), ct);
            if (!copy.Parts.SequenceEqual(package.Parts)) throw new InvalidDataException("O backup diverge do catálogo.");
            Data.Save(marker, copy);
        }
        Paths.Inside(scratch, copy.SnapshotPath);
        await worker.Run(new() { Operation = "read", Root = session.Directory, PackagePath = copy.SnapshotPath,
            EntryPath = internalPath, Destination = output }, ct);
        if (await Data.HashFile(output, ct) != entry.Sha256) throw new InvalidDataException("A versão exportada diverge do catálogo.");
        return output;
    }
    public async Task<TextMergeResult> CompareLines(Session session, MergeItem item, CancellationToken ct = default)
    {
        if (item.Base is null || item.Custom is null || item.Official is null)
            return new(null, "A mesclagem por linhas exige o arquivo presente nas três versões.", [], []);
        if (new[] { item.Base, item.Custom, item.Official }.Any(x => x.Size > TextLineMerge.MaxBytes))
            return new(null, "Mesclagem por linhas limitada a 1 MiB por versão. Exporte para revisão manual.", [], []);
        var versions = new List<byte[]>();
        foreach (var package in new[] { session.Base, session.Custom, session.Official })
        {
            var file = await ReadVersion(session, package, item.Path, ct)
                ?? throw new InvalidDataException("Versão ausente: " + item.Path);
            versions.Add(await File.ReadAllBytesAsync(file, ct));
        }
        return await Task.Run(() => TextLineMerge.Compare(versions[0], versions[1], versions[2], ct), ct);
    }
    public async Task MergeLines(Session session, MergeItem item, CancellationToken ct = default)
    {
        if (!session.Items.Contains(item)) throw new InvalidDataException("O arquivo não pertence à comparação aberta.");
        var result = await CompareLines(session, item, ct);
        if (result.Content is null) throw new InvalidOperationException(result.Message);
        var folder = Path.Combine(session.Directory, "imports"); Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".bin");
        await File.WriteAllBytesAsync(target, result.Content, ct);
        ct.ThrowIfCancellationRequested();
        item.Imported = new(item.Path, result.Content.Length, Data.Hash(result.Content));
        item.ImportedPath = target; item.Choice = Choice.Imported; item.MergedByLines = true;
        session.State = session.Pending == 0 ? "Pronta para gerar" : "Conflitos pendentes";
        Save(session);
    }
    public static async Task Import(Session session, MergeItem item, string path, CancellationToken ct = default)
    {
        if (new FileInfo(path).Length > 256L * 1024 * 1024) throw new IOException("O limite por arquivo é 256 MiB.");
        var folder = Path.Combine(session.Directory, "imports"); Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".bin");
        await using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        await using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write)) await input.CopyToAsync(output, ct);
        item.Imported = new(item.Path, new FileInfo(target).Length, await Data.HashFile(target, ct));
        item.ImportedPath = target; item.Choice = Choice.Imported; item.MergedByLines = false; Save(session);
    }
}
public sealed record NextCycle(string Baseline, string Custom, string SessionId);
