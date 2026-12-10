using System.Runtime.InteropServices;
using System.Text;
using PckMerge.Core;
using PckMerge.Infrastructure;

var passed = 0;
void Check(bool value, string test)
{
    if (!value) throw new Exception("FAIL " + test);
    Console.WriteLine("PASS " + test); ++passed;
}
async Task Throws(Func<Task> action, string name)
{
    try { await action(); } catch (Exception ex) when (ex is not OutOfMemoryException) { Check(true, name); return; }
    throw new Exception("FAIL expected exception: " + name);
}
Entry E(string text, string path = "a.cfg") => new(path, Encoding.UTF8.GetByteCount(text), Data.Hash(Encoding.UTF8.GetBytes(text)));
Package P(Entry? entry) => new() { Entries = entry is null ? [] : [entry] };

// Exhaustive absence/content combinations; zero length is distinct from absence.
Entry?[] values = [null, E(""), E("base"), E("mine"), E("new")];
foreach (var b in values)
foreach (var c in values)
foreach (var n in values)
{
    var rows = MergePlanner.Compare(P(b), P(c), P(n));
    if (b is null && c is null && n is null) { Check(rows.Count == 0, "empty union"); continue; }
    var expected = c == b ? Choice.Official : n == b ? Choice.Custom : c == n ? Choice.Official : Choice.Pending;
    Check(rows.Single().Choice == expected, $"three-way [{b?.Size},{c?.Size},{n?.Size}] {expected}");
}
foreach (var path in new[] { "../escape", "/absolute", "C:/file", "a//b", "CON.txt", "a:b", "a/../b", "a./b", "a /b" })
    await Throws(() => Task.FromResult(Paths.Internal(path)), "reject unsafe path " + path);
Check(Paths.Internal("root\\configs\\ui.xml") == "root/configs/ui.xml", "normalize separators");
await Throws(() => Task.FromResult(MergePlanner.Catalog(new() { Entries = [E("x", "a.cfg"), E("y", "A.cfg")] })), "case collision");
var collision = new Session { Official = new() { Entries = [E("a", "a"), E("b", "a/b")] } };
collision.Items = MergePlanner.Compare(collision.Base, collision.Custom, collision.Official);
await Throws(() => Task.FromResult(MergePlanner.Expected(collision)), "file-directory collision");
var corruptPlan = new Session { Official = P(E("new")) };
await Throws(() => Task.FromResult(MergePlanner.Expected(corruptPlan)), "missing plan row cannot silently delete a file");

var root = Path.Combine(Path.GetFullPath(args.FirstOrDefault() ?? "artifacts/tests"), Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(root);
Console.WriteLine("Evidence: " + root);
NativeLibrary.SetDllImportResolver(typeof(FixtureNative).Assembly, (name, _, _) => name == "pckdll_x64.dll" ? NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, name)) : 0);
var original = new Dictionary<string, byte[]>
{
    ["unchanged.cfg"] = B("same"), ["mine.cfg"] = B("mine-old"), ["game.cfg"] = B("game-old"),
    ["conflict.xml"] = B("<v>base</v>"), ["delete.mine"] = B("remove-mine"), ["delete.game"] = B("remove-game"),
    ["delete.conflict"] = B("base"), ["both.deleted"] = B("base"), ["identical.cfg"] = B("old"),
    ["empty.txt"] = [], ["binary.bin"] = [0, 255, 1, 128, 0]
};
var mine = new Dictionary<string, byte[]>(original)
{
    ["mine.cfg"] = B("minha tradução em português"), ["conflict.xml"] = B("<v>custom</v>"),
    ["identical.cfg"] = B("identical change"), ["added.mine"] = B("mine"), ["addition.conflict"] = B("my addition"),
    ["nested/custom.txt"] = B("nested personalization")
};
mine.Remove("delete.mine"); mine.Remove("both.deleted"); mine.Remove("delete.conflict");
var updated = new Dictionary<string, byte[]>(original)
{
    ["game.cfg"] = B("game-new"), ["conflict.xml"] = B("<v>official</v>"), ["delete.conflict"] = B("updated"),
    ["identical.cfg"] = B("identical change"), ["added.game"] = B("official addition"), ["addition.conflict"] = B("game addition")
};
updated.Remove("delete.game"); updated.Remove("both.deleted");
var baseline = Create("base", original); var custom = Create("custom", mine); var official = Create("official", updated);
var inputs = new[] { baseline, custom, official };
var before = new List<string>(); foreach (var path in inputs) before.Add(await Data.HashFile(path));
var service = new MergeService(new WorkerClient(Path.Combine(AppContext.BaseDirectory, "worker", "PckMerge.Worker.exe")));
var session = await service.Analyze(baseline, custom, official, sessionsRoot: Path.Combine(root, "sessions"));
Check(session.Pending == 3, "three conflicting paths");
Check(session.Items.Single(x => x.Path.EndsWith("delete.mine")).Choice == Choice.Custom, "custom deletion");
Check(session.Items.Single(x => x.Path.EndsWith("delete.game")).Choice == Choice.Official, "official deletion");
Check(session.Items.Single(x => x.Path.EndsWith("empty.txt")).Official!.Sha256 == Data.Hash([]), "empty file hash");
await Throws(() => service.Generate(session, Path.Combine(root, "pending")), "pending conflicts block generation");
var conflict = session.Items.Single(x => x.Path.EndsWith("conflict.xml"));
var imported = Path.Combine(root, "fixed.xml"); await File.WriteAllTextAsync(imported, "<v>resolvido</v>");
await MergeService.Import(session, conflict, imported);
await File.WriteAllTextAsync(imported, "changed after import");
session.Items.Single(x => x.Path.EndsWith("delete.conflict")).Choice = Choice.Official;
session.Items.Single(x => x.Path.EndsWith("addition.conflict")).Choice = Choice.Custom;
MergeService.Save(session);
session = MergeService.Load(Path.Combine(session.Directory, "session.json"));
Check(session.Pending == 0 && session.Items.Single(x => x.Path == conflict.Path).Choice == Choice.Imported, "decisions survive reload");
var preview = await service.ReadVersion(session, session.Base, conflict.Path);
Check(preview is not null && await File.ReadAllTextAsync(preview) == "<v>base</v>", "export original bytes");
var occupied = Path.Combine(root, "occupied"); Directory.CreateDirectory(occupied); await File.WriteAllTextAsync(Path.Combine(occupied, "keep.txt"), "keep");
await Throws(() => service.Generate(session, occupied), "existing output is never overwritten");
var result = await service.Generate(session, Path.Combine(root, "export"));
Check(File.Exists(result) && session.State == "Validada e exportada", "native merge validated and exported");
var next = Data.Load<NextCycle>(Path.Combine(session.Directory, "next-cycle.json"));
Check(next.Baseline == session.Official.SnapshotPath && next.Custom == result, "next baseline is pristine official");
for (var i = 0; i < inputs.Length; ++i) Check(await Data.HashFile(inputs[i]) == before[i], "source SHA256 unchanged " + i);
Check(await File.ReadAllTextAsync(Path.Combine(occupied, "keep.txt")) == "keep", "existing destination preserved");
await File.AppendAllTextAsync(session.Custom.SnapshotPath, "tamper");
await Throws(() => service.Generate(session, Path.Combine(root, "tampered")), "changed backup blocks generation");

var repairFolder = Path.Combine(root, "repair"); Directory.CreateDirectory(repairFolder);
var repair = Path.Combine(repairFolder, "repair.pck"); File.Copy(baseline, repair); await File.AppendAllTextAsync(repair, "unexpected suffix");
for (var i = 0; i < 5; ++i) await File.WriteAllBytesAsync(Path.ChangeExtension(repair, null) + ".pkx" + (i == 0 ? "" : i.ToString()), [42]);
var repairBefore = await PackageFiles.Fingerprint(repair);
await Throws(() => service.Analyze(repair, custom, official, sessionsRoot: Path.Combine(root, "repair-sessions")), "native repair is detected on working copy");
Check((await PackageFiles.Fingerprint(repair)).SequenceEqual(repairBefore), "repair never modifies source or companions");
var corrupt = Path.Combine(root, "corrupt.pck"); await File.WriteAllBytesAsync(corrupt, new byte[8]);
var corruptHash = await Data.HashFile(corrupt);
await Throws(() => service.Analyze(corrupt, custom, official, sessionsRoot: Path.Combine(root, "corrupt-sessions")), "corrupt input fails in isolated worker");
Check(await Data.HashFile(corrupt) == corruptHash, "corrupt source remains intact");
using var canceled = new CancellationTokenSource(); canceled.Cancel();
await Throws(() => service.Analyze(baseline, custom, official, cancellation: canceled.Token, sessionsRoot: Path.Combine(root, "canceled")), "cancellation preserves originals");
Check(await Data.HashFile(baseline) == before[0], "source unchanged after cancellation");
var showcase = await service.Analyze(baseline, custom, official, sessionsRoot: Path.Combine(root, "ui"));
Check(showcase.Pending == 3, "clean session available for UI regression");
// In-place installation uses an isolated synthetic destination, never real game files.
var installCopy = await PackageFiles.Copy(official, Path.Combine(root, "install"));
var installTarget = installCopy.SnapshotPath;
var originalInstallHash = await Data.HashFile(installTarget);
var install = await service.Analyze(baseline, custom, installTarget, sessionsRoot: Path.Combine(root, "install-sessions"));
foreach (var item in install.Items.Where(x => x.Choice == Choice.Pending)) item.Choice = Choice.Custom;
var installExpected = MergePlanner.Expected(install);
var installed = await service.SaveInPlace(install);
Check(installed == installTarget && install.State == "Validada e instalada", "merge replaces the selected new original in place");
Check(install.BackupPath is not null && install.BackupPath.EndsWith(".pck.bkp")
    && Path.GetDirectoryName(install.BackupPath) == Path.GetDirectoryName(installTarget), "dated PCK backup is beside the original");
Check(await Data.HashFile(install.BackupPath!) == originalInstallHash, "backup contains the exact original bytes");
Check(await Data.HashFile(installTarget) != originalInstallHash, "installed package contains merged data");
Check(new[] { "work", "preview", "generation" }.All(name => !Directory.Exists(Path.Combine(install.Directory, name))),
    "successful installation removes disposable working data");
Check(File.Exists(install.Official.SnapshotPath) && await Data.HashFile(install.Official.SnapshotPath) == originalInstallHash,
    "clean session snapshots remain available for recovery");
var installedCatalog = await service.Analyze(baseline, custom, installTarget, sessionsRoot: Path.Combine(root, "installed-catalog"));
MergePlanner.Validate(installExpected, installedCatalog.Official);
Check(true, "installed package matches every expected path and content hash");
var installCycle = Data.Load<NextCycle>(Path.Combine(install.Directory, "next-cycle.json"));
Check(installCycle.Baseline == install.BackupPath && installCycle.Custom == install.PersonalizedSnapshotPath && File.Exists(installCycle.Custom),
    "next cycle uses pristine backup and an independent personalized snapshot");
Check(await Data.HashFile(installCycle.Custom) == await Data.HashFile(installTarget), "retained personalization matches installed package");
var backupCycle = await service.Analyze(installCycle.Baseline, installCycle.Custom, official,
    sessionsRoot: Path.Combine(root, "backup-cycle"));
MergePlanner.Validate(install.Official.Entries, backupCycle.Base);
Check(backupCycle.Base.SnapshotPath.EndsWith(".pck"), "PCK backup is accepted and staged as a PCK for the native engine");

install = MergeService.Load(Path.Combine(install.Directory, "session.json"));
var firstBackup = install.PristineBackupPath!;
var installedHash = await Data.HashFile(installTarget);
var backupCount = Directory.GetFiles(Path.GetDirectoryName(installTarget)!, "*.pck.bkp").Length;
Check(await service.SaveInPlace(install) == installTarget && Directory.GetFiles(Path.GetDirectoryName(installTarget)!, "*.pck.bkp").Length == backupCount,
    "repeating an already-applied save does not create redundant backups");
install.Items.Single(x => x.Path.EndsWith("/mine.cfg", StringComparison.Ordinal)).Choice = Choice.Official;
await service.SaveInPlace(install);
Check(install.BackupPath != firstBackup && await Data.HashFile(install.BackupPath!) == installedHash,
    "saving changed decisions creates a separate backup of the previous installed version");
Check(install.PristineBackupPath == firstBackup && await Data.HashFile(firstBackup) == originalInstallHash,
    "later saves never replace the pristine baseline with a customized package");
Check(Data.Load<NextCycle>(Path.Combine(install.Directory, "next-cycle.json")).Baseline == firstBackup,
    "managed cycle still references the first clean backup");

var currentBytes = await File.ReadAllBytesAsync(installTarget);
await File.AppendAllTextAsync(installTarget, "external updater");
var changedTargetHash = await Data.HashFile(installTarget);
var beforeRejectedBackups = Directory.GetFiles(Path.GetDirectoryName(installTarget)!, "*.pck.bkp").Length;
await Throws(() => service.SaveInPlace(install), "external changes to destination block in-place saving");
Check(await Data.HashFile(installTarget) == changedTargetHash
    && Directory.GetFiles(Path.GetDirectoryName(installTarget)!, "*.pck.bkp").Length == beforeRejectedBackups,
    "rejected installation preserves externally changed destination and old backups");
await File.WriteAllBytesAsync(installTarget, currentBytes);
var changedDecision = install.Items.Single(x => x.Path.EndsWith("/mine.cfg", StringComparison.Ordinal));
changedDecision.Choice = Choice.Custom;
File.SetAttributes(installTarget, File.GetAttributes(installTarget) | FileAttributes.ReadOnly);
try { await Throws(() => service.SaveInPlace(install), "read-only destination rejects replacement safely"); }
finally { File.SetAttributes(installTarget, File.GetAttributes(installTarget) & ~FileAttributes.ReadOnly); }
Check(await Data.HashFile(installTarget) == Data.Hash(currentBytes), "read-only failure leaves previous result intact");
changedDecision.Choice = Choice.Official;
await service.SaveInPlace(install);
Check(install.State == "Validada e instalada", "returning to the installed plan clears an interrupted state without another backup");
using (var locked = new FileStream(installTarget, FileMode.Open, FileAccess.Read, FileShare.None))
    await Throws(() => service.SaveInPlace(install), "locked destination blocks in-place saving");
Check(await Data.HashFile(installTarget) == Data.Hash(currentBytes), "locked-file failure preserves the installed package");
using (var cancelInstall = new CancellationTokenSource())
{
    cancelInstall.Cancel();
    await Throws(() => service.SaveInPlace(install, cancelInstall.Token), "cancellation before commit prevents replacement");
}
Check(await Data.HashFile(installTarget) == Data.Hash(currentBytes), "canceled installation leaves destination unchanged");
var pristineBytes = await File.ReadAllBytesAsync(firstBackup);
await File.AppendAllTextAsync(firstBackup, "backup tampering");
await Throws(() => service.SaveInPlace(install), "modified pristine backup blocks another installation");
Check(await Data.HashFile(installTarget) == Data.Hash(currentBytes), "invalid backup never causes destination replacement");
await File.WriteAllBytesAsync(firstBackup, pristineBytes);
var retainedCycle = Data.Load<NextCycle>(Path.Combine(install.Directory, "next-cycle.json"));
var retainedHash = await Data.HashFile(retainedCycle.Custom);
File.Copy(official, installTarget, true); // Simulate a later game patch replacing the installed archive.
Check(await Data.HashFile(retainedCycle.Custom) == retainedHash && await Data.HashFile(retainedCycle.Baseline) == originalInstallHash,
    "game overwrite cannot erase the personalized snapshot or pristine baseline for next cycle");
var pendingCopy = await PackageFiles.Copy(official, Path.Combine(root, "pending-install"));
var pendingInstall = await service.Analyze(baseline, custom, pendingCopy.SnapshotPath,
    sessionsRoot: Path.Combine(root, "pending-install-sessions"));
await Throws(() => service.SaveInPlace(pendingInstall), "unresolved conflicts prevent in-place installation");
Check(!Directory.GetFiles(Path.GetDirectoryName(pendingCopy.SnapshotPath)!, "*.bkp").Any(), "blocked plan does not create a backup or mutate the target");
for (var i = 0; i < inputs.Length; i++) Check(await Data.HashFile(inputs[i]) == before[i], "in-place tests leave all unrelated source packages intact " + i);

var preferencesFile = Path.Combine(root, "preferences.json");
await File.WriteAllTextAsync(preferencesFile, "{\"dark\":true}");
var migrated = PreferencesStore.Load(preferencesFile, Path.Combine(root, "ui"));
Check(migrated.Dark && migrated.LastInputs == new InputPaths(baseline, custom, official), "legacy theme settings recover paths from last session");
migrated.LastInputs = new("C:\\Pacotes antigos\\original.pck", "D:\\Tradução\\personalizado.pck", "C:\\Jogo\\novo.pck");
PreferencesStore.Save(preferencesFile, migrated);
var restored = PreferencesStore.Load(preferencesFile);
Check(restored.Dark && restored.LastInputs == migrated.LastInputs, "three paths and theme survive preferences reload");
restored.Dark = false; PreferencesStore.Save(preferencesFile, restored);
Check(PreferencesStore.Load(preferencesFile).LastInputs == migrated.LastInputs, "theme changes preserve remembered paths");
restored.LastInputs = new("", "", ""); PreferencesStore.Save(preferencesFile, restored);
Check(PreferencesStore.Load(preferencesFile, Path.Combine(root, "ui")).LastInputs == restored.LastInputs, "explicitly cleared paths stay cleared");
Data.Save(Path.Combine(root, "result.json"), new { Passed = passed, Result = result, Session = showcase.Directory, ApplySession = pendingInstall.Directory });
Console.WriteLine($"RESULT PASS: {passed} assertions"); return 0;

byte[] B(string value) => Encoding.UTF8.GetBytes(value);
string Create(string name, Dictionary<string, byte[]> files)
{
    var folder = Path.Combine(root, name, "root"); Directory.CreateDirectory(folder);
    foreach (var (path, bytes) in files)
    {
        var target = Path.Combine(folder, path); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.WriteAllBytes(target, bytes);
    }
    var output = Path.Combine(root, name, "interface.pck");
    Check(FixtureNative.do_CreatePckFile(folder, output, 0, 6) == 0, "create synthetic fixture " + name);
    return output;
}
static class FixtureNative
{
    [DllImport("pckdll_x64.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    public static extern int do_CreatePckFile(string source, string output, int version, int level);
}
