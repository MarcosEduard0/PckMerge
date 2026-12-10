using System.Diagnostics;
using PckMerge.Core;

namespace PckMerge.Infrastructure;

public sealed class WorkerClient(string executable)
{
    public async Task<WorkerResponse> Run(WorkerRequest request, CancellationToken cancellation = default)
    {
        var messages = Path.Combine(request.Root, "messages"); Directory.CreateDirectory(messages);
        var id = Guid.NewGuid().ToString("N");
        var input = Path.Combine(messages, id + ".request.json"); var output = Path.Combine(messages, id + ".response.json");
        Data.Save(input, request);
        var start = new ProcessStartInfo(Path.GetFullPath(executable))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(executable))!
        };
        start.ArgumentList.Add(input); start.ArgumentList.Add(output);
        using var process = Process.Start(start) ?? throw new IOException("Não foi possível iniciar o motor PCK.");
        var errors = process.StandardError.ReadToEndAsync(cancellation);
        var logs = process.StandardOutput.ReadToEndAsync(cancellation);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(30));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, timeout.Token);
        try { await process.WaitForExitAsync(linked.Token); }
        catch
        {
            if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync(CancellationToken.None); }
            throw;
        }
        await File.WriteAllTextAsync(Path.Combine(messages, id + ".log"), await logs + "\n" + await errors, cancellation);
        if (!File.Exists(output)) throw new IOException($"O motor PCK encerrou sem resposta (código {process.ExitCode}). As origens foram preservadas.");
        var response = Data.Load<WorkerResponse>(output);
        if (!response.Success || process.ExitCode != 0) throw new InvalidDataException(response.Error ?? "Falha no motor PCK.");
        return response;
    }
}
