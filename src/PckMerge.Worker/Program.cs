using PckMerge.Core;
using PckMerge.Infrastructure;
using PckMerge.Worker;
using System.Runtime.InteropServices;

if (args.Length != 2) return 2;
try
{
    var request = Data.Load<WorkerRequest>(args[0]);
    Paths.Inside(request.Root, args[0]); Paths.Inside(request.Root, args[1]);
    var provenance = Data.Load<Dictionary<string, string>>(Path.Combine(AppContext.BaseDirectory, "provenance.json"));
    var dll = Path.Combine(AppContext.BaseDirectory, "pckdll_x64.dll");
    if (await Data.HashFile(dll) != provenance["sha256"]) throw new InvalidDataException("O motor nativo não corresponde à versão homologada.");
    NativeLibrary.SetDllImportResolver(typeof(NativePck).Assembly, (name, _, _) =>
        name == "pckdll_x64.dll" ? NativeLibrary.Load(dll) : 0);
    WorkerResponse response;
    if (request.Operation == "build") response = await Build(request);
    else
    {
        var path = Paths.Inside(request.Root, request.PackagePath);
        if (!path.StartsWith(Path.Combine(request.Root, "work") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
            !path.StartsWith(Path.Combine(request.Root, "preview") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Leitura nativa permitida somente em cópias de trabalho; backups não podem ser abertos diretamente.");
        var before = await PackageFiles.Fingerprint(path);
        using var pck = new NativePck(path);
        if (request.Operation == "analyze")
            response = new() { Success = true, Package = new() { Format = pck.Format, Entries = pck.Manifest(), Parts = before, SnapshotPath = path } };
        else if (request.Operation == "read")
        {
            var output = Paths.Inside(request.Root, request.Destination ?? "");
            var bytes = pck.Read(Paths.Internal(request.EntryPath ?? ""));
            await File.WriteAllBytesAsync(output, bytes);
            response = new() { Success = true, Output = output };
        }
        else throw new InvalidDataException("Operação desconhecida.");
        if (!(await PackageFiles.Fingerprint(path)).SequenceEqual(before))
            throw new InvalidDataException("O motor modificou uma cópia durante a leitura. Análise bloqueada; os backups originais foram preservados.");
    }
    Data.Save(args[1], response); return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex);
    Data.Save(args[1], new WorkerResponse { Error = ex.Message }); return 1;
}

static async Task<WorkerResponse> Build(WorkerRequest request)
{
    var session = request.Session ?? throw new InvalidDataException("Sessão ausente.");
    var expected = MergePlanner.Expected(session);
    if (expected.Count == 0) throw new InvalidDataException("A geração de um pacote vazio ainda não foi homologada.");
    foreach (var package in new[] { session.Base, session.Custom, session.Official })
    {
        Paths.Inside(request.Root, package.SnapshotPath); await PackageFiles.Verify(package);
    }
    // Export only the native operations exercised by integration tests. Multipart output needs a separate qualification.
    if (session.Official.Parts.Count != 1 || session.Official.Parts.Sum(x => x.Size) + expected.Sum(x => x.Size) > 1536L * 1024 * 1024)
        throw new InvalidDataException("Este MVP gera pacotes únicos até o orçamento de 1,5 GiB. Escrita multipartes exige homologação adicional.");
    var job = Path.Combine(request.Root, "generation", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(job);
    var overlay = Path.Combine(job, "overlay"); Directory.CreateDirectory(overlay);
    var customCopy = await PackageFiles.Copy(session.Custom.SnapshotPath, Path.Combine(job, "custom"));
    var customBefore = await PackageFiles.Fingerprint(customCopy.SnapshotPath);
    using (var custom = new NativePck(customCopy.SnapshotPath))
        foreach (var item in session.Items.Where(x => x.Choice == Choice.Custom && x.Custom is not null))
        {
            var bytes = custom.Read(item.Path);
            if (Data.Hash(bytes) != item.Custom!.Sha256) throw new InvalidDataException("Personalização diverge do catálogo: " + item.Path);
            var target = Paths.Inside(overlay, Path.Combine(overlay, Paths.Internal(item.Path).Replace('/', Path.DirectorySeparatorChar)));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!); await File.WriteAllBytesAsync(target, bytes);
        }
    if (!(await PackageFiles.Fingerprint(customCopy.SnapshotPath)).SequenceEqual(customBefore)) throw new InvalidDataException("Abertura alterou a cópia personalizada.");
    foreach (var item in session.Items.Where(x => x.Choice == Choice.Imported))
    {
        var imported = Paths.Inside(request.Root, item.ImportedPath ?? "");
        if (new FileInfo(imported).Length > NativePck.MaximumEntrySize) throw new InvalidDataException("Correção importada excede 256 MiB.");
        var bytes = await File.ReadAllBytesAsync(imported);
        if (item.Imported is null || bytes.LongLength != item.Imported.Size || Data.Hash(bytes) != item.Imported.Sha256)
            throw new InvalidDataException("Arquivo importado foi alterado: " + item.Path);
        var target = Paths.Inside(overlay, Path.Combine(overlay, Paths.Internal(item.Path).Replace('/', Path.DirectorySeparatorChar)));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!); await File.WriteAllBytesAsync(target, bytes);
    }
    var output = await PackageFiles.Copy(session.Official.SnapshotPath, Path.Combine(job, "result"));
    var keep = expected.Select(x => x.Path).ToHashSet(StringComparer.Ordinal);
    using (var writer = new NativePck(output.SnapshotPath))
    {
        var removed = writer.PathsInArchive.Where(x => !keep.Contains(x)).ToList();
        if (removed.Count > 0)
        {
            var rebuiltFolder = Path.Combine(job, "rebuilt"); Directory.CreateDirectory(rebuiltFolder);
            var rebuilt = Path.Combine(rebuiltFolder, Path.GetFileName(output.SnapshotPath));
            writer.RemoveAndRebuild(removed, rebuilt);
            output.SnapshotPath = rebuilt;
        }
    }
    using (var writer = new NativePck(output.SnapshotPath)) writer.Add(output.SnapshotPath, overlay);
    var beforeValidation = await PackageFiles.Fingerprint(output.SnapshotPath);
    Package actual;
    using (var verify = new NativePck(output.SnapshotPath))
        actual = new() { Format = verify.Format, Entries = verify.Manifest(), Parts = beforeValidation, SnapshotPath = output.SnapshotPath };
    if (!(await PackageFiles.Fingerprint(output.SnapshotPath)).SequenceEqual(beforeValidation)) throw new InvalidDataException("A validação alterou o resultado.");
    MergePlanner.Validate(expected, actual);
    return new() { Success = true, Package = actual, Output = output.SnapshotPath };
}
