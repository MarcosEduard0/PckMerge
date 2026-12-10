using System.ComponentModel;
using System.Runtime.CompilerServices;
using PckMerge.Core;

namespace PckMerge.App;

public sealed class MainViewModel : INotifyPropertyChanged
{
    string status = "Escolha os três pacotes ou abra um ciclo salvo.";
    Session? session;
    bool busy;
    public string Status { get => status; set { status = value; Changed(); } }
    public bool Busy { get => busy; set { busy = value; Changed(); Changed(nameof(Ready)); Changed(nameof(CanMerge)); } }
    public bool Ready => !Busy;
    public bool CanMerge => Ready && Session is not null && Session.Pending == 0;
    public Session? Session { get => session; set { session = value; Changed(); Changed(nameof(Summary)); Changed(nameof(CanMerge)); } }
    public string Summary => Session is null ? "Nenhuma comparação aberta" :
        $"{Session.Items.Count:N0} arquivos • {Session.Items.Count(x => x.Choice == Choice.Imported || x.Choice == Choice.Custom && x.Custom is not null):N0} personalizados • {Session.Pending:N0} pendentes";
    public void Refresh() { Changed(nameof(Session)); Changed(nameof(Summary)); Changed(nameof(CanMerge)); }
    public event PropertyChangedEventHandler? PropertyChanged;
    void Changed([CallerMemberName] string? property = null) => PropertyChanged?.Invoke(this, new(property));
}
