using System.Runtime.InteropServices;
using PckMerge.Core;

namespace PckMerge.Worker;

public sealed class NativePck : IDisposable
{
    const string Dll = "pckdll_x64.dll";
    public const long MaximumEntrySize = 256L * 1024 * 1024;
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void ListCallback(nint tag, int index,
        [MarshalAs(UnmanagedType.LPWStr)] string name, int type, ulong size, ulong packed, nint entry);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Feedback(nint tag, int type, nuint w, nint l);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void Log(byte level, [MarshalAs(UnmanagedType.LPWStr)] string message);
    static readonly Feedback FeedbackHandler = (_, _, _, _) => 0;
    static readonly Log LogHandler = (_, message) => { if (message.Contains("Error", StringComparison.OrdinalIgnoreCase)) Console.Error.WriteLine(message); };
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)] static extern int pck_open(string path);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int pck_close();
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void pck_regMsgFeedback(nint tag, Feedback callback);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void log_regShowFunc(Log callback);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern nint pck_GetCurrentVersionName();
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern uint pck_filecount();
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)] static extern uint pck_searchByName(string query, nint tag, ListCallback callback);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int pck_GetSingleFileData(nint entry, [Out] byte[] data, nuint length);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int pck_DeleteEntry(nint entry);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)] static extern int pck_RebuildPckFile(string destination, int recompress);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern nint pck_getRootNode();
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void pck_StringArrayReset();
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)] static extern void pck_StringArrayAppend(string path);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)] static extern int pck_UpdatePckFileSubmit(string path, nint root);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void pck_setMaxThread(uint threads);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void pck_setCompressLevel(uint level);
    readonly Dictionary<string, (nint Handle, long Size)> entries = new(StringComparer.Ordinal);
    public string Format { get; }
    public IReadOnlyCollection<string> PathsInArchive => entries.Keys;
    public NativePck(string path)
    {
        if (path.Length >= 240) throw new IOException("Caminho temporário excede o limite do motor PCK. Use uma pasta de sessões mais curta.");
        pck_regMsgFeedback(0, FeedbackHandler); log_regShowFunc(LogHandler);
        pck_setMaxThread(2); pck_setCompressLevel(6);
        Check(pck_open(path), "abrir o pacote");
        Format = Marshal.PtrToStringUni(pck_GetCurrentVersionName()) ?? "Desconhecido";
        Exception? callbackError = null;
        var caseNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ListCallback callback = (_, _, name, type, size, _, handle) =>
        {
            try
            {
                if ((type & 8) != 0) return;
                if (type != 1) throw new InvalidDataException("Tipo de entrada inesperado.");
                var normalized = Core.Paths.Internal(name);
                if (size > MaximumEntrySize) throw new InvalidDataException("Arquivo interno excede 256 MiB: " + normalized);
                if (!caseNames.Add(normalized) || !entries.TryAdd(normalized, (handle, checked((long)size))))
                    throw new InvalidDataException("Caminho interno duplicado ou ambíguo: " + normalized);
                if (entries.Count > 1_000_000) throw new InvalidDataException("Quantidade de arquivos excede o limite de análise.");
            }
            catch (Exception ex) { callbackError ??= ex; }
        };
        pck_searchByName("", 0, callback); GC.KeepAlive(callback);
        if (callbackError is not null) { pck_close(); throw callbackError; }
        if (entries.Count != pck_filecount()) { pck_close(); throw new InvalidDataException("Catálogo incompleto."); }
    }
    public byte[] Read(string path)
    {
        if (!entries.TryGetValue(path, out var entry)) throw new FileNotFoundException("Entrada não encontrada: " + path);
        var data = new byte[checked((int)entry.Size)];
        if (data.Length != 0) Check(pck_GetSingleFileData(entry.Handle, data, (nuint)data.Length), "ler " + path);
        return data;
    }
    public List<Entry> Manifest()
    {
        var result = new List<Entry>();
        foreach (var path in entries.Keys.Order(StringComparer.Ordinal))
        {
            var bytes = Read(path); result.Add(new(path, bytes.LongLength, Data.Hash(bytes)));
        }
        return result;
    }
    public void RemoveAndRebuild(IEnumerable<string> paths, string destination)
    {
        var removed = false;
        foreach (var path in paths) { Check(pck_DeleteEntry(entries[path].Handle), "remover " + path); removed = true; }
        if (removed) Check(pck_RebuildPckFile(destination, 0), "reconstruir o pacote com as remoções");
    }
    public void Add(string packagePath, string folder)
    {
        pck_StringArrayReset();
        var children = Directory.EnumerateFileSystemEntries(folder).ToList();
        foreach (var path in children) pck_StringArrayAppend(path);
        if (children.Count > 0) Check(pck_UpdatePckFileSubmit(packagePath, pck_getRootNode()), "gravar as personalizações");
    }
    static void Check(int code, string operation)
    {
        if (code != 0) throw new InvalidDataException($"O motor PCK não conseguiu {operation} (código {code}).");
    }
    public void Dispose() => pck_close();
}
