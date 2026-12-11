using System.Text;
using PckMerge.Core;

namespace PckMerge.Infrastructure;

public sealed class ReferenceState
{
    public int Version { get; set; } = 1;
    public string Target { get; set; } = "";
    public int? Draft { get; set; }
    public int? Active { get; set; }
}
public sealed class ReferencePair
{
    public Package Original { get; set; } = new();
    public Package Personalized { get; set; } = new();
    public Package? BaseSource { get; set; }
    public Package? CustomSource { get; set; }
    public string Commit { get; set; } = "";
    public string? ManifestHash { get; set; }
}
public sealed class PendingReferenceInstall
{
    public Session Before { get; set; } = new();
    public string Target { get; set; } = "";
    public string Backup { get; set; } = "";
    public List<Part> TargetBefore { get; set; } = [];
    public List<Part> Result { get; set; } = [];
    public string Personalized { get; set; } = "";
    public string ManifestHash { get; set; } = "";
}

// One logical reference per installed PCK. Two reusable slots make publication atomic
// without an ever-growing history; the selected slot is published in reference.json.
public sealed class RollingReferences(MergeService engine, string? referencesRoot = null)
{
    public static string DefaultRoot => Environment.GetEnvironmentVariable("PCKMERGE_REFERENCES_ROOT") is { Length: > 0 } custom
        ? Path.GetFullPath(custom) : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PckMerge", "references");
    readonly string root = Path.GetFullPath(referencesRoot ?? DefaultRoot);
    public string Profile(string target) => Path.Combine(root, Data.Hash(Encoding.UTF8.GetBytes(Path.GetFullPath(target).ToUpperInvariant()))[..16]);
    static string StateFile(string profile) => Path.Combine(profile, "reference.json");
    static string Draft(string profile, int slot) => Path.Combine(profile, "draft" + slot);
    static string Reference(string profile, int slot) => Path.Combine(profile, "ref" + slot);
    static FileStream Lock(string profile)
    {
        Directory.CreateDirectory(profile);
        try { return new(Path.Combine(profile, "operation.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException ex) { throw new IOException("Este PCK já está sendo processado em outra janela. Aguarde a conclusão.", ex); }
    }
    static ReferenceState State(string profile, string target)
    {
        var state = File.Exists(StateFile(profile)) ? Data.Load<ReferenceState>(StateFile(profile)) : new() { Target = Path.GetFullPath(target) };
        if (state.Version != 1 || !string.Equals(state.Target, Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase) ||
            state.Draft is < 0 or > 1 || state.Active is < 0 or > 1)
            throw new InvalidDataException("Referência inválida para este PCK.");
        return state;
    }
    static void ResetOwned(string profile, string directory)
    {
        directory = Paths.Inside(profile, directory);
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
        Directory.CreateDirectory(directory);
    }
    static async Task<ReferencePair?> Pair(string profile, ReferenceState state, CancellationToken ct)
    {
        if (state.Active is not int slot) return null;
        var pair = Data.Load<ReferencePair>(Path.Combine(Reference(profile, slot), "pair.json"));
        Paths.Inside(Reference(profile, slot), pair.Original.SnapshotPath);
        Paths.Inside(Reference(profile, slot), pair.Personalized.SnapshotPath);
        await PackageFiles.Verify(pair.Original, ct); await PackageFiles.Verify(pair.Personalized, ct);
        return pair;
    }
    public async Task<InputPaths?> Inputs(string target, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(target)) return null;
        var profile = Profile(target); using var locked = Lock(profile);
        var state = State(profile, target); await Recover(profile, state, ct);
        var pair = await Pair(profile, state, ct);
        return pair is null ? null : new(pair.Original.SnapshotPath, pair.Personalized.SnapshotPath, state.Target);
    }
    public static InputPaths VisibleInputs(Session session) => new(
        session.BaseSource?.OriginalPath ?? session.Base.OriginalPath,
        session.CustomSource?.OriginalPath ?? session.Custom.OriginalPath, session.Official.OriginalPath);

    public async Task<InputPaths?> SelectedInputs(string target, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(target)) return null;
        var profile = Profile(target); using var locked = Lock(profile);
        var state = State(profile, target); await Recover(profile, state, ct);
        var pair = await Pair(profile, state, ct);
        if (pair is null) return null;
        var sources = Sources(profile, state, pair);
        return new(sources.Base!.OriginalPath, sources.Custom!.OriginalPath, state.Target);
    }
    (Package? Base, Package? Custom) Sources(string profile, ReferenceState state, ReferencePair? pair, Session? session = null)
    {
        var baseline = session?.BaseSource ?? pair?.BaseSource;
        var custom = session?.CustomSource ?? pair?.CustomSource;
        void Consider(Session candidate)
        {
            if (!SamePath(candidate.Official.OriginalPath, state.Target)) return;
            bool External(Package package) => !string.IsNullOrWhiteSpace(package.OriginalPath) &&
                !Managed(root, package.OriginalPath) && !Managed(MergeService.DefaultRoot, package.OriginalPath);
            if (baseline is null && External(candidate.BaseSource ?? candidate.Base)) baseline = Source(candidate.BaseSource ?? candidate.Base);
            if (custom is null && External(candidate.CustomSource ?? candidate.Custom)) custom = Source(candidate.CustomSource ?? candidate.Custom);
        }
        if (session is not null) Consider(session);
        if (baseline is null || custom is null)
        {
            // Recover paths hidden by the previous UI from metadata only; never open a real PCK here.
            var files = new[] { Path.Combine(Draft(profile, 0), "session.json"), Path.Combine(Draft(profile, 1), "session.json") };
            foreach (var file in files.Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc))
            {
                try { Consider(Data.Load<Session>(file)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { continue; }
                if (baseline is not null && custom is not null) break;
            }
        }
        // Very old metadata may no longer contain the source paths. These stable logical paths
        // still resolve to the verified saved copies, even after the game's updater replaces the target.
        if (pair is not null)
        {
            baseline ??= new() { OriginalPath = state.Target + ".bkp", Parts = pair.Original.Parts };
            custom ??= new() { OriginalPath = state.Target, Parts = pair.Personalized.Parts };
        }
        if (baseline is not null)
        {
            var normalized = PreferencesStore.NormalizeBackup(new(baseline.OriginalPath, "", state.Target));
            if (!SamePath(normalized.Base, baseline.OriginalPath))
                baseline = new() { OriginalPath = normalized.Base, Parts = pair?.Original.Parts ?? baseline.Parts };
        }
        return (baseline, custom);
    }
    static Package Source(Package package) => new() { OriginalPath = package.OriginalPath, Parts = package.Parts };
    async Task<bool> UseReference(string requested, Package? source, string profile, string target, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(requested) || Managed(profile, requested)) return true;
        if (source is null || !SamePath(requested, source.OriginalPath)) return false;
        if (SamePath(requested, target) || !File.Exists(requested)) return true;
        return Same(await PackageFiles.Fingerprint(requested, ct), source.Parts);
    }
    public async Task<Session?> Resume(string target, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(target)) return null;
        var profile = Profile(target); using var locked = Lock(profile);
        var state = State(profile, target); await Recover(profile, state, ct);
        if (state.Active is null && state.Draft is null) await Migrate(profile, state, ct);
        if (state.Draft is not int slot) return null;
        var path = Path.Combine(Draft(profile, slot), "session.json");
        if (!File.Exists(path)) return null;
        var session = MergeService.Load(path);
        var sources = Sources(profile, state, await Pair(profile, state, ct), session);
        session.BaseSource = sources.Base; session.CustomSource = sources.Custom;
        foreach (var package in new[] { session.Base, session.Custom, session.Official }) await PackageFiles.Verify(package, ct);
        if (!File.Exists(state.Target)) return null;
        var current = await PackageFiles.Fingerprint(state.Target, ct);
        var expected = session.ResultPath == state.Target && session.ResultParts.Count > 0 ? session.ResultParts : session.Official.Parts;
        return Same(current, expected) ? session : null;
    }
    public async Task<Session> Analyze(string baseline, string custom, string target, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        target = Path.GetFullPath(target);
        var profile = Profile(target); using var locked = Lock(profile);
        var state = State(profile, target); await Recover(profile, state, ct);
        if (state.Active is null && state.Draft is null) await Migrate(profile, state, ct);
        var pair = await Pair(profile, state, ct);
        var sources = Sources(profile, state, pair);
        var current = await PackageFiles.Fingerprint(target, ct);
        var alreadyInstalled = pair is not null && Same(current, pair.Personalized.Parts);
        var baseReference = false; var customReference = false;
        if (pair is not null)
        {
            baseReference = await UseReference(baseline, sources.Base, profile, target, ct);
            customReference = await UseReference(custom, sources.Custom, profile, target, ct) || alreadyInstalled && SamePath(custom, target);
            if (baseReference) baseline = pair.Original.SnapshotPath;
            if (customReference) custom = pair.Personalized.SnapshotPath;
        }
        var slot = state.Draft == 0 ? 1 : 0;
        var folder = Draft(profile, slot);
        foreach (var source in new[] { baseline, custom, target })
            if (Managed(folder, source)) throw new IOException("O caminho selecionado está na área temporária que será renovada. Selecione um arquivo externo ou use a referência ativa.");
        ResetOwned(profile, folder);
        Data.Save(StateFile(profile), state);
        var officialSource = alreadyInstalled ? pair!.Original.SnapshotPath : target;
        var session = await engine.Analyze(baseline, custom, officialSource, progress, ct, workspace: folder);
        session.BaseSource = baseReference ? sources.Base : Source(session.Base);
        session.CustomSource = customReference ? sources.Custom : Source(session.Custom);
        session.ReferenceRoot = profile; session.Official.OriginalPath = target;
        if (alreadyInstalled)
        {
            session.ResultPath = target; session.ResultParts = current;
            session.InstalledManifestHash = pair!.ManifestHash; session.PersonalizedSnapshotPath = pair.Personalized.SnapshotPath;
            session.PristineBackupPath = target + ".bkp";
            await PublishBackup(pair!.Original, session.PristineBackupPath, ct);
        }
        MergeService.Save(session);
        state.Draft = slot; Data.Save(StateFile(profile), state);
        return session;
    }
    public async Task<string> Apply(Session session, CancellationToken ct = default)
    {
        var target = Path.GetFullPath(session.Official.OriginalPath);
        var profile = Profile(target); using var locked = Lock(profile);
        var state = State(profile, target); await Recover(profile, state, ct);
        if (!SamePath(session.ReferenceRoot ?? "", profile)) await Adopt(profile, state, session, ct);
        if (state.Draft is not int activeDraft || !SamePath(session.Directory, Draft(profile, activeDraft)))
            throw new IOException("A comparação ativa mudou em outra janela. Compare novamente antes de atualizar.");
        var disk = Data.Load<Session>(Path.Combine(session.Directory, "session.json"));
        if (disk.Id != session.Id) throw new IOException("Esta comparação foi substituída. Compare novamente.");
        // Recovery may have completed a previous application. Preserve current UI decisions but refresh commit metadata.
        session.ResultPath = disk.ResultPath; session.ResultParts = disk.ResultParts;
        session.BackupPath = disk.BackupPath; session.PristineBackupPath = disk.PristineBackupPath;
        session.PersonalizedSnapshotPath = disk.PersonalizedSnapshotPath; session.InstalledManifestHash = disk.InstalledManifestHash;
        try
        {
            await engine.SaveInPlace(session, ct);
            if (File.Exists(Path.Combine(profile, "pending.json"))) await Promote(profile, state, session, ct: CancellationToken.None);
            else
            {
                // Idempotent click after a completed installation: keep the same reference and backup.
                var active = await Pair(profile, state, ct);
                if (active is null) await Promote(profile, state, session, ct: ct);
                else TrimDraft(session);
            }
            return target;
        }
        catch
        {
            MergeService.CleanTemporaryData(session);
            // A recorded transaction is recovered before the next operation. Never discard its recovery data.
            throw;
        }
    }
    static bool SamePath(string a, string b) => a.Length > 0 && b.Length > 0 && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
    static bool Managed(string profile, string path) => !string.IsNullOrWhiteSpace(path) && Path.GetFullPath(path).StartsWith(Path.GetFullPath(profile).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    static bool Same(IReadOnlyList<Part> a, IReadOnlyList<Part> b) => a.Count == b.Count && a.Select(x => (x.Size, x.Sha256)).SequenceEqual(b.Select(x => (x.Size, x.Sha256)));

    public static void RecordInstall(Session session, string backup, List<Part> before, List<Part> result, string personalized, string manifestHash)
    {
        var profile = session.ReferenceRoot!;
        Paths.Inside(profile, session.Directory);
        Data.Save(Path.Combine(profile, "pending.json"), new PendingReferenceInstall
        {
            Before = Data.Load<Session>(Path.Combine(session.Directory, "session.json")), Target = session.Official.OriginalPath,
            Backup = backup, TargetBefore = before, Result = result, Personalized = personalized, ManifestHash = manifestHash
        });
    }
    async Task Recover(string profile, ReferenceState state, CancellationToken ct)
    {
        var file = Path.Combine(profile, "pending.json");
        if (!File.Exists(file)) return;
        var pending = Data.Load<PendingReferenceInstall>(file);
        if (!SamePath(pending.Target, state.Target)) throw new InvalidDataException("Transação pertence a outro PCK.");
        Paths.Inside(profile, pending.Before.Directory); Paths.Inside(profile, pending.Personalized);
        var current = await PackageFiles.Fingerprint(state.Target, ct);
        var recorded = Data.Load<Session>(Path.Combine(pending.Before.Directory, "session.json"));
        var savedCommit = recorded.State == "Validada e instalada" && recorded.InstalledManifestHash == pending.ManifestHash;
        if ((savedCommit || !Same(current, pending.TargetBefore)) && File.Exists(pending.Backup) && Same(await PackageFiles.Fingerprint(pending.Backup, ct), pending.TargetBefore))
        {
            // The atomic replacement happened. Finish publication using independently validated saved bytes,
            // even if a later game patch has already overwritten the installed path.
            if (!Same(await PackageFiles.Fingerprint(pending.Personalized, ct), pending.Result)) throw new IOException("O resultado de recuperação foi alterado.");
            var restored = pending.Before;
            restored.ResultPath = state.Target; restored.ResultParts = pending.Result; restored.BackupPath = pending.Backup;
            restored.PristineBackupPath ??= pending.Backup; restored.PersonalizedSnapshotPath = pending.Personalized;
            restored.InstalledManifestHash = pending.ManifestHash; restored.State = "Validada e instalada";
            MergeService.Save(restored);
            await Promote(profile, state, restored, ct);
        }
        else
        {
            // No replacement was committed (or SaveInPlace restored the original). Keep the previous active reference.
            pending.Before.State = Same(current, pending.TargetBefore) ? "Atualização interrompida; referência preservada" : "Destino alterado; compare novamente";
            MergeService.Save(pending.Before); File.Delete(file);
        }
    }
    async Task Promote(string profile, ReferenceState state, Session session, CancellationToken ct)
    {
        if (session.PersonalizedSnapshotPath is null) throw new InvalidDataException("Resultado personalizado não está disponível para a referência.");
        var commit = session.BackupPath ?? session.InstalledManifestHash ?? session.Id;
        var active = await Pair(profile, state, ct);
        ReferencePair pair;
        if (active is not null && active.Commit == commit) pair = active;
        else
        {
            var slot = state.Active == 0 ? 1 : 0;
            var destination = Reference(profile, slot);
            ResetOwned(profile, destination);
            var clean = await PackageFiles.Copy(session.Official.SnapshotPath, Path.Combine(destination, "base"), ct);
            var personalized = await PackageFiles.Copy(session.PersonalizedSnapshotPath, Path.Combine(destination, "custom"), ct);
            if (!Same(clean.Parts, session.Official.Parts) || !Same(personalized.Parts, session.ResultParts)) throw new IOException("A referência preparada não passou na conferência.");
            clean.Entries = session.Official.Entries; clean.Format = session.Official.Format;
            personalized.Entries = MergePlanner.Expected(session); personalized.Format = session.Official.Format;
            var sources = Sources(profile, state, active, session);
            pair = new() { Original = clean, Personalized = personalized, BaseSource = sources.Base, CustomSource = sources.Custom,
                Commit = commit, ManifestHash = session.InstalledManifestHash };
            Data.Save(Path.Combine(destination, "pair.json"), pair);
            // Publish only complete verified data. The old slot remains available until this atomic metadata update.
            state.Active = slot; Data.Save(StateFile(profile), state);
        }
        await PublishBackup(pair.Original, state.Target + ".bkp", ct);
        var temporaryBackup = session.BackupPath;
        session.BackupPath = session.PristineBackupPath = state.Target + ".bkp";
        session.PersonalizedSnapshotPath = pair.Personalized.SnapshotPath;
        MergeService.Save(session);
        Data.Save(Path.Combine(session.Directory, "next-cycle.json"), new NextCycle(pair.Original.SnapshotPath, pair.Personalized.SnapshotPath, session.Id));
        var pendingFile = Path.Combine(profile, "pending.json");
        var ownedBackup = File.Exists(pendingFile) ? Data.Load<PendingReferenceInstall>(pendingFile).Backup : null;
        if (File.Exists(pendingFile)) File.Delete(pendingFile);
        if (temporaryBackup is not null && SamePath(temporaryBackup, ownedBackup ?? "") && !SamePath(temporaryBackup, state.Target + ".bkp") &&
            Path.GetDirectoryName(temporaryBackup) == Path.GetDirectoryName(state.Target) &&
            (temporaryBackup.EndsWith(".pck.bkp", StringComparison.OrdinalIgnoreCase) ||
             Path.GetFileName(temporaryBackup).StartsWith("." + Path.GetFileName(state.Target) + ".", StringComparison.OrdinalIgnoreCase) && temporaryBackup.EndsWith(".rollback.pck", StringComparison.OrdinalIgnoreCase)))
        {
            try { File.Delete(temporaryBackup); } catch (IOException ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }
        TrimDraft(session);
    }
    static void TrimDraft(Session session)
    {
        MergeService.CleanTemporaryData(session);
        foreach (var name in new[] { "results", "messages" })
        {
            var folder = Paths.Inside(session.Directory, Path.Combine(session.Directory, name));
            if (session.PersonalizedSnapshotPath is not null && Managed(folder, session.PersonalizedSnapshotPath)) continue;
            try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Debug.WriteLine(ex); }
        }
    }
    static async Task PublishBackup(Package clean, string destination, CancellationToken ct)
    {
        if (clean.Parts.Count != 1) throw new IOException("Backup fixo suporta somente PCK de parte única.");
        if (File.Exists(destination) && await Data.HashFile(destination, ct) == clean.Parts[0].Sha256) return;
        var staged = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var input = new FileStream(clean.SnapshotPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true))
            await using (var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            { await input.CopyToAsync(output, ct); output.Flush(true); }
            if (await Data.HashFile(staged, ct) != clean.Parts[0].Sha256) throw new IOException("Backup fixo diverge da referência limpa.");
            ct.ThrowIfCancellationRequested();
            if (File.Exists(destination)) File.Replace(staged, destination, null); else File.Move(staged, destination);
        }
        finally { if (File.Exists(staged)) File.Delete(staged); }
    }
    async Task Adopt(string profile, ReferenceState state, Session session, CancellationToken ct)
    {
        var folder = Draft(profile, state.Draft == 0 ? 1 : 0);
        if (new[] { session.Base.SnapshotPath, session.Custom.SnapshotPath, session.Official.SnapshotPath }.Any(x => Managed(folder, x)))
            throw new IOException("Não é possível renovar uma área temporária que contém os arquivos selecionados.");
        ResetOwned(profile, folder);
        foreach (var (name, package) in new[] { ("base", session.Base), ("custom", session.Custom), ("official", session.Official) })
        {
            var copy = await PackageFiles.Copy(package.SnapshotPath, Path.Combine(folder, "inputs", name), ct);
            if (!Same(copy.Parts, package.Parts)) throw new IOException("O registro antigo diverge dos backups.");
            package.SnapshotPath = copy.SnapshotPath; package.Parts = copy.Parts;
        }
        foreach (var item in session.Items.Where(x => x.ImportedPath is not null))
        {
            var imports = Path.Combine(folder, "imports"); Directory.CreateDirectory(imports);
            var copy = Path.Combine(imports, Guid.NewGuid().ToString("N") + ".bin");
            File.Copy(item.ImportedPath!, copy); item.ImportedPath = copy;
        }
        if (session.PersonalizedSnapshotPath is not null && File.Exists(session.PersonalizedSnapshotPath))
            session.PersonalizedSnapshotPath = (await PackageFiles.Copy(session.PersonalizedSnapshotPath, Path.Combine(folder, "results", "migrated"), ct)).SnapshotPath;
        session.Directory = folder; session.ReferenceRoot = profile;
        MergeService.Save(session); state.Draft = folder.EndsWith('0') ? 0 : 1; Data.Save(StateFile(profile), state);
    }
    async Task Migrate(string profile, ReferenceState state, CancellationToken ct)
    {
        if (!Directory.Exists(MergeService.DefaultRoot)) return;
        foreach (var file in Directory.EnumerateDirectories(MergeService.DefaultRoot).Select(x => Path.Combine(x, "session.json"))
            .Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc))
        {
            Session legacy;
            try { legacy = MergeService.Load(file); }
            catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or InvalidDataException) { continue; }
            if (!SamePath(legacy.Official.OriginalPath, state.Target) || legacy.State != "Validada e instalada" || legacy.PersonalizedSnapshotPath is null || !File.Exists(legacy.PersonalizedSnapshotPath)) continue;
            await PackageFiles.Verify(legacy.Official, ct);
            if (!Same(await PackageFiles.Fingerprint(legacy.PersonalizedSnapshotPath, ct), legacy.ResultParts)) continue;
            await Adopt(profile, state, legacy, ct);
            await Promote(profile, state, legacy, ct); return;
        }
    }
}
