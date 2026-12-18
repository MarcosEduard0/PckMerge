using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using Microsoft.Win32;
using PckMerge.Core;
using PckMerge.Infrastructure;

namespace PckMerge.App;

public partial class MainWindow : Window
{
    readonly MainViewModel model = new();
    readonly MergeService service = new(new WorkerClient(Path.Combine(AppContext.BaseDirectory, "worker", "PckMerge.Worker.exe")));
    readonly RollingReferences references;
    CancellationTokenSource? operation;
    CancellationTokenSource? preview;
    ICollectionView? view;
    MergeItem? lineMergeCandidate;
    bool assigningInputs;
    bool inputsReady;
    readonly DispatcherTimer pathSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    public MainWindow()
    {
        references = new(service);
        InitializeComponent(); DataContext = model; UpdateThemeCaption();
        pathSaveTimer.Tick += (_, _) => { pathSaveTimer.Stop(); SavePaths(); };
        if (((App)Application.Current).Preferences.LastInputs is { } last)
        {
            assigningInputs = true;
            BasePath.Text = last.Base; CustomPath.Text = last.Custom; OfficialPath.Text = last.Official;
            assigningInputs = false;
            model.Status = "Últimos caminhos restaurados. Clique em Comparar pacotes para iniciar a análise.";
        }
        inputsReady = true;
        Loaded += async (_, _) =>
        {
            var args = Environment.GetCommandLineArgs();
            if (args.Length == 2) await Run(async ct =>
            {
                var session = MergeService.Load(args[1]);
                foreach (var package in new[] { session.Base, session.Custom, session.Official }) await PackageFiles.Verify(package, ct);
                var inputs = PreferencesStore.NormalizeBackup(RollingReferences.VisibleInputs(session));
                assigningInputs = true;
                BasePath.Text = inputs.Base; CustomPath.Text = inputs.Custom; OfficialPath.Text = inputs.Official;
                assigningInputs = false;
                BindSession(session);
            });
            else if (!string.IsNullOrWhiteSpace(OfficialPath.Text)) await Run(async ct => await RestoreReference(ct));
        };
        Closing += (_, e) =>
        {
            if (model.Busy) { e.Cancel = true; MessageBox.Show(this, "Cancele a operação e aguarde o encerramento antes de fechar.", "Operação em andamento"); }
            else { pathSaveTimer.Stop(); SavePaths(); preview?.Cancel(); }
        };
    }
    async Task Run(Func<CancellationToken, Task> action)
    {
        if (model.Busy) return;
        preview?.Cancel(); operation = new(); model.Busy = true;
        try { await action(operation.Token); }
        catch (OperationCanceledException) { model.Status = "Operação cancelada. As origens e os backups foram preservados."; }
        catch (Exception ex) { model.Status = ex.Message; MessageBox.Show(this, ex.Message, "Não foi possível concluir", MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally { model.Busy = false; operation.Dispose(); operation = null; model.Refresh(); }
    }
    void BindSession(Session session)
    {
        preview?.Cancel(); model.Session = session;
        SavePaths();
        Files.ItemsSource = session.Items; view = CollectionViewSource.GetDefaultView(Files.ItemsSource);
        view.Filter = FilterItem; EmptyHint.Visibility = Visibility.Collapsed;
        model.Status = session.Pending == 0
            ? "Próxima etapa: Atualizar original. O backup .pck.bkp e a referência serão atualizados automaticamente."
            : $"Resolva os {session.Pending} conflitos pendentes para liberar Atualizar original. Backups: {session.Directory}";
    }
    bool FilterItem(object value)
    {
        if (value is not MergeItem item) return false;
        return item.Path.Contains(Search.Text, StringComparison.OrdinalIgnoreCase) && Filter.SelectedIndex switch
        {
            1 => item.Choice == Choice.Pending, 2 => item.Conflict, 3 => item.Status != "Sem alteração", _ => true
        };
    }
    void Filter_Changed(object sender, SelectionChangedEventArgs e) => view?.Refresh();
    void Search_Changed(object sender, TextChangedEventArgs e) => view?.Refresh();
    void Input_Changed(object sender, TextChangedEventArgs e)
    {
        if (!inputsReady || assigningInputs) return;
        pathSaveTimer.Stop(); pathSaveTimer.Start();
        if (model.Session is null) return;
        ClearComparison();
        model.Status = "Entradas alteradas. Clique em Comparar pacotes. A referência válida permanece preservada.";
    }
    void ClearComparison()
    {
        preview?.Cancel(); model.Session = null; Files.ItemsSource = null; view = null;
        BasePreview.Text = CustomPreview.Text = OfficialPreview.Text = "";
        MergeLinesButton.IsEnabled = false; lineMergeCandidate = null; LineSummary.Text = "";
        EmptyHint.Visibility = Visibility.Visible;
    }
    async Task RestoreReference(CancellationToken ct)
    {
        var pending = await references.Resume(OfficialPath.Text, ct);
        var selected = new InputPaths(BasePath.Text, CustomPath.Text, OfficialPath.Text);
        if (pending is not null && pending.State != "Validada e instalada" &&
            PreferencesStore.NormalizeBackup(RollingReferences.VisibleInputs(pending)) == selected) BindSession(pending);
    }
    void SavePaths()
    {
        if (!inputsReady) return;
        try { ((App)Application.Current).RememberInputs(new(BasePath.Text.Trim(), CustomPath.Text.Trim(), OfficialPath.Text.Trim())); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { model.Status = "Não foi possível memorizar os caminhos: " + ex.Message; }
    }
    async void Browse_Click(object sender, RoutedEventArgs e)
    {
        var target = ((Button)sender).Tag as string;
        var dialog = new OpenFileDialog { Filter = target == "official" ? "Pacotes PCK|*.pck" : "Pacotes PCK e backups|*.pck;*.pck.bkp", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
        (target == "base" ? BasePath : target == "custom" ? CustomPath : OfficialPath).Text = dialog.FileName;
        if (target == "official") await Run(RestoreReference);
    }
    async void Analyze_Click(object sender, RoutedEventArgs e) => await Run(async ct =>
    {
        pathSaveTimer.Stop(); SavePaths();
        var progress = new Progress<string>(text => model.Status = text);
        BindSession(await references.Analyze(BasePath.Text, CustomPath.Text, OfficialPath.Text, progress, ct));
    });
    async void Generate_Click(object sender, RoutedEventArgs e)
    {
        if (model.Session is null) { MessageBox.Show(this, "Abra uma comparação primeiro."); return; }
        await Run(async ct =>
        {
            MergePlanner.Expected(model.Session);
            model.Status = "Preparando backup, mesclando personalizações e validando a atualização do original…";
            var applied = model.Session;
            await references.Apply(applied, ct);
            ClearComparison(); SavePaths();
            model.Status = "Original e referência atualizados. Backup fixo: " + applied.BackupPath;
        });
    }
    async void Resolve_Click(object sender, RoutedEventArgs e) => await Run(ct =>
    {
        if (model.Session is null || Files.SelectedItem is not MergeItem item) throw new InvalidOperationException("Selecione um arquivo na lista.");
        item.Choice = Enum.Parse<Choice>((string)((Button)sender).Tag);
        model.Session.State = model.Session.Pending == 0 ? "Pronta para gerar" : "Conflitos pendentes";
        MergeService.Save(model.Session); view?.Refresh(); model.Refresh();
        MergeLinesButton.IsEnabled = item.Conflict && lineMergeCandidate == item;
        model.Status = model.Session.Pending == 0 ? "Decisões salvas. Clique em Atualizar original para aplicar com backup automático." : "Decisão salva: " + item.Path;
        return Task.CompletedTask;
    });
    async void MergeLines_Click(object sender, RoutedEventArgs e)
    {
        if (model.Session is not { } session || Files.SelectedItem is not MergeItem item) return;
        await Run(async ct =>
        {
            await service.MergeLines(session, item, ct); view?.Refresh(); model.Refresh();
            MergeLinesButton.IsEnabled = false;
            model.Status = "Linhas mescladas e decisão salva: " + item.Path +
                (session.Pending == 0 ? ". Clique em Atualizar original para aplicar com backup." : ". Resolva os demais arquivos pendentes.");
        });
    }
    async void Import_Click(object sender, RoutedEventArgs e)
    {
        if (model.Session is null || Files.SelectedItem is not MergeItem item) return;
        var dialog = new OpenFileDialog { Title = "Arquivo corrigido para " + item.Path, Filter = "Todos os arquivos|*.*" };
        if (dialog.ShowDialog(this) == true) await Run(async ct =>
        {
            await MergeService.Import(model.Session, item, dialog.FileName, ct); view?.Refresh(); model.Refresh();
            model.Status = "Correção importada e preservada no registro de trabalho.";
        });
    }
    async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (model.Session is null || Files.SelectedItem is not MergeItem item) return;
        var dialog = new OpenFolderDialog { Title = "Pasta para exportar as três versões selecionadas" };
        if (dialog.ShowDialog(this) != true) return;
        await Run(async ct =>
        {
            foreach (var (label, package) in new[] { ("antigo", model.Session.Base), ("personalizado", model.Session.Custom), ("novo", model.Session.Official) })
            {
                var file = await service.ReadVersion(model.Session, package, item.Path, ct);
                if (file is not null) File.Copy(file, Path.Combine(dialog.FolderName, label + "-" + Path.GetFileName(item.Path)), false);
            }
            model.Status = "Versões existentes exportadas para " + dialog.FolderName;
        });
    }
    async void Files_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        preview?.Cancel();
        MergeLinesButton.IsEnabled = false; lineMergeCandidate = null; LineSummary.Text = "";
        if (model.Session is null || Files.SelectedItem is not MergeItem item)
        {
            BasePreview.Text = CustomPreview.Text = OfficialPreview.Text = ""; return;
        }
        if (model.Busy) return;
        var session = model.Session; var selected = item.Path;
        preview = new(); var ct = preview.Token;
        BasePreview.Text = CustomPreview.Text = OfficialPreview.Text = "Carregando…";
        try
        {
            var targets = new[] { (BasePreview, session.Base), (CustomPreview, session.Custom), (OfficialPreview, session.Official) };
            foreach (var (box, package) in targets)
            {
                var file = await service.ReadVersion(session, package, selected, ct);
                ct.ThrowIfCancellationRequested(); box.Text = file is null ? "Ausente nesta versão." : PreviewText(file);
            }
            if (item.Base is not null && item.Custom is not null && item.Official is not null && item.Status != "Sem alteração")
            {
                var result = await service.CompareLines(session, item, ct);
                ct.ThrowIfCancellationRequested();
                if (model.Session != session || Files.SelectedItem != item) return;
                static string Locations(IReadOnlyList<LineEdit> changes) => changes.Count == 0 ? "nenhuma" :
                    string.Join(", ", changes.Take(8).Select(x => x.Location)) + (changes.Count > 8 ? $" (+{changes.Count - 8} trechos)" : "");
                LineSummary.Text = result.CustomChanges.Count == 0 && result.OfficialChanges.Count == 0 ? result.Message :
                    $"No original antigo — personalizado: {Locations(result.CustomChanges)}; jogo: {Locations(result.OfficialChanges)}. {result.Message}";
                LineSummary.ToolTip = LineSummary.Text;
                lineMergeCandidate = result.CanMerge ? item : null;
                MergeLinesButton.IsEnabled = result.CanMerge && item.Conflict && !(item.Choice == Choice.Imported && item.MergedByLines);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!ct.IsCancellationRequested) BasePreview.Text = CustomPreview.Text = OfficialPreview.Text = ex.Message; }
    }
    static string PreviewText(string file)
    {
        var info = new FileInfo(file);
        if (info.Length > 1024 * 1024) return $"{info.Length:N0} bytes. Exporte para analisar o conteúdo completo.";
        var bytes = File.ReadAllBytes(file);
        if (bytes.Length == 0) return "Arquivo vazio (0 bytes).";
        if (bytes.Length >= 2 && (bytes[0] == 0xff && bytes[1] == 0xfe || bytes[0] == 0xfe && bytes[1] == 0xff))
            return NumberLines((bytes[0] == 0xff ? Encoding.Unicode : Encoding.BigEndianUnicode).GetString(bytes, 2, bytes.Length - 2));
        if (bytes.Contains((byte)0)) return $"Arquivo binário • {bytes.Length:N0} bytes\nUse Exportar três versões para analisar.";
        try { return NumberLines(new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF')); }
        catch (DecoderFallbackException) { return "Codificação diferente de UTF-8. Exporte para abrir em um editor com a codificação apropriada."; }
    }
    static string NumberLines(string text)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        return string.Join(Environment.NewLine, lines.Select((line, index) => $"{index + 1,5}  {line}"));
    }
    void Cancel_Click(object sender, RoutedEventArgs e) => operation?.Cancel();
    void Theme_Click(object sender, RoutedEventArgs e) { var app = (App)Application.Current; app.SetTheme(!app.Dark); UpdateThemeCaption(); }
    void UpdateThemeCaption() => ThemeButton.Content = ((App)Application.Current).Dark ? "☀ Tema claro" : "☾ Tema escuro";
    void About_Click(object sender, RoutedEventArgs e) => MessageBox.Show(this,
        "PckMerge • primeira versão\nComparação e preservação de personalizações PCK\n\nDesenvolvimento: Marcos Eduardo\nhttps://github.com/MarcosEduard0\n\nMotor PCK: WinPCK, stsm/liqf/Li Qiufeng; versão anterior de Haly.\nBibliotecas: zlib, libdeflate, tlib e VC-LTL.\n\nConsulte THIRD-PARTY-NOTICES.md para os créditos.", "Sobre o PckMerge");
}
