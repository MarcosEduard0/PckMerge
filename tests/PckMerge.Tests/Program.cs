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
TextLineMergeTests.Run(Check);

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
// Continuous per-target reference: bounded work slots, fixed backup and automatic next-cycle inputs.
var rollingTarget = (await PackageFiles.Copy(official, Path.Combine(root, "continuous"))).SnapshotPath;
var rollingRoot = Path.Combine(root, "references");
var rolling = new RollingReferences(service, rollingRoot);
var cycle1 = await rolling.Analyze(baseline, custom, rollingTarget);
foreach (var item in cycle1.Items.Where(x => x.Choice == Choice.Pending)) item.Choice = Choice.Custom;
MergeService.Save(cycle1);
await rolling.Apply(cycle1);
var profile = rolling.Profile(rollingTarget);
var fixedBackup = rollingTarget + ".bkp";
Check(File.Exists(fixedBackup) && await Data.HashFile(fixedBackup) == before[2], "continuous reference uses a fixed pristine backup filename");
Check(Directory.GetFiles(Path.GetDirectoryName(rollingTarget)!, "*.pck.bkp").Length == 1, "continuous updates do not accumulate dated backups");
var inputs1 = (await rolling.Inputs(rollingTarget))!;
var selected1 = (await rolling.SelectedInputs(rollingTarget))!;
Check(selected1 == new InputPaths(baseline, custom, rollingTarget), "displayed paths stay at user-selected sources after first update");
Check(RollingReferences.VisibleInputs((await rolling.Resume(rollingTarget))!) == selected1, "reopening comparison preserves visible source paths");
Check(await Data.HashFile(inputs1.Custom) == await Data.HashFile(rollingTarget), "continuous reference retains personalized result independently");
Check((await rolling.Resume(rollingTarget)) is not null, "continuous comparison is resumed automatically");
var patch2 = new Dictionary<string, byte[]>(updated) { ["game.cfg"] = B("official patch two"), ["patch-two.data"] = B("new official content") };
var nextOfficial = Create("next-official", patch2);
File.Copy(nextOfficial, rollingTarget, true);
Check((await rolling.Resume(rollingTarget)) is null, "new game update does not display a stale comparison");
var cycle2 = await rolling.Analyze(inputs1.Base, inputs1.Custom, rollingTarget);
Check(cycle2.Pending == 0, "next cycle uses previous clean and personalized references automatically");
var expected2 = MergePlanner.Expected(cycle2);
await rolling.Apply(cycle2);
Check(await Data.HashFile(fixedBackup) == await Data.HashFile(nextOfficial), "fixed backup advances to new official version");
var inputs2 = (await rolling.Inputs(rollingTarget))!;
Check(await rolling.SelectedInputs(rollingTarget) == selected1, "rotating reference slots never change displayed source paths");
Check(await Data.HashFile(inputs2.Base) == await Data.HashFile(nextOfficial), "active original reference advances only after apply");
Check(await Data.HashFile(inputs2.Custom) == await Data.HashFile(rollingTarget), "active personalized reference advances after apply");
var catalog2 = await service.Analyze(baseline, custom, rollingTarget, sessionsRoot: Path.Combine(root, "continuous-check"));
MergePlanner.Validate(expected2, catalog2.Official);
Check(true, "second continuous result preserves both official update and personalizations");
var installed2 = await Data.HashFile(rollingTarget);
var sameCycle = await rolling.Analyze(selected1.Base, selected1.Custom, rollingTarget);
Check(RollingReferences.VisibleInputs(sameCycle) == selected1, "comparing again does not replace display paths with internal snapshots");
Check(sameCycle.Base.Parts[0].Sha256 == await Data.HashFile(nextOfficial), "stable displayed baseline still resolves to the newest clean reference");
Check(sameCycle.Custom.Parts[0].Sha256 == installed2, "stable displayed custom path resolves to last merged personalizations");
await rolling.Apply(sameCycle);
Check(await Data.HashFile(fixedBackup) == await Data.HashFile(nextOfficial) && await Data.HashFile(rollingTarget) == installed2,
    "repeating compare and apply on personalized package never replaces clean backup with personalized bytes");
var extraCorrection = Path.Combine(root, "new-personalization.cfg"); await File.WriteAllTextAsync(extraCorrection, "extra user change");
await MergeService.Import(sameCycle, sameCycle.Items.Single(x => x.Path.EndsWith("/mine.cfg")), extraCorrection);
await rolling.Apply(sameCycle);
Check(await Data.HashFile(rollingTarget) != installed2 && await Data.HashFile(fixedBackup) == await Data.HashFile(nextOfficial),
    "additional changes in same game version keep original clean reference");
Check(Directory.GetDirectories(profile).All(x => new[] { "draft0", "draft1", "ref0", "ref1" }.Contains(Path.GetFileName(x))),
    "continuous reference uses only bounded reusable slots");
var referenceHash = await Data.HashFile(Path.Combine(profile, "reference.json"));
using (var cancelReference = new CancellationTokenSource())
{
    cancelReference.Cancel();
    await Throws(() => rolling.Analyze(inputs2.Base, inputs2.Custom, rollingTarget, ct: cancelReference.Token), "canceled comparison does not advance reference");
}
await Throws(() => rolling.Analyze(Path.Combine(root, "missing.pck"), custom, rollingTarget), "failed comparison preserves active reference");
Check(await Data.HashFile(Path.Combine(profile, "reference.json")) == referenceHash, "failed and canceled comparisons preserve reference metadata");
var activeInputs = (await rolling.Inputs(rollingTarget))!;
var interrupted = await rolling.Analyze(activeInputs.Base, activeInputs.Custom, rollingTarget);
await MergeService.Import(interrupted, interrupted.Items.Single(x => x.Path.EndsWith("/mine.cfg")), imported);
await service.SaveInPlace(interrupted); // Simulate exit after file installation, before reference publication.
Check(interrupted.BackupPath!.EndsWith(".rollback.pck") && Directory.GetFiles(Path.GetDirectoryName(rollingTarget)!, "*.pck.bkp").Length == 1,
    "continuous installation never creates a dated backup even before reference publication");
Check(File.Exists(Path.Combine(profile, "pending.json")), "continuous install records a recovery transaction before replacement");
var reopened = new RollingReferences(service, rollingRoot);
Check(await reopened.Resume(rollingTarget) is not null && !File.Exists(Path.Combine(profile, "pending.json")), "restart completes verified interrupted reference publication");
var recoveredInputs = (await reopened.Inputs(rollingTarget))!;
Check(await Data.HashFile(recoveredInputs.Custom) == await Data.HashFile(rollingTarget), "recovered reference matches installed package");
var lockedCycle = await reopened.Analyze(recoveredInputs.Base, recoveredInputs.Custom, rollingTarget);
await MergeService.Import(lockedCycle, lockedCycle.Items.Single(x => x.Path.EndsWith("/mine.cfg")), extraCorrection);
var beforeFailedReference = await Data.HashFile(Path.Combine(profile, "reference.json"));
var beforeLockedTarget = await Data.HashFile(rollingTarget);
using (var held = new FileStream(rollingTarget, FileMode.Open, FileAccess.Read, FileShare.Read))
    await Throws(() => reopened.Apply(lockedCycle), "locked destination cannot advance continuous reference");
await reopened.Inputs(rollingTarget); // Recover a transaction that never committed.
Check(await Data.HashFile(Path.Combine(profile, "reference.json")) == beforeFailedReference && await Data.HashFile(rollingTarget) == beforeLockedTarget,
    "failed replacement preserves target and previous active reference");
var stale = lockedCycle;
await reopened.Analyze(recoveredInputs.Base, recoveredInputs.Custom, rollingTarget);
await Throws(() => reopened.Apply(stale), "stale comparison from another window cannot overwrite newer working state");
var anotherTarget = (await PackageFiles.Copy(official, Path.Combine(root, "another-game"))).SnapshotPath;
await rolling.Analyze(baseline, custom, anotherTarget);
Check(rolling.Profile(anotherTarget) != profile && Directory.GetDirectories(rollingRoot).Length == 2, "different PCK paths have separate continuous references");

// The source file can be edited in place without changing its path. Detect its content change.
var selectedTarget = (await PackageFiles.Copy(official, Path.Combine(root, "selected-paths"))).SnapshotPath;
var selectedCustom = (await PackageFiles.Copy(custom, Path.Combine(root, "selected-custom"))).SnapshotPath;
var selectedCycle = await rolling.Analyze(baseline, selectedCustom, selectedTarget);
foreach (var item in selectedCycle.Items.Where(x => x.Choice == Choice.Pending)) item.Choice = Choice.Custom;
MergeService.Save(selectedCycle); await rolling.Apply(selectedCycle);
var newCustom = Create("edited-source", new Dictionary<string, byte[]>(mine) { ["mine.cfg"] = B("changed in same selected file") });
File.Copy(newCustom, selectedCustom, true);
var editedCycle = await rolling.Analyze(baseline, selectedCustom, selectedTarget);
Check(editedCycle.Custom.Parts[0].Sha256 == await Data.HashFile(newCustom), "editing custom source in same path uses the changed file rather than old saved copy");
Check(RollingReferences.VisibleInputs(editedCycle).Custom == selectedCustom, "edited source retains its displayed path");
// Migrate old references that did not retain display provenance, without touching source files.
var selectedProfile = rolling.Profile(selectedTarget);
var selectedState = Data.Load<ReferenceState>(Path.Combine(selectedProfile, "reference.json"));
var pairFile = Path.Combine(selectedProfile, "ref" + selectedState.Active, "pair.json");
var oldPair = Data.Load<ReferencePair>(pairFile); oldPair.BaseSource = oldPair.CustomSource = null; Data.Save(pairFile, oldPair);
foreach (var draft in Directory.GetDirectories(selectedProfile, "draft*"))
{
    var file = Path.Combine(draft, "session.json"); var oldSession = MergeService.Load(file);
    oldSession.BaseSource = oldSession.CustomSource = null; MergeService.Save(oldSession);
}
var recoveredSelection = (await rolling.SelectedInputs(selectedTarget))!;
Check(recoveredSelection.Base == baseline && recoveredSelection.Custom == selectedCustom, "old reference metadata recovers external display paths");
File.Delete(selectedCustom);
var missingSourceCycle = await rolling.Analyze(recoveredSelection.Base, recoveredSelection.Custom, selectedTarget);
Check(missingSourceCycle.Custom.Parts[0].Sha256 == oldPair.Personalized.Parts[0].Sha256, "missing external custom source falls back to verified saved personalizations");
Check(RollingReferences.VisibleInputs(missingSourceCycle).Custom == selectedCustom, "missing source does not make internal paths appear in UI");

await File.WriteAllTextAsync(preferencesFile, "{\"dark\":true}");
var migrated = PreferencesStore.Load(preferencesFile, Path.Combine(root, "ui"));
Check(migrated.Dark && migrated.LastInputs is null, "theme-only settings never choose input paths from old sessions");
migrated.LastInputs = new("C:\\Pacotes antigos\\original.pck", "D:\\Tradução\\personalizado.pck", "C:\\Jogo\\novo.pck");
PreferencesStore.Save(preferencesFile, migrated);
var restored = PreferencesStore.Load(preferencesFile);
Check(restored.Dark && restored.LastInputs == migrated.LastInputs, "three paths and theme survive preferences reload");
restored.Dark = false; PreferencesStore.Save(preferencesFile, restored);
Check(PreferencesStore.Load(preferencesFile).LastInputs == migrated.LastInputs, "theme changes preserve remembered paths");
restored.LastInputs = new("", "", ""); PreferencesStore.Save(preferencesFile, restored);
Check(PreferencesStore.Load(preferencesFile, Path.Combine(root, "ui")).LastInputs == restored.LastInputs, "explicitly cleared paths stay cleared");
var oldBackup = Path.Combine(Path.GetDirectoryName(official)!, Path.GetFileNameWithoutExtension(official) + ".20261210-163537594.6dc2bb9a.pck.bkp");
Data.Save(preferencesFile, new UserPreferences { Dark = true, LastInputs = new(oldBackup, custom, official) });
var fixedSettings = PreferencesStore.Load(preferencesFile, Path.Combine(root, "ui"));
Check(fixedSettings.LastInputs == new InputPaths(official + ".bkp", custom, official), "old dated backup in settings migrates to exact fixed name without changing other paths");
PreferencesStore.Save(preferencesFile, fixedSettings);
Check(PreferencesStore.Load(preferencesFile).LastInputs == fixedSettings.LastInputs, "fixed backup path survives preferences reload");
fixedSettings.LastInputs = new(oldBackup, custom, official); PreferencesStore.Save(preferencesFile, fixedSettings);
Check(PreferencesStore.Load(preferencesFile).LastInputs == fixedSettings.LastInputs, "later explicit selections are remembered exactly instead of being migrated again");
var otherBackup = new InputPaths(Path.Combine(root, "another.20261210-163537594.6dc2bb9a.pck.bkp"), custom, official);
Check(PreferencesStore.NormalizeBackup(otherBackup) == otherBackup, "migration does not rename an unrelated backup selected by the user");
// End-to-end line merge: persisted bytes must survive reload and native package generation.
var lineBase = Create("line-base", new() { ["ingame.stf"] = B("a\r\nb\r\nc\r\nd\r\n"), ["conflict.xml"] = B("a\nb\n") });
var lineCustom = Create("line-custom", new() { ["ingame.stf"] = B("intro\r\na\r\nb\r\nc\r\nd\r\n"), ["conflict.xml"] = B("A\nb\n") });
var lineOfficial = Create("line-official", new() { ["ingame.stf"] = B("a\r\nb\r\nC\r\nd\r\n"), ["conflict.xml"] = B("other\nb\n") });
var lineSession = await service.Analyze(lineBase, lineCustom, lineOfficial, sessionsRoot: Path.Combine(root, "line-sessions"));
var lineItem = lineSession.Items.Single(x => x.Path.EndsWith("ingame.stf"));
Check((await service.CompareLines(lineSession, lineItem)).CanMerge && lineSession.Pending == 2, "line analysis offers merge without resolving automatically");
await service.MergeLines(lineSession, lineItem);
Check(lineItem.Decision == "Mesclado por linhas" && lineSession.Pending == 1, "line merge resolves only the selected file");
var overlapping = lineSession.Items.Single(x => x.Path.EndsWith("conflict.xml"));
await Throws(() => service.MergeLines(lineSession, overlapping), "overlapping edits block line merge");
Check(overlapping.Choice == Choice.Pending, "failed merge preserves pending decision");
overlapping.Choice = Choice.Official; MergeService.Save(lineSession);
lineSession = MergeService.Load(Path.Combine(lineSession.Directory, "session.json"));
lineItem = lineSession.Items.Single(x => x.Path.EndsWith("ingame.stf"));
Check(lineItem.MergedByLines && lineItem.Decision == "Mesclado por linhas", "line merge decision survives restart");
var lineOutput = await service.Generate(lineSession, Path.Combine(root, "line-output"));
var lineVerified = await service.Analyze(lineBase, lineCustom, lineOutput, sessionsRoot: Path.Combine(root, "line-verified"));
var lineBytes = await service.ReadVersion(lineVerified, lineVerified.Official, lineItem.Path);
Check(lineBytes is not null && (await File.ReadAllBytesAsync(lineBytes)).SequenceEqual(B("intro\r\na\r\nb\r\nC\r\nd\r\n")),
    "native PCK contains exact merged bytes from both versions");
var mergedCopy = lineItem.ImportedPath!;
await File.AppendAllTextAsync(mergedCopy, "tamper");
await Throws(() => service.Generate(lineSession, Path.Combine(root, "line-tampered")), "altered merged bytes block native generation");
await MergeService.Import(lineSession, lineItem, imported);
Check(!lineItem.MergedByLines && lineItem.Decision == "Arquivo importado", "manual import replaces merged decision correctly");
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
